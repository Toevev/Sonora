namespace Sonora.Services;

/// <summary>一次检测更新的结果。</summary>
public readonly record struct DetectionResult(
    bool IsWarning,
    bool WarningStarted,
    bool WarningEnded,
    double SustainProgress,
    double BelowSeconds);

/// <summary>
/// 低音量「持续判定 + 迟滞」状态机（防误报核心）。
///
/// 规则：
/// 1. 只关心「低于阈值」，大声不产生任何警告；
/// 2. 连续低于阈值达到 <see cref="SustainSeconds"/> 才进入提醒 —— 换气、翻书、句间停顿不会误报；
/// 3. 提醒后需回升到「阈值 + <see cref="HysteresisDb"/>」以上并保持 <see cref="RecoverySeconds"/>
///    才解除，避免临界值附近反复闪烁。
///
/// 该类型不依赖 UI 与计时器，时间由调用方以单调毫秒时间戳注入，便于单元自测。
/// </summary>
public sealed class LowVolumeDetector
{
    /// <summary>两次更新间隔超过该值（例如暂停后恢复）时视为数据断档，状态清零。</summary>
    private const long GapResetMilliseconds = 1000;

    private long _lastUpdateMs;
    private bool _hasUpdate;
    private long? _belowSinceMs;
    private long? _recoverSinceMs;

    public double ThresholdDb { get; set; } = 55;

    public double SustainSeconds { get; set; } = 3;

    public double HysteresisDb { get; set; } = 3;

    public double RecoverySeconds { get; set; } = 0.5;

    public bool IsWarning { get; private set; }

    /// <summary>0~1，表示「持续低音量」进度的比例（用于界面上的细进度条）。</summary>
    public double SustainProgress { get; private set; }

    /// <summary>当前已连续低于阈值的秒数。</summary>
    public double BelowSeconds { get; private set; }

    public void Reset()
    {
        IsWarning = false;
        SustainProgress = 0;
        BelowSeconds = 0;
        _belowSinceMs = null;
        _recoverSinceMs = null;
        _lastUpdateMs = 0;
        _hasUpdate = false;
    }

    /// <summary>喂入一个（已平滑的）分贝值。</summary>
    public DetectionResult Update(double db, long nowMs)
    {
        if (_hasUpdate && nowMs - _lastUpdateMs > GapResetMilliseconds)
        {
            Reset();
        }

        _hasUpdate = true;
        _lastUpdateMs = nowMs;

        var wasWarning = IsWarning;
        var triggerDb = ThresholdDb;
        var recoverDb = ThresholdDb + Math.Max(0, HysteresisDb);

        if (db < triggerDb)
        {
            _belowSinceMs ??= nowMs;
        }
        else
        {
            _belowSinceMs = null;
        }

        var belowMs = _belowSinceMs is { } belowSince ? Math.Max(0, nowMs - belowSince) : 0;

        if (!IsWarning)
        {
            if (belowMs >= SustainSeconds * 1000.0)
            {
                IsWarning = true;
                _recoverSinceMs = null;
            }
        }
        else if (db >= recoverDb)
        {
            _recoverSinceMs ??= nowMs;
            if (nowMs - _recoverSinceMs.Value >= RecoverySeconds * 1000.0)
            {
                IsWarning = false;
                _recoverSinceMs = null;
            }
        }
        else
        {
            // 回落到迟滞线以下，恢复计时重来
            _recoverSinceMs = null;
        }

        BelowSeconds = belowMs / 1000.0;
        SustainProgress = IsWarning
            ? 1.0
            : Math.Clamp(belowMs / Math.Max(1.0, SustainSeconds * 1000.0), 0.0, 1.0);

        return new DetectionResult(
            IsWarning,
            WarningStarted: IsWarning && !wasWarning,
            WarningEnded: !IsWarning && wasWarning,
            SustainProgress,
            BelowSeconds);
    }
}
