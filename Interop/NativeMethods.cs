using System.Runtime.InteropServices;

namespace Sonora.Interop;

/// <summary>迷你条窗口需要的少量 Win32 调用（避免抢焦点）。</summary>
internal static class NativeMethods
{
    internal const int GwlExstyle = -20;
    internal const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>给窗口加 WS_EX_NOACTIVATE：点击迷你条不会把焦点从课件上抢走。</summary>
    internal static void SetNoActivate(IntPtr handle)
    {
        try
        {
            var style = GetWindowLong(handle, GwlExstyle);
            if ((style & WsExNoActivate) == 0)
            {
                SetWindowLong(handle, GwlExstyle, style | WsExNoActivate);
            }
        }
        catch
        {
            // 样式设置失败不影响功能，只是可能抢焦点
        }
    }
}
