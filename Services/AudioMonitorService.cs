using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonora.Models;

namespace Sonora.Services;

/// <summary>麦克风实时电平事件。</summary>
public sealed class AudioLevelEventArgs : EventArgs
{
    public AudioLevelEventArgs(double db, double rms, long timestampMs, bool isMuted = false)
    {
        Db = db;
        Rms = rms;
        TimestampMs = timestampMs;
        IsMuted = isMuted;
    }

    /// <summary>校准并平滑后的近似环境分贝（20~120）。</summary>
    public double Db { get; }

    /// <summary>本帧均方根（0~1）。</summary>
    public double Rms { get; }

    /// <summary>单调时钟毫秒时间戳，供检测状态机使用。</summary>
    public long TimestampMs { get; }

    /// <summary>当前录音端点是否处于静音状态。</summary>
    public bool IsMuted { get; }
}

/// <summary>启动结果：若原选中设备已不可用而回退到默认设备，会带上友好提示文案。</summary>
public sealed record AudioStartResult(string? NoticeMessage);

/// <summary>
/// 麦克风采集服务：WASAPI 捕获 → 后台线程计算块 RMS → dBFS → 校准映射 → EMA 平滑 →
/// 按约 50ms 节流抛出 <see cref="LevelUpdated"/>。
/// 所有 DSP 都在采集线程完成，UI 只收到 20 FPS 的标量。
/// </summary>
public sealed class AudioMonitorService : IDisposable
{
    /// <summary>约 50ms 一次（20 FPS）推送，避免高频 Dispatcher 调用。</summary>
    public const int UpdateIntervalMilliseconds = 50;

    /// <summary>EMA 时间常数，等效约 300ms 平滑窗口。</summary>
    private const double SmoothingTimeConstantSeconds = 0.3;

    private const double SilenceFloorRms = 1e-9;

    private const long MuteFallbackPollIntervalMs = 1000;

    public const string NoDeviceMessage =
        "未检测到可用的麦克风。请连接麦克风，并在「设置 › 隐私和安全性 › 麦克风」中允许桌面应用访问麦克风。";

    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private MMDeviceEnumerator? _enumerator;
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private WaveFormat? _waveFormat;
    private AudioEndpointVolume? _endpointVolume;

    private volatile bool _isRunning;
    private volatile bool _isEndpointMuted;
    private bool _muteNotificationSubscribed;
    private bool _canPollMuteFallback;
    private long _lastMutePollMs = -1;
    private double _windowEnergy;
    private long _windowSamples;
    private long _lastEmitMs = -1;
    private double _smoothedDb = AppConfig.MinLevelDb;
    private bool _hasSmoothed;
    private double _calibrationOffsetDb = AppConfig.DefaultCalibrationOffsetDb;
    private string? _currentDeviceId;

    /// <summary>约 20 FPS 在采集线程抛出（调用方负责切回 UI 线程）。</summary>
    public event EventHandler<AudioLevelEventArgs>? LevelUpdated;

    /// <summary>运行中出现设备断开等故障时抛出（采集线程），参数为可展示给用户的中文提示。</summary>
    public event EventHandler<string>? Faulted;

    /// <summary>采集已停止（UI 线程调用 Stop 后触发）。</summary>
    public event EventHandler? Stopped;

    public bool IsRunning => _isRunning;

    public string? CurrentDeviceId => _currentDeviceId;

    /// <summary>校准偏移量：dB = dBFS + offset，结果夹紧到 20~120 dB。</summary>
    public double CalibrationOffsetDb
    {
        get => _calibrationOffsetDb;
        set => _calibrationOffsetDb = double.IsFinite(value)
            ? Math.Clamp(value, AppConfig.MinCalibrationOffsetDb, AppConfig.MaxCalibrationOffsetDb)
            : AppConfig.DefaultCalibrationOffsetDb;
    }

    /// <summary>枚举当前可用的录音设备（第一项固定为「系统默认麦克风」）。不会抛异常。</summary>
    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices()
    {
        var result = new List<AudioDeviceInfo> { AudioDeviceInfo.SystemDefault };

        lock (_gate)
        {
            try
            {
                _enumerator ??= new MMDeviceEnumerator();
                var devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

                foreach (var device in devices)
                {
                    try
                    {
                        var name = device.FriendlyName;
                        result.Add(new AudioDeviceInfo(device.ID, name));
                    }
                    catch
                    {
                        // 单个设备读取属性失败时忽略，不影响其它设备
                    }
                    finally
                    {
                        try
                        {
                            device.Dispose();
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                // 没有录音设备 / 音频服务被禁用：保留「系统默认麦克风」占位项，由 UI 提示用户
            }
        }

        return result;
    }

    /// <summary>开始采集。失败时抛出 <see cref="InvalidOperationException"/>，消息可直接展示给用户。</summary>
    public AudioStartResult Start(string? deviceId)
    {
        lock (_gate)
        {
            if (_isRunning)
            {
                return new AudioStartResult(null);
            }

            WasapiCapture? capture = null;
            MMDevice? device = null;

            try
            {
                _enumerator ??= new MMDeviceEnumerator();
                var resolved = ResolveDevice(deviceId);
                device = resolved.Device;
                var notice = resolved.Notice;

                try
                {
                    // 事件驱动 + 50ms 缓冲，使 DataAvailable 大约每 50ms 到达一次
                    capture = new WasapiCapture(device, useEventSync: true, UpdateIntervalMilliseconds);
                }
                catch (Exception)
                {
                    capture = new WasapiCapture(device);
                }

                _waveFormat = capture.WaveFormat;
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;

                _device = device;
                _capture = capture;
                _currentDeviceId = deviceId ?? string.Empty;
                InitializeMuteMonitorUnsafe(device);
                ResetWindow();

                capture.StartRecording();
                _isRunning = true;
                return new AudioStartResult(notice);
            }
            catch (Exception ex)
            {
                _isRunning = false;
                CleanupMuteMonitorUnsafe();
                if (capture is not null)
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;
                    try
                    {
                        capture.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }
                }

                try
                {
                    device?.Dispose();
                }
                catch
                {
                    // ignore
                }

                _capture = null;
                _device = null;
                _waveFormat = null;
                _currentDeviceId = null;
                throw new InvalidOperationException(DescribeStartFailure(ex), ex);
            }
        }
    }

    /// <summary>停止采集并释放麦克风（UI 线程调用）。</summary>
    public void Stop()
    {
        var hadCapture = false;

        lock (_gate)
        {
            hadCapture = _capture is not null || _isRunning;
            _isRunning = false;
            CleanupCaptureUnsafe();
        }

        if (hadCapture)
        {
            Stopped?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _isRunning = false;
            CleanupCaptureUnsafe();
            try
            {
                _enumerator?.Dispose();
            }
            catch
            {
                // ignore
            }

            _enumerator = null;
        }
    }

    // ------------------------------------------------------------------
    // 设备解析
    // ------------------------------------------------------------------

    private (MMDevice Device, string? Notice) ResolveDevice(string? deviceId)
    {
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            try
            {
                var device = _enumerator!.GetDevice(deviceId);
                if (device is not null && device.State == DeviceState.Active)
                {
                    return (device, null);
                }

                device?.Dispose();
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                // 设备已拔出：回退到系统默认设备
            }

            return (GetDefaultDevice(), "原麦克风已断开或不可用，已自动切换到系统默认麦克风。");
        }

        return (GetDefaultDevice(), null);
    }

    private MMDevice GetDefaultDevice()
    {
        try
        {
            if (_enumerator!.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
            {
                return _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // 继续尝试多媒体默认设备
        }

        try
        {
            return _enumerator!.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(NoDeviceMessage, ex);
        }
    }

    // ------------------------------------------------------------------
    // 采集回调（后台线程）
    // ------------------------------------------------------------------

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!_isRunning)
        {
            return;
        }

        try
        {
            ProcessBlock(e.Buffer, e.BytesRecorded);
        }
        catch
        {
            // 单帧解析失败不能影响采集线程存活
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (!_isRunning)
        {
            return;
        }

        _isRunning = false;

        var message = e.Exception is null
            ? "麦克风已停止采集。"
            : DescribeRuntimeFailure(e.Exception);

        Faulted?.Invoke(this, message);
    }

    private void ProcessBlock(byte[] buffer, int bytesRecorded)
    {
        var format = _waveFormat;
        if (format is null || buffer is null || bytesRecorded <= 0)
        {
            return;
        }

        var blockAlign = Math.Max(1, format.BlockAlign);
        var frames = bytesRecorded / blockAlign;
        if (frames <= 0)
        {
            return;
        }

        var usable = frames * blockAlign;
        double sum;
        long count;

        switch (format.Encoding)
        {
            case WaveFormatEncoding.IeeeFloat when format.BitsPerSample == 32:
            {
                var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, usable));
                sum = 0;
                foreach (var sample in samples)
                {
                    sum += (double)sample * sample;
                }

                count = samples.Length;
                break;
            }

            case WaveFormatEncoding.Pcm when format.BitsPerSample == 32:
            {
                var samples = MemoryMarshal.Cast<byte, int>(buffer.AsSpan(0, usable));
                sum = 0;
                foreach (var sample in samples)
                {
                    var value = sample / 2147483648.0;
                    sum += value * value;
                }

                count = samples.Length;
                break;
            }

            case WaveFormatEncoding.Pcm when format.BitsPerSample == 24:
            {
                sum = 0;
                count = 0;
                for (var i = 0; i + 2 < usable; i += 3)
                {
                    var value = buffer[i] | (buffer[i + 1] << 8) | (buffer[i + 2] << 16);
                    if ((value & 0x800000) != 0)
                    {
                        value |= unchecked((int)0xFF000000);
                    }

                    var normalized = value / 8388608.0;
                    sum += normalized * normalized;
                    count++;
                }

                break;
            }

            case WaveFormatEncoding.Pcm when format.BitsPerSample == 16:
            {
                var samples = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, usable));
                sum = 0;
                foreach (var sample in samples)
                {
                    var value = sample / 32768.0;
                    sum += value * value;
                }

                count = samples.Length;
                break;
            }

            case WaveFormatEncoding.Pcm when format.BitsPerSample == 8:
            {
                sum = 0;
                count = 0;
                for (var i = 0; i < usable; i++)
                {
                    var value = (buffer[i] - 128) / 128.0;
                    sum += value * value;
                    count++;
                }

                break;
            }

            default:
                // 未知采样格式（极少见）：本帧丢弃，不影响后续
                return;
        }

        if (count <= 0)
        {
            return;
        }

        _windowEnergy += sum;
        _windowSamples += count;

        EmitIfDue();
    }

    private void EmitIfDue()
    {
        var now = _clock.ElapsedMilliseconds;
        if (_lastEmitMs >= 0 && now - _lastEmitMs < UpdateIntervalMilliseconds)
        {
            return;
        }

        if (_windowSamples <= 0)
        {
            return;
        }

        var meanSquare = _windowEnergy / _windowSamples;
        var rms = Math.Sqrt(Math.Max(meanSquare, 0));
        var dbfs = 20.0 * Math.Log10(Math.Max(rms, SilenceFloorRms));
        var rawDb = Math.Clamp(dbfs + _calibrationOffsetDb, AppConfig.MinLevelDb, AppConfig.MaxLevelDb);

        double db;
        if (!_hasSmoothed || _lastEmitMs < 0)
        {
            db = rawDb;
            _hasSmoothed = true;
        }
        else
        {
            var dtSeconds = Math.Max(0.001, (now - _lastEmitMs) / 1000.0);
            var alpha = 1.0 - Math.Exp(-dtSeconds / SmoothingTimeConstantSeconds);
            _smoothedDb += alpha * (rawDb - _smoothedDb);
            db = _smoothedDb;
        }

        _smoothedDb = db;
        _lastEmitMs = now;
        _windowEnergy = 0;
        _windowSamples = 0;

        if (_canPollMuteFallback && _endpointVolume is not null && (now - _lastMutePollMs >= MuteFallbackPollIntervalMs))
        {
            _lastMutePollMs = now;
            try
            {
                _isEndpointMuted = _endpointVolume.Mute;
            }
            catch
            {
                // 设备不支持或已失效时停用降级轮询，防止阻塞采集线程
                _canPollMuteFallback = false;
            }
        }

        LevelUpdated?.Invoke(this, new AudioLevelEventArgs(db, rms, now, _isEndpointMuted));
    }

    private void ResetWindow()
    {
        _windowEnergy = 0;
        _windowSamples = 0;
        _lastEmitMs = -1;
        _hasSmoothed = false;
        _smoothedDb = AppConfig.MinLevelDb;
    }

    /// <summary>调用方必须持有 <see cref="_gate"/>。</summary>
    private void CleanupCaptureUnsafe()
    {
        var capture = _capture;
        _capture = null;

        if (capture is not null)
        {
            try
            {
                capture.StopRecording();
            }
            catch
            {
                // ignore
            }

            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;

            try
            {
                capture.Dispose();
            }
            catch
            {
                // ignore
            }
        }

        CleanupMuteMonitorUnsafe();

        try
        {
            _device?.Dispose();
        }
        catch
        {
            // ignore
        }

        _device = null;
        _waveFormat = null;
        _currentDeviceId = null;
        ResetWindow();
    }

    /// <summary>订阅设备端点静音通知（不支持通知的设备降级为低频轮询）。调用方必须持有 <see cref="_gate"/>。</summary>
    private void InitializeMuteMonitorUnsafe(MMDevice device)
    {
        CleanupMuteMonitorUnsafe();

        try
        {
            var volume = device.AudioEndpointVolume;
            _isEndpointMuted = volume.Mute;
            _endpointVolume = volume;

            try
            {
                volume.OnVolumeNotification += OnEndpointVolumeNotification;
                _muteNotificationSubscribed = true;
                _canPollMuteFallback = false;
            }
            catch
            {
                _muteNotificationSubscribed = false;
                _canPollMuteFallback = true;
                _lastMutePollMs = _clock.ElapsedMilliseconds;
            }
        }
        catch
        {
            _endpointVolume = null;
            _muteNotificationSubscribed = false;
            _canPollMuteFallback = false;
            _isEndpointMuted = false;
        }
    }

    /// <summary>取消订阅端点静音事件，在销毁 <see cref="_device"/> 前调用。调用方必须持有 <see cref="_gate"/>。</summary>
    private void CleanupMuteMonitorUnsafe()
    {
        if (_endpointVolume is not null && _muteNotificationSubscribed)
        {
            try
            {
                _endpointVolume.OnVolumeNotification -= OnEndpointVolumeNotification;
            }
            catch
            {
                // ignore
            }
        }

        _endpointVolume = null;
        _muteNotificationSubscribed = false;
        _canPollMuteFallback = false;
        _isEndpointMuted = false;
        _lastMutePollMs = -1;
    }

    private void OnEndpointVolumeNotification(AudioVolumeNotificationData data)
    {
        _isEndpointMuted = data.Muted;
    }

    // ------------------------------------------------------------------
    // 错误文案
    // ------------------------------------------------------------------

    private static string DescribeStartFailure(Exception exception)
    {
        if (IsAccessDenied(exception))
        {
            return "无法访问麦克风：请在「设置 › 隐私和安全性 › 麦克风」中允许桌面应用访问麦克风。";
        }

        return exception switch
        {
            COMException => $"麦克风启动失败：设备可能被其它程序独占或状态异常（{exception.Message}）。",
            InvalidOperationException => exception.Message,
            _ => $"麦克风启动失败：{exception.Message}",
        };
    }

    private static string DescribeRuntimeFailure(Exception exception)
    {
        if (IsAccessDenied(exception))
        {
            return "麦克风访问被系统拒绝，监测已停止。请检查「设置 › 隐私和安全性 › 麦克风」中的权限。";
        }

        return "麦克风连接已断开或被禁用，监测已自动停止。请检查设备连接后重新开始。";
    }

    private static bool IsAccessDenied(Exception exception)
    {
        if (exception is UnauthorizedAccessException)
        {
            return true;
        }

        if (exception is COMException comException && (uint)comException.HResult == 0x80070005u)
        {
            return true;
        }

        return exception.InnerException is not null && IsAccessDenied(exception.InnerException);
    }
}
