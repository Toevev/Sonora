using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Sonora.Helpers;
using Sonora.Interop;
using Sonora.ViewModels;

namespace Sonora.Views;

/// <summary>
/// 置顶迷你条：紧凑圆角悬浮卡片，支持拖动并自动吸附屏幕顶部边缘。
/// ShowActivated=False + WS_EX_NOACTIVATE，点击/拖动都不会把焦点从课件上抢走。
/// </summary>
public partial class MiniWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _displayEventsSubscribed;

    public MiniWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    /// <summary>与主窗口一致：默认 Alt+F4 仅隐藏至系统托盘，仅显式退出程序时设为 true 允许销毁。</summary>
    public bool AllowClose { get; set; }

    /// <summary>显示迷你条（不抢焦点），并在每次显示前按当前工作区校验边界。</summary>
    public void ShowMini()
    {
        ApplySafePosition();

        if (!IsVisible)
        {
            Show();
        }

        // 显示后再校验一次，兼容首次 Show 前后 ActualWidth/DPI 变化
        ApplySafePosition();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        NativeMethods.SetNoActivate(handle);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displayEventsSubscribed = true;
        }

        ApplySafePosition();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (IsLoaded && double.IsFinite(Left) && double.IsFinite(Top))
        {
            _viewModel.SaveMiniPosition(Left, Top);
        }

        if (!AllowClose)
        {
            e.Cancel = true;
            _viewModel.HideToTray();
        }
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
                    ApplySafePosition();
                }
            });
        }
        catch (InvalidOperationException)
        {
            // 退出阶段忽略
        }
    }

    private void ApplySafePosition()
    {
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        var candidate = IsLoaded && double.IsFinite(Left) && double.IsFinite(Top)
            ? (Left, Top)
            : _viewModel.GetSavedMiniPosition();

        var (left, top) = WindowBoundsHelper.ResolveMiniPosition(candidate, width, height, workArea);
        Left = left;
        Top = top;
    }

    // ------------------------------------------------------------------
    // 拖动 / 顶部边缘吸附
    // ------------------------------------------------------------------

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveElement(e.OriginalSource))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            _viewModel.ExitMiniModeCommand.Execute(null);
            return;
        }

        // 交给 Windows 的窗口拖动循环；WS_EX_NOACTIVATE 下同样可以移动窗口且不抢焦点
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标/触控已提前释放时 WPF 会抛异常，忽略即可
        }

        SnapAndClamp();
        _viewModel.SaveMiniPosition(Left, Top);
        e.Handled = true;
    }

    private void SnapAndClamp()
    {
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        var (left, top) = WindowBoundsHelper.SnapMiniToTopAndClamp(Left, Top, width, height, workArea);
        Left = left;
        Top = top;
    }

    /// <summary>判断点击是否落在按钮等可交互控件上（避免拖动与点击冲突）。</summary>
    private static bool IsInteractiveElement(object? source)
    {
        if (source is not DependencyObject current)
        {
            return false;
        }

        while (current is not null)
        {
            if (current is ButtonBase or TextBoxBase or Slider or Thumb or ScrollBar or System.Windows.Controls.ContextMenu)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnReturnToMainClick(object sender, RoutedEventArgs e)
        => _viewModel.ExitMiniModeCommand.Execute(null);

    private void OnExitClick(object sender, RoutedEventArgs e)
        => _viewModel.RequestExit();
}
