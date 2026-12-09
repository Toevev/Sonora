using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using Sonora.Helpers;
using Sonora.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Sonora.Views;

/// <summary>
/// 主窗口：FluentWindow + Mica 云母背景 + 无割裂沉浸式标题栏 + 三栏悬浮胶囊导航，跟随系统深浅色主题。
/// </summary>
public partial class MainWindow : FluentWindow
{
    private const double DefaultWindowWidth = 560;
    private const double DefaultWindowHeight = 700;
    private const double MinWindowWidth = 500;
    private const double MinWindowHeight = 600;

    private readonly MainViewModel _viewModel;
    private bool _displayEventsSubscribed;
    private bool _themeWatched;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        InitializeComponent();

        ApplyWindowSizing(resetToDefault: true);

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    /// <summary>默认点击关闭按钮仅隐藏至系统托盘；仅显式退出程序时设为 true 允许彻底关闭。</summary>
    public bool AllowClose { get; set; }

    /// <summary>按当前 <see cref="SystemParameters.WorkArea"/> 夹紧窗口尺寸与坐标，防止跨分辨率或高缩放越界。</summary>
    public void EnsureWithinWorkArea()
    {
        ApplyWindowSizing(resetToDefault: false);

        if (WindowState != WindowState.Normal)
        {
            return;
        }

        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        var (left, top) = WindowBoundsHelper.ClampToWorkArea(Left, Top, width, height, workArea);
        Left = left;
        Top = top;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 让窗口背景透明，DWM 的 Mica 云母才能透出来；之后由 SystemThemeWatcher 跟随系统深浅色自动重刷
        var theme = ApplicationThemeManager.GetAppTheme();
        WindowBackgroundManager.UpdateBackground(this, theme, WindowBackdropType.Mica);
        if (!_themeWatched)
        {
            SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, updateAccents: true);
            _themeWatched = true;
        }
        SonoraThemeManager.ApplyPalette(theme);

        if (!_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displayEventsSubscribed = true;
        }

        EnsureWithinWorkArea();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        // 取消主题监听（必须趁窗口仍处于 Loaded 状态；放到 Closed 里会抛异常）
        if (_themeWatched)
        {
            try
            {
                SystemThemeWatcher.UnWatch(this);
            }
            catch (InvalidOperationException)
            {
                // 窗口状态异常时忽略，不影响关闭流程
            }
            finally
            {
                _themeWatched = false;
            }
        }

        // 关闭窗口前：停止采集、释放麦克风、恢复电源策略、保存配置
        _viewModel.Shutdown();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displayEventsSubscribed = false;
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible)
                {
                    EnsureWithinWorkArea();
                }
            });
        }
        catch (InvalidOperationException)
        {
            // 退出阶段忽略
        }
    }

    /// <summary>按当前工作区约束窗口最大/最小尺寸，并在首次打开或越界时自动适配。</summary>
    private void ApplyWindowSizing(bool resetToDefault)
    {
        var workArea = SystemParameters.WorkArea;
        var maxWidth = Math.Max(460, workArea.Width - 16);
        var maxHeight = Math.Max(520, workArea.Height - 16);

        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
        MinWidth = Math.Min(MinWindowWidth, maxWidth);
        MinHeight = Math.Min(MinWindowHeight, maxHeight);

        if (resetToDefault)
        {
            Width = Math.Min(DefaultWindowWidth, maxWidth);
            Height = Math.Min(DefaultWindowHeight, maxHeight);
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            if (Width > maxWidth)
            {
                Width = maxWidth;
            }

            if (Height > maxHeight)
            {
                Height = maxHeight;
            }
        }
    }
}
