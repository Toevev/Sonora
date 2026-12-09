namespace Sonora.Services;

/// <summary>
/// 单实例防多开与跨进程唤醒服务：
/// 使用用户会话作用域命名 <see cref="Mutex"/> 保证单实例，配合命名 <see cref="EventWaitHandle"/>
/// 在二次启动时发信号唤醒后台托盘中的已有实例（轻量、无外部依赖、兼容单文件发布）。
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    public const string DefaultMutexName = @"Local\Sonora.SingleInstance.Mutex.v1";
    public const string DefaultWakeEventName = @"Local\Sonora.SingleInstance.WakeEvent.v1";

    private readonly string _mutexName;
    private readonly string _wakeEventName;

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private ManualResetEvent? _stopEvent;
    private Thread? _listenerThread;
    private bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceService(string? mutexName = null, string? wakeEventName = null)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _wakeEventName = string.IsNullOrWhiteSpace(wakeEventName) ? DefaultWakeEventName : wakeEventName;
    }

    /// <summary>当有新进程请求唤醒主窗口时在后台监听线程触发（调用方负责切回 UI 线程）。</summary>
    public event EventHandler? WakeRequested;

    public bool IsPrimaryInstance => _ownsMutex;

    /// <summary>尝试抢占单实例互斥锁；成功时同时启动跨进程唤醒监听线程。</summary>
    public bool TryAcquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_ownsMutex)
        {
            return true;
        }

        var mutex = new Mutex(initiallyOwned: false, _mutexName);
        var acquired = false;

        try
        {
            try
            {
                acquired = mutex.WaitOne(0, exitContext: false);
            }
            catch (AbandonedMutexException)
            {
                // 上一个实例异常崩溃未正常释放锁时接管该互斥量
                acquired = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                return false;
            }

            _mutex = mutex;
            _ownsMutex = true;
            StartWakeListener();
            return true;
        }
        catch
        {
            if (acquired)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch
                {
                    // ignore
                }
            }

            mutex.Dispose();
            _mutex = null;
            _ownsMutex = false;
            throw;
        }
    }

    /// <summary>向已运行的主实例发送唤醒信号，使其恢复并置前主窗口。</summary>
    public bool SignalExistingInstance()
        => SignalExistingInstance(_wakeEventName);

    /// <summary>静态辅助方法：向指定命名事件发送唤醒信号。</summary>
    public static bool SignalExistingInstance(string? wakeEventName = null)
    {
        var eventName = string.IsNullOrWhiteSpace(wakeEventName) ? DefaultWakeEventName : wakeEventName;

        try
        {
            if (EventWaitHandle.TryOpenExisting(eventName, out var existing))
            {
                using (existing)
                {
                    return existing.Set();
                }
            }

            using var handle = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            return handle.Set();
        }
        catch
        {
            return false;
        }
    }

    private void StartWakeListener()
    {
        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _wakeEventName);
        _stopEvent = new ManualResetEvent(false);

        _listenerThread = new Thread(ListenLoop)
        {
            Name = "Sonora.SingleInstanceListener",
            IsBackground = true,
        };
        _listenerThread.Start();
    }

    private void ListenLoop()
    {
        var wakeEvent = _wakeEvent;
        var stopEvent = _stopEvent;
        if (wakeEvent is null || stopEvent is null)
        {
            return;
        }

        WaitHandle[] handles = [wakeEvent, stopEvent];

        while (true)
        {
            try
            {
                var index = WaitHandle.WaitAny(handles);
                if (index == 1)
                {
                    break;
                }

                if (index == 0)
                {
                    try
                    {
                        WakeRequested?.Invoke(this, EventArgs.Empty);
                    }
                    catch
                    {
                        // 回调异常不应终止监听线程
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _stopEvent?.Set();
        }
        catch
        {
            // ignore
        }

        if (_listenerThread is { IsAlive: true })
        {
            try
            {
                _listenerThread.Join(500);
            }
            catch
            {
                // ignore
            }
        }

        _listenerThread = null;

        try
        {
            _wakeEvent?.Dispose();
        }
        catch
        {
            // ignore
        }

        _wakeEvent = null;

        try
        {
            _stopEvent?.Dispose();
        }
        catch
        {
            // ignore
        }

        _stopEvent = null;

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch
                {
                    // ignore
                }
            }

            try
            {
                _mutex.Dispose();
            }
            catch
            {
                // ignore
            }

            _mutex = null;
            _ownsMutex = false;
        }
    }
}
