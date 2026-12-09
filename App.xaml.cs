using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Sonora.Diagnostics;
using Sonora.Helpers;
using Sonora.Interop;
using Sonora.Models;
using Sonora.Services;
using Sonora.ViewModels;
using Sonora.Views;
using Wpf.Ui.Appearance;

namespace Sonora;

/// <summary>
/// 应用入口：负责单实例防多开与跨进程唤醒、系统托盘常驻、早读日程自动启停、
/// 跟随系统主题，以及主窗口 / 迷你条 / 托盘隐藏之间的切换。
/// 同时支持 <c>--selftest</c> 无界面自检与 <c>--silent</c>/<c>--minimized</c> 静默托盘启动。
/// </summary>
public partial class App : Application, IWindowModeController, IShellService
{
    private SingleInstanceService? _singleInstance;
    private TrayService? _trayService;
    private ScheduleService? _scheduleService;
    private SessionStatsService? _statsService;
    private AudioMonitorService? _audioService;
    private PowerService? _powerService;
    private ConfigService? _configService;
    private UpdateService? _updateService;
    private DispatcherTimer? _silentUpdateTimer;
    private MainViewModel? _viewModel;
    private MiniWindow? _miniWindow;
    private SessionSummaryWindow? _summaryWindow;
    private bool _isExiting;

    public bool IsMiniMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += OnSessionEnding;

        if (e.Args.Any(argument => string.Equals(argument, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = SelfTest.Run(Path.Combine(AppContext.BaseDirectory, "selftest.log"));
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(argument => string.Equals(argument, "--export-sample-report", StringComparison.OrdinalIgnoreCase)))
        {
            var exported = new DailyReportExportService().ExportSampleReport(new DateOnly(2026, 12, 9));
            Shutdown(exported is null ? 1 : 0);
            return;
        }

        var startSilent = e.Args.Any(argument =>
            string.Equals(argument, "--silent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(argument, "--minimized", StringComparison.OrdinalIgnoreCase));

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquire())
        {
            if (!startSilent)
            {
                _singleInstance.SignalExistingInstance();
            }

            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        // 先套用系统主题与系统强调色并初始化 Sonora 调色板热切换，确保 --silent 模式下迷你条也能正确着色
        SyncSystemThemeAndAccent();
        SonoraThemeManager.Initialize();

        _configService = new ConfigService();
        var config = _configService.Load();

        _powerService = new PowerService();
        _audioService = new AudioMonitorService();
        _statsService = new SessionStatsService();
        _updateService = new UpdateService();
        _updateService.CleanupLeftoverArtifacts();
        _scheduleService = new ScheduleService(
            config,
            () => _viewModel?.IsMonitoring == true,
            Dispatcher);

        _viewModel = new MainViewModel(
            config,
            _configService,
            _audioService,
            _powerService,
            _scheduleService,
            _statsService,
            this,
            this,
            _updateService);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        var mainWindow = new Views.MainWindow(_viewModel);
        MainWindow = mainWindow;

        _trayService = new TrayService();
        _trayService.OpenMainWindowRequested += (_, _) => ShowMainWindow();
        _trayService.ToggleMiniModeRequested += (_, _) => HandleTrayToggleMiniMode();
        _trayService.ToggleMonitoringRequested += (_, _) => HandleTrayToggleMonitoring();
        _trayService.OpenAboutForUpdateRequested += (_, _) => OpenAboutPageForUpdate();
        _trayService.ExitRequested += (_, _) => RequestExit();
        SyncTrayState();

        _singleInstance.WakeRequested += OnWakeRequested;

        _scheduleService.Start();

        _silentUpdateTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = UpdateSources.SilentCheckDelay,
        };
        _silentUpdateTimer.Tick += OnSilentUpdateTimerTick;
        _silentUpdateTimer.Start();

        if (!startSilent)
        {
            mainWindow.Show();
        }

        if (!string.IsNullOrWhiteSpace(_configService.LastError))
        {
            _viewModel.ShowNotice(_configService.LastError!, true);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (_singleInstance is not null)
        {
            _singleInstance.WakeRequested -= OnWakeRequested;
        }

        try
        {
            _scheduleService?.Dispose();
        }
        catch
        {
            // 退出阶段忽略
        }
        finally
        {
            _scheduleService = null;
        }

        try
        {
            _singleInstance?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _singleInstance = null;
        }

        try
        {
            if (_summaryWindow is not null)
            {
                _summaryWindow.AllowClose = true;
                _summaryWindow.Close();
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_miniWindow is not null)
            {
                _miniWindow.AllowClose = true;
                _miniWindow.Close();
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            if (MainWindow is Views.MainWindow sonoraMain)
            {
                sonoraMain.AllowClose = true;
                sonoraMain.Close();
            }
            else
            {
                MainWindow?.Close();
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            _viewModel?.Shutdown();
            _viewModel?.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            _powerService?.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            if (_silentUpdateTimer is not null)
            {
                _silentUpdateTimer.Stop();
                _silentUpdateTimer.Tick -= OnSilentUpdateTimerTick;
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            _silentUpdateTimer = null;
        }

        try
        {
            _updateService?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _updateService = null;
        }

        try
        {
            _trayService?.Dispose();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _trayService = null;
        }

        base.OnExit(e);
    }

    // ------------------------------------------------------------------
    // 窗口模式切换（主窗口 <-> 迷你条 <-> 系统托盘）
    // ------------------------------------------------------------------

    public void EnterMiniMode()
    {
        if (_viewModel is null || _isExiting)
        {
            return;
        }

        try
        {
            if (MainWindow is not { IsLoaded: true })
            {
                SyncSystemThemeAndAccent();
            }

            _miniWindow ??= new MiniWindow(_viewModel);
            _miniWindow.ShowMini();
            MainWindow?.Hide();
            IsMiniMode = true;
            _viewModel.NotifyMiniModeChanged();
            SyncTrayState();
        }
        catch (Exception ex)
        {
            IsMiniMode = false;
            ShowMainWindow();
            _viewModel.ShowNotice($"无法进入迷你条模式：{ex.Message}", true);
        }
    }

    public void ExitMiniMode() => ShowMainWindow();

    public void ShowMainWindow()
    {
        if (_isExiting)
        {
            return;
        }

        _miniWindow?.Hide();
        IsMiniMode = false;
        _viewModel?.NotifyMiniModeChanged();
        SyncTrayState();

        if (MainWindow is not { } mainWindow)
        {
            return;
        }

        if (!mainWindow.IsVisible)
        {
            mainWindow.Show();
        }

        if (mainWindow.WindowState == WindowState.Minimized)
        {
            mainWindow.WindowState = WindowState.Normal;
        }

        if (mainWindow is Views.MainWindow sonoraMain)
        {
            sonoraMain.EnsureWithinWorkArea();
        }

        // 在 Windows 11 下通过瞬时置顶 + Activate + SetForegroundWindow 确保唤醒到前台，
        // 同时使用 SetCurrentValue 保留 MainWindow.xaml 对 Topmost 的 OneWay 绑定。
        mainWindow.SetCurrentValue(Window.TopmostProperty, true);
        mainWindow.Activate();

        var hwnd = new WindowInteropHelper(mainWindow).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }

        mainWindow.SetCurrentValue(Window.TopmostProperty, _viewModel?.IsTopmost ?? false);
        mainWindow.Focus();
    }

    public void HideToTray()
    {
        if (_isExiting)
        {
            return;
        }

        // 隐藏主窗口与迷你条时不误伤正在展示的统计简报浮窗
        _miniWindow?.Hide();
        MainWindow?.Hide();
        IsMiniMode = false;
        _viewModel?.NotifyMiniModeChanged();
        SyncTrayState();
    }

    public void ShowSessionSummary(SessionReport report, bool isPreview = false)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (_isExiting)
        {
            return;
        }

        try
        {
            if (MainWindow is not { IsLoaded: true })
            {
                SyncSystemThemeAndAccent();
            }

            _summaryWindow ??= new SessionSummaryWindow();
            _summaryWindow.ShowReport(report, isPreview);
        }
        catch (Exception ex)
        {
            _viewModel?.ShowNotice($"无法显示早读简报：{ex.Message}", true);
        }
    }

    public void RequestExit()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        if (MainWindow is Views.MainWindow sonoraMain)
        {
            sonoraMain.AllowClose = true;
        }

        if (_miniWindow is not null)
        {
            _miniWindow.AllowClose = true;
        }

        if (_summaryWindow is not null)
        {
            _summaryWindow.AllowClose = true;
        }

        Shutdown(0);
    }

    // ------------------------------------------------------------------
    // 系统外壳交互（IShellService）
    // ------------------------------------------------------------------

    public bool RevealInExplorer(string filePath, out string? errorMessage)
    {
        errorMessage = null;

        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                errorMessage = "未找到有效的配置文件路径。";
                return false;
            }

            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true,
                });
                return true;
            }

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{directory}\"",
                    UseShellExecute = true,
                });
                return true;
            }

            errorMessage = "配置文件所在目录不存在。";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法打开文件夹：{ex.Message}";
            return false;
        }
    }

    public bool OpenDirectory(string directoryPath, out string? errorMessage)
    {
        errorMessage = null;

        try
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                errorMessage = "未找到有效的目录路径。";
                return false;
            }

            Directory.CreateDirectory(directoryPath);
            Process.Start(new ProcessStartInfo(directoryPath)
            {
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法打开目录：{ex.Message}";
            return false;
        }
    }

    public bool CopyTextToClipboard(string text, out string? errorMessage)
    {
        errorMessage = null;

        try
        {
            Clipboard.SetText(text ?? string.Empty);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法复制到剪贴板：{ex.Message}";
            return false;
        }
    }

    public bool OpenUrl(string url, out string? errorMessage)
    {
        errorMessage = null;

        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                errorMessage = "链接格式无效，无法打开。";
                return false;
            }

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法打开链接：{ex.Message}";
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 内部事件响应
    // ------------------------------------------------------------------

    private void OnWakeRequested(object? sender, EventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, ShowMainWindow);
        }
        catch (InvalidOperationException)
        {
            // 退出阶段忽略
        }
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _isExiting = true;

        if (MainWindow is Views.MainWindow sonoraMain)
        {
            sonoraMain.AllowClose = true;
        }

        if (_miniWindow is not null)
        {
            _miniWindow.AllowClose = true;
        }

        if (_summaryWindow is not null)
        {
            _summaryWindow.AllowClose = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.AvailableUpdateVersion) && _viewModel is not null)
        {
            _trayService?.SetAvailableUpdate(
                _viewModel.AvailableUpdateVersion,
                showBalloonTip: !_viewModel.IsClassroomBusy);
            SyncTrayState();
            return;
        }

        if (e.PropertyName is nameof(MainViewModel.IsMonitoring)
            or nameof(MainViewModel.IsMiniMode)
            or nameof(MainViewModel.IsWarning))
        {
            SyncTrayState();
        }
    }

    private void OnSilentUpdateTimerTick(object? sender, EventArgs e)
    {
        if (_silentUpdateTimer is not null)
        {
            _silentUpdateTimer.Stop();
            _silentUpdateTimer.Tick -= OnSilentUpdateTimerTick;
            _silentUpdateTimer = null;
        }

        if (_isExiting || _viewModel is null)
        {
            return;
        }

        _ = _viewModel.CheckForUpdatesAsync(silent: true);
    }

    private void OpenAboutPageForUpdate()
    {
        if (_viewModel is not null)
        {
            _viewModel.CurrentPage = AppPage.About;
        }

        ShowMainWindow();
    }

    private void HandleTrayToggleMiniMode()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ToggleMiniModeCommand.Execute(null);
        RevealErrorIfHidden();
    }

    private void HandleTrayToggleMonitoring()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.StartStopCommand.Execute(null);
        RevealErrorIfHidden();
    }

    private void RevealErrorIfHidden()
    {
        if (_viewModel is null)
        {
            return;
        }

        var anyVisible = (MainWindow?.IsVisible ?? false) || (_miniWindow?.IsVisible ?? false);
        if (!anyVisible && _viewModel.HasNotice && _viewModel.NoticeIsError)
        {
            ShowMainWindow();
        }
    }

    private void SyncTrayState()
    {
        if (_trayService is null || _viewModel is null)
        {
            return;
        }

        _trayService.UpdateState(_viewModel.IsMonitoring, IsMiniMode, _viewModel.IsWarning);
    }

    private static void SyncSystemThemeAndAccent()
    {
        var initialTheme = ToApplicationTheme(ApplicationThemeManager.GetSystemTheme());
        ApplicationThemeManager.Apply(initialTheme);
        ApplicationAccentColorManager.ApplySystemAccent();
        SonoraThemeManager.ApplyPalette(initialTheme);
    }

    /// <summary>WPF-UI 4.x 的 <see cref="SystemTheme"/> 需要映射到 <see cref="ApplicationTheme"/>。</summary>
    private static ApplicationTheme ToApplicationTheme(SystemTheme systemTheme) => systemTheme switch
    {
        SystemTheme.Dark => ApplicationTheme.Dark,
        SystemTheme.HCWhite or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2 => ApplicationTheme.HighContrast,
        _ => ApplicationTheme.Light,
    };

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            MessageBox.Show(
                $"程序遇到未处理的错误：\n{e.Exception.Message}",
                "早读音量监测",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // 弹窗本身失败时忽略
        }

        e.Handled = true;
    }
}
