using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Sonora.Helpers;
using Sonora.Interop;
using Sonora.Models;
using Sonora.ViewModels;

namespace Sonora.Views;

/// <summary>
/// 早读统计简报浮窗：置顶、不抢占焦点（ShowActivated=False + WS_EX_NOACTIVATE），
/// 停靠于工作区右上角，默认 8 秒自动消失，支持鼠标悬停或触控点击暂停。
/// </summary>
public partial class SessionSummaryWindow : Window
{
    public const double AutoCloseDurationSeconds = 8.0;
    private const double AutoCloseDurationMs = AutoCloseDurationSeconds * 1000.0;

    private readonly DispatcherTimer _countdownTimer;
    private readonly Stopwatch _activeWatch = new();
    private double _elapsedBeforePauseMs;
    private bool _isMouseHoverPaused;
    private bool _isClickPinnedPaused;
    private bool _displayEventsSubscribed;

    public SessionSummaryWindow()
    {
        ViewModel = new SessionSummaryViewModel();
        DataContext = ViewModel;

        InitializeComponent();

        _countdownTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        _countdownTimer.Tick += OnCountdownTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += OnWindowSizeChanged;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public SessionSummaryViewModel ViewModel { get; }

    /// <summary>单例保护：非程序退出流程时禁止销毁窗口，仅隐藏以供下次复用。</summary>
    public bool AllowClose { get; set; }

    private bool IsPaused => _isMouseHoverPaused || _isClickPinnedPaused;

    /// <summary>展示或刷新简报并重置 8 秒倒计时。</summary>
    public void ShowReport(SessionReport report, bool isPreview = false)
    {
        ArgumentNullException.ThrowIfNull(report);

        ViewModel.Update(report, isPreview);
        ResetCountdownState();

        if (!IsVisible)
        {
            // 先在屏幕外完成高度测量与定位，避免首次弹出时偏移或闪烁
            Measure(new Size(Width, double.PositiveInfinity));
            ApplySafePosition(useDesiredHeight: true);
            Show();
            UpdateLayout();
            ApplySafePosition(useDesiredHeight: false);
            PlayIntroAnimation();
        }
        else
        {
            UpdateLayout();
            ApplySafePosition(useDesiredHeight: false);
        }

        _activeWatch.Restart();
        _countdownTimer.Start();
    }

    /// <summary>停止倒计时并隐藏浮窗。</summary>
    public void Dismiss()
    {
        _countdownTimer.Stop();
        _activeWatch.Reset();
        _elapsedBeforePauseMs = 0;
        _isMouseHoverPaused = false;
        _isClickPinnedPaused = false;
        ViewModel.IsCountdownPaused = false;

        if (IsVisible)
        {
            Hide();
        }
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

        ApplySafePosition(useDesiredHeight: false);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible)
        {
            ApplySafePosition(useDesiredHeight: false);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Dismiss();
            return;
        }

        _countdownTimer.Stop();
        _activeWatch.Reset();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _countdownTimer.Stop();
        _countdownTimer.Tick -= OnCountdownTick;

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
                    ApplySafePosition(useDesiredHeight: false);
                }
            });
        }
        catch (InvalidOperationException)
        {
            // 退出阶段忽略
        }
    }

    private void ApplySafePosition(bool useDesiredHeight)
    {
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = useDesiredHeight
            ? (DesiredSize.Height > 0 ? DesiredSize.Height : (ActualHeight > 0 ? ActualHeight : 230))
            : (ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 230));

        var (left, top) = WindowBoundsHelper.GetSummaryPosition(width, height, workArea);
        Left = left;
        Top = top;
    }

    private void ResetCountdownState()
    {
        _countdownTimer.Stop();
        _activeWatch.Reset();
        _elapsedBeforePauseMs = 0;
        _isMouseHoverPaused = false;
        _isClickPinnedPaused = false;
        ViewModel.IsCountdownPaused = false;
        ViewModel.CountdownProgress = 1.0;
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (IsPaused)
        {
            return;
        }

        var totalElapsedMs = _elapsedBeforePauseMs + _activeWatch.ElapsedMilliseconds;
        var remainingRatio = Math.Clamp(1.0 - (totalElapsedMs / AutoCloseDurationMs), 0.0, 1.0);
        ViewModel.CountdownProgress = remainingRatio;

        if (totalElapsedMs >= AutoCloseDurationMs)
        {
            Dismiss();
        }
    }

    private void UpdatePauseState()
    {
        var paused = IsPaused;
        if (paused)
        {
            if (_activeWatch.IsRunning)
            {
                _elapsedBeforePauseMs += _activeWatch.ElapsedMilliseconds;
                _activeWatch.Reset();
            }
        }
        else if (!_activeWatch.IsRunning && IsVisible)
        {
            _activeWatch.Start();
        }

        ViewModel.IsCountdownPaused = paused;
    }

    // ------------------------------------------------------------------
    // 触控屏悬停与点击隔离交互
    // ------------------------------------------------------------------

    private void OnRootMouseEnter(object sender, MouseEventArgs e)
    {
        // 忽略触控生成的合成鼠标进入事件，避免与大屏点击切换冲突
        if (e.StylusDevice is not null)
        {
            return;
        }

        _isMouseHoverPaused = true;
        UpdatePauseState();
    }

    private void OnRootMouseLeave(object sender, MouseEventArgs e)
    {
        if (e.StylusDevice is not null)
        {
            return;
        }

        _isMouseHoverPaused = false;
        UpdatePauseState();
    }

    private void OnRootPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveElement(e.OriginalSource))
        {
            return;
        }

        _isClickPinnedPaused = !_isClickPinnedPaused;
        if (e.StylusDevice is not null && !_isClickPinnedPaused)
        {
            // 触控大屏再次轻触恢复倒计时时，清除残留的鼠标悬停状态
            _isMouseHoverPaused = false;
        }

        UpdatePauseState();
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
    }

    private void PlayIntroAnimation()
    {
        var duration = TimeSpan.FromMilliseconds(220);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fadeAnimation = new DoubleAnimation(0.0, 1.0, duration)
        {
            EasingFunction = easing,
        };
        var slideAnimation = new DoubleAnimation(-8.0, 0.0, duration)
        {
            EasingFunction = easing,
        };

        RootBorder.BeginAnimation(OpacityProperty, fadeAnimation);
        CardSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideAnimation);
    }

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
}
