using System.Runtime.InteropServices;

namespace Sonora.Services;

/// <summary>
/// 通过 Win32 <c>SetThreadExecutionState</c> 阻止系统自动息屏 / 睡眠。
/// 注意：该 API 作用于「调用它的线程」，因此 KeepAwake / Release 必须在同一个线程（UI 线程）调用。
/// </summary>
public sealed class PowerService : IDisposable
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint executionState);

    private bool _isActive;

    public bool IsActive => _isActive;

    /// <summary>监测期间保持屏幕与系统唤醒。</summary>
    public bool KeepAwake()
    {
        try
        {
            _isActive = SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired) != 0;
        }
        catch
        {
            _isActive = false;
        }

        return _isActive;
    }

    /// <summary>恢复系统默认电源策略（暂停或退出时调用）。</summary>
    public void Release()
    {
        if (!_isActive)
        {
            return;
        }

        try
        {
            SetThreadExecutionState(EsContinuous);
        }
        catch
        {
            // ignore
        }
        finally
        {
            _isActive = false;
        }
    }

    public void Dispose() => Release();
}
