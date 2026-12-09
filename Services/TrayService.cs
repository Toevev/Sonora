using Sonora.Helpers;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Sonora.Services;

/// <summary>
/// 系统托盘常驻服务：在独立文件中隔离 <c>System.Windows.Forms</c> 与 <c>System.Drawing</c> 命名空间，
/// 避免与 WPF 的 Application / Color / Button 等类型冲突，并在退出时确保销毁托盘图标不留幽灵残影。
/// </summary>
public sealed class TrayService : IDisposable
{
    public const int MaxTooltipLength = 63;

    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _contextMenu;
    private readonly WinForms.ToolStripMenuItem _openMainItem;
    private readonly WinForms.ToolStripMenuItem _toggleMiniItem;
    private readonly WinForms.ToolStripMenuItem _toggleMonitoringItem;
    private readonly WinForms.ToolStripMenuItem _updateAvailableItem;
    private readonly WinForms.ToolStripMenuItem _exitItem;
    private readonly Drawing.Icon? _ownedIcon;
    private string? _availableUpdateVersion;
    private bool _disposed;

    public TrayService()
    {
        _openMainItem = new WinForms.ToolStripMenuItem("打开主窗口");
        _openMainItem.Click += OnOpenMainClick;

        _toggleMiniItem = new WinForms.ToolStripMenuItem("切换迷你条");
        _toggleMiniItem.Click += OnToggleMiniClick;

        _toggleMonitoringItem = new WinForms.ToolStripMenuItem("开始监测");
        _toggleMonitoringItem.Click += OnToggleMonitoringClick;

        _updateAvailableItem = new WinForms.ToolStripMenuItem("发现新版本")
        {
            Visible = false,
        };
        _updateAvailableItem.Click += OnUpdateAvailableClick;

        _exitItem = new WinForms.ToolStripMenuItem("退出程序");
        _exitItem.Click += OnExitClick;

        _contextMenu = new WinForms.ContextMenuStrip();
        _contextMenu.Items.AddRange(
        [
            _openMainItem,
            _toggleMiniItem,
            _toggleMonitoringItem,
            _updateAvailableItem,
            new WinForms.ToolStripSeparator(),
            _exitItem,
        ]);

        var (icon, ownsIcon) = LoadTrayIcon();
        if (ownsIcon)
        {
            _ownedIcon = icon;
        }

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = icon,
            ContextMenuStrip = _contextMenu,
            Text = TruncateTooltip("Sonora • 朗声（待机中）"),
            Visible = true,
        };
        _notifyIcon.MouseDoubleClick += OnNotifyIconDoubleClick;
    }

    public event EventHandler? OpenMainWindowRequested;

    public event EventHandler? ToggleMiniModeRequested;

    public event EventHandler? ToggleMonitoringRequested;

    public event EventHandler? OpenAboutForUpdateRequested;

    public event EventHandler? ExitRequested;

    /// <summary>同步菜单文案与托盘悬停提示。</summary>
    public void UpdateState(bool isMonitoring, bool isMiniMode, bool isWarning)
    {
        if (_disposed)
        {
            return;
        }

        _toggleMonitoringItem.Text = isMonitoring ? "暂停监测" : "开始监测";
        _toggleMiniItem.Text = isMiniMode ? "返回主界面" : "切换迷你条";

        var statusText = !isMonitoring
            ? "Sonora • 朗声（待机中）"
            : isWarning
                ? "Sonora • 朗声（低音量提醒）"
                : "Sonora • 朗声（监测中）";

        if (!string.IsNullOrWhiteSpace(_availableUpdateVersion))
        {
            statusText += $" · 有新版 v{_availableUpdateVersion}";
        }

        _notifyIcon.Text = TruncateTooltip(statusText);
    }

    /// <summary>在发现新版本时更新托盘菜单与悬停提示；仅在非早读忙碌状态允许温和气泡提示。</summary>
    public void SetAvailableUpdate(string? version, bool showBalloonTip = false)
    {
        if (_disposed)
        {
            return;
        }

        var normalized = string.IsNullOrWhiteSpace(version) ? null : version.Trim().TrimStart('v', 'V');
        if (string.Equals(_availableUpdateVersion, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _availableUpdateVersion = normalized;

        if (normalized is null)
        {
            _updateAvailableItem.Visible = false;
            return;
        }

        _updateAvailableItem.Text = $"发现新版本 v{normalized}";
        _updateAvailableItem.Visible = true;

        if (showBalloonTip)
        {
            try
            {
                _notifyIcon.ShowBalloonTip(
                    4000,
                    "Sonora • 朗声 有新版本可用",
                    $"发现新版本 v{normalized}，右键托盘图标或打开「关于」页面即可查看更新。",
                    WinForms.ToolTipIcon.Info);
            }
            catch
            {
                // 静默通知失败不影响主流程
            }
        }
    }

    /// <summary>Windows <c>NotifyIcon.Text</c> 最长 63 个字符，超出时会抛异常，因此统一截断。</summary>
    public static string TruncateTooltip(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= MaxTooltipLength
            ? text
            : text[..MaxTooltipLength];
    }

    private static (Drawing.Icon Icon, bool OwnsIcon) LoadTrayIcon()
    {
        try
        {
            using var stream = AppIconHelper.OpenIconStream();
            return (new Drawing.Icon(stream), true);
        }
        catch
        {
            // 单文件发布兜底：从当前可执行文件提取关联图标（不使用 Assembly.Location）
        }

        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                var associated = Drawing.Icon.ExtractAssociatedIcon(processPath);
                if (associated is not null)
                {
                    return (associated, true);
                }
            }
        }
        catch
        {
            // ignore
        }

        return (Drawing.SystemIcons.Application, false);
    }

    private void OnNotifyIconDoubleClick(object? sender, WinForms.MouseEventArgs e)
    {
        if (e.Button == WinForms.MouseButtons.Left)
        {
            OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnOpenMainClick(object? sender, EventArgs e)
        => OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);

    private void OnToggleMiniClick(object? sender, EventArgs e)
        => ToggleMiniModeRequested?.Invoke(this, EventArgs.Empty);

    private void OnToggleMonitoringClick(object? sender, EventArgs e)
        => ToggleMonitoringRequested?.Invoke(this, EventArgs.Empty);

    private void OnUpdateAvailableClick(object? sender, EventArgs e)
        => OpenAboutForUpdateRequested?.Invoke(this, EventArgs.Empty);

    private void OnExitClick(object? sender, EventArgs e)
        => ExitRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _notifyIcon.MouseDoubleClick -= OnNotifyIconDoubleClick;
        _openMainItem.Click -= OnOpenMainClick;
        _toggleMiniItem.Click -= OnToggleMiniClick;
        _toggleMonitoringItem.Click -= OnToggleMonitoringClick;
        _updateAvailableItem.Click -= OnUpdateAvailableClick;
        _exitItem.Click -= OnExitClick;

        try
        {
            _notifyIcon.Visible = false;
        }
        catch
        {
            // ignore
        }

        try
        {
            _notifyIcon.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            _contextMenu.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            _ownedIcon?.Dispose();
        }
        catch
        {
            // ignore
        }
    }
}
