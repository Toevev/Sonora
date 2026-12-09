using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Sonora.Helpers;
using Wpf.Ui.Appearance;

namespace Sonora.Controls;

/// <summary>
/// 轻量三轨流体正弦声波控件（纯 WPF <see cref="FrameworkElement.OnRender"/> 矢量绘制）：
/// <list type="bullet">
///   <item>未监测态：15 FPS 极低振幅柔和呼吸起伏；</item>
///   <item>正常 / 预警监测态：30 FPS，振幅随平滑后的分贝值实时联动（快升慢降）；</item>
///   <item>低音量警示态：30 FPS，切换深红色调并叠加低沉的节奏脉动；</item>
///   <item>零帧内数组/画笔分配：复用 <see cref="StreamGeometry"/>、<see cref="SolidColorBrush"/> 与 <see cref="Pen"/>；</item>
///   <item>控件隐藏、切页、窗口最小化或系统关闭动画时自动暂停计时器；</item>
///   <item>响应深浅色热切换（<see cref="SonoraThemeManager.PaletteChanged"/> 与画刷属性变更），即时刷新缓存色。</item>
/// </list>
/// </summary>
public sealed class SoundWaveView : FrameworkElement
{
    private const int TrackCount = 3;
    private const int SampleCount = 72;

    private static readonly TimeSpan MonitoringInterval = TimeSpan.FromMilliseconds(33); // ~30 FPS
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(66);       // ~15 FPS

    private static readonly Color FallbackIdleColor = Color.FromRgb(0x8C, 0x91, 0x98);
    private static readonly Color FallbackNormalColor = Color.FromRgb(0x0E, 0x7A, 0x3E);
    private static readonly Color FallbackPreWarningColor = Color.FromRgb(0xB3, 0x5C, 0x00);
    private static readonly Color FallbackWarningColor = Color.FromRgb(0xC4, 0x2B, 0x1C);

    private static readonly Brush DefaultIdleBrush = CreateFrozenBrush(FallbackIdleColor);
    private static readonly Brush DefaultNormalBrush = CreateFrozenBrush(FallbackNormalColor);
    private static readonly Brush DefaultPreWarningBrush = CreateFrozenBrush(FallbackPreWarningColor);
    private static readonly Brush DefaultWarningBrush = CreateFrozenBrush(FallbackWarningColor);

    // 三条波轨参数：周期频率、相位速度、幅值系数、初始相位、线宽、各状态透明度
    private static readonly double[] TrackCycles = [2.2, 3.1, 1.45];
    private static readonly double[] TrackSpeeds = [2.15, -1.55, 1.05];
    private static readonly double[] TrackAmpScale = [1.0, 0.66, 0.44];
    private static readonly double[] TrackPhaseBias = [0.0, 1.25, 2.65];
    private static readonly double[] TrackThickness = [2.4, 1.65, 1.15];
    private static readonly double[] TrackIdleAlpha = [0.34, 0.20, 0.12];
    private static readonly double[] TrackActiveAlpha = [0.68, 0.38, 0.20];
    private static readonly double[] TrackWarningAlpha = [0.80, 0.48, 0.26];

    // ------------------------------------------------------------------
    // DependencyProperties
    // ------------------------------------------------------------------

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level),
        typeof(double),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(20.0));

    public static readonly DependencyProperty ThresholdProperty = DependencyProperty.Register(
        nameof(Threshold),
        typeof(double),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(55.0));

    public static readonly DependencyProperty IsMonitoringProperty = DependencyProperty.Register(
        nameof(IsMonitoring),
        typeof(bool),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(false, OnStatePropertyChanged));

    public static readonly DependencyProperty IsPreWarningProperty = DependencyProperty.Register(
        nameof(IsPreWarning),
        typeof(bool),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(false, OnStatePropertyChanged));

    public static readonly DependencyProperty IsWarningProperty = DependencyProperty.Register(
        nameof(IsWarning),
        typeof(bool),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(false, OnStatePropertyChanged));

    public static readonly DependencyProperty IdleBrushProperty = DependencyProperty.Register(
        nameof(IdleBrush),
        typeof(Brush),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(DefaultIdleBrush, OnBrushPropertyChanged));

    public static readonly DependencyProperty NormalBrushProperty = DependencyProperty.Register(
        nameof(NormalBrush),
        typeof(Brush),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(DefaultNormalBrush, OnBrushPropertyChanged));

    public static readonly DependencyProperty PreWarningBrushProperty = DependencyProperty.Register(
        nameof(PreWarningBrush),
        typeof(Brush),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(DefaultPreWarningBrush, OnBrushPropertyChanged));

    public static readonly DependencyProperty WarningBrushProperty = DependencyProperty.Register(
        nameof(WarningBrush),
        typeof(Brush),
        typeof(SoundWaveView),
        new FrameworkPropertyMetadata(DefaultWarningBrush, OnBrushPropertyChanged));

    // ------------------------------------------------------------------
    // 预分配渲染资源（零帧内分配）
    // ------------------------------------------------------------------

    private readonly double[] _hannWindow = new double[SampleCount];
    private readonly StreamGeometry[] _geometries = new StreamGeometry[TrackCount];
    private readonly SolidColorBrush[] _brushes = new SolidColorBrush[TrackCount];
    private readonly Pen[] _pens = new Pen[TrackCount];
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();

    private Window? _hostWindow;
    private bool _isWindowMinimized;
    private double _lastTimestampSeconds;
    private double _phaseTime;
    private double _smoothedEnergy = 0.08;
    private double _smoothedAlphaMix; // 0 = idle, 1 = active, 2 = warning
    private Color _currentColor = FallbackIdleColor;
    private Color _targetColor = FallbackIdleColor;
    private bool _paletteSubscribed;

    public SoundWaveView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        // 预计算 Hann 窗包络（两端平滑归零，不触碰卡片边缘）
        for (var i = 0; i < SampleCount; i++)
        {
            var u = (double)i / (SampleCount - 1);
            var hann = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * u));
            _hannWindow[i] = Math.Pow(hann, 1.15);
        }

        for (var i = 0; i < TrackCount; i++)
        {
            _geometries[i] = new StreamGeometry();
            _brushes[i] = new SolidColorBrush(Color.FromArgb(0x55, FallbackIdleColor.R, FallbackIdleColor.G, FallbackIdleColor.B));
            _pens[i] = new Pen(_brushes[i], TrackThickness[i])
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
        }

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = IdleInterval,
        };
        _timer.Tick += OnAnimationTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;

        RefreshTargetColor(snapCurrent: true);
    }

    // ------------------------------------------------------------------
    // 公共属性
    // ------------------------------------------------------------------

    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public double Threshold
    {
        get => (double)GetValue(ThresholdProperty);
        set => SetValue(ThresholdProperty, value);
    }

    public bool IsMonitoring
    {
        get => (bool)GetValue(IsMonitoringProperty);
        set => SetValue(IsMonitoringProperty, value);
    }

    public bool IsPreWarning
    {
        get => (bool)GetValue(IsPreWarningProperty);
        set => SetValue(IsPreWarningProperty, value);
    }

    public bool IsWarning
    {
        get => (bool)GetValue(IsWarningProperty);
        set => SetValue(IsWarningProperty, value);
    }

    public Brush IdleBrush
    {
        get => (Brush)GetValue(IdleBrushProperty);
        set => SetValue(IdleBrushProperty, value);
    }

    public Brush NormalBrush
    {
        get => (Brush)GetValue(NormalBrushProperty);
        set => SetValue(NormalBrushProperty, value);
    }

    public Brush PreWarningBrush
    {
        get => (Brush)GetValue(PreWarningBrushProperty);
        set => SetValue(PreWarningBrushProperty, value);
    }

    public Brush WarningBrush
    {
        get => (Brush)GetValue(WarningBrushProperty);
        set => SetValue(WarningBrushProperty, value);
    }

    /// <summary>当前动画计时器是否处于运行状态（便于自检验证暂停约束）。</summary>
    public bool IsAnimationRunning => _timer.IsEnabled;

    // ------------------------------------------------------------------
    // 生命周期与主题热切换
    // ------------------------------------------------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_paletteSubscribed)
        {
            SonoraThemeManager.PaletteChanged += OnPaletteChanged;
            _paletteSubscribed = true;
        }

        AttachHostWindow();
        RefreshTargetColor(snapCurrent: true);
        UpdateTimerState();
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_paletteSubscribed)
        {
            SonoraThemeManager.PaletteChanged -= OnPaletteChanged;
            _paletteSubscribed = false;
        }

        DetachHostWindow();
        StopTimer();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateTimerState();
        if (IsVisible)
        {
            RefreshTargetColor(snapCurrent: true);
            InvalidateVisual();
        }
    }

    private void OnPaletteChanged(object? sender, ApplicationTheme theme)
    {
        // 系统深浅色热切换后立即同步目标色并刷新渲染，避免残留旧主题色彩
        RefreshTargetColor(snapCurrent: true);
        InvalidateVisual();
    }

    private void AttachHostWindow()
    {
        DetachHostWindow();

        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is not null)
        {
            _isWindowMinimized = _hostWindow.WindowState == WindowState.Minimized;
            _hostWindow.StateChanged += OnHostWindowStateChanged;
        }
        else
        {
            _isWindowMinimized = false;
        }
    }

    private void DetachHostWindow()
    {
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged -= OnHostWindowStateChanged;
            _hostWindow = null;
        }

        _isWindowMinimized = false;
    }

    private void OnHostWindowStateChanged(object? sender, EventArgs e)
    {
        _isWindowMinimized = _hostWindow?.WindowState == WindowState.Minimized;
        UpdateTimerState();
    }

    private static void OnStatePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SoundWaveView view)
        {
            return;
        }

        view.RefreshTargetColor(snapCurrent: !view._timer.IsEnabled);
        view.UpdateTimerState();
        view.InvalidateVisual();
    }

    private static void OnBrushPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SoundWaveView view)
        {
            return;
        }

        view.RefreshTargetColor(snapCurrent: !view._timer.IsEnabled);
        view.InvalidateVisual();
    }

    private void UpdateTimerState()
    {
        var shouldRun = IsLoaded
                        && IsVisible
                        && !_isWindowMinimized
                        && SystemParameters.ClientAreaAnimation;

        if (!shouldRun)
        {
            StopTimer();
            return;
        }

        var desiredInterval = IsMonitoring ? MonitoringInterval : IdleInterval;
        if (_timer.Interval != desiredInterval)
        {
            _timer.Interval = desiredInterval;
        }

        if (!_timer.IsEnabled)
        {
            _clock.Restart();
            _lastTimestampSeconds = 0;
            _timer.Start();
        }
    }

    private void StopTimer()
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
        }

        _clock.Stop();
    }

    // ------------------------------------------------------------------
    // 动画步进与颜色插值
    // ------------------------------------------------------------------

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (!IsVisible || _isWindowMinimized)
        {
            StopTimer();
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastTimestampSeconds, 0.008, 0.10);
        _lastTimestampSeconds = now;

        // 警示态放慢波形推进频率，强化低沉警示节奏
        var speedFactor = !IsMonitoring ? 0.52 : IsWarning ? 0.68 : 1.0;
        _phaseTime += dt * speedFactor;

        // 计算目标能量（振幅归一化值 0~1）
        double targetEnergy;
        if (!IsMonitoring)
        {
            // 未监测：极柔和 0.25 Hz 呼吸起伏
            var breath = 0.5 + 0.5 * Math.Sin(_phaseTime * 2.0 * Math.PI * 0.25);
            targetEnergy = 0.08 + 0.08 * breath;
        }
        else if (IsWarning)
        {
            // 警示态：约 1.1 Hz 低沉节拍脉动（主峰 + 轻回响）
            var beatPhase = (_phaseTime * 1.10) % 1.0;
            var primaryBeat = Math.Pow(Math.Max(0.0, Math.Sin(Math.PI * Math.Min(1.0, beatPhase * 1.45))), 2.6);
            var echoBeat = beatPhase > 0.35
                ? 0.42 * Math.Pow(Math.Max(0.0, Math.Sin(Math.PI * Math.Min(1.0, (beatPhase - 0.35) * 2.1))), 2.4)
                : 0.0;
            targetEnergy = 0.22 + 0.56 * Math.Min(1.0, primaryBeat + echoBeat);
        }
        else
        {
            // 正常 / 预警：与实时 dB 平滑联动
            var norm = Math.Clamp((Level - 24.0) / 68.0, 0.0, 1.0);
            var shaped = Math.Pow(norm, 0.85);
            targetEnergy = 0.11 + 0.84 * shaped;
        }

        // 非对称指数平滑（声浪上冲灵敏、回落柔和）
        var rate = targetEnergy > _smoothedEnergy ? 11.0 : 4.5;
        var alpha = 1.0 - Math.Exp(-rate * dt);
        _smoothedEnergy += (targetEnergy - _smoothedEnergy) * alpha;

        // 平滑过渡透明度档位
        var targetMix = !IsMonitoring ? 0.0 : IsWarning ? 2.0 : 1.0;
        _smoothedAlphaMix += (targetMix - _smoothedAlphaMix) * (1.0 - Math.Exp(-6.0 * dt));

        // 颜色平滑插值（~350ms 过渡）
        var colorStep = 1.0 - Math.Exp(-8.5 * dt);
        _currentColor = LerpColor(_currentColor, _targetColor, colorStep);

        ApplyTrackColors();
        InvalidateVisual();
    }

    private void RefreshTargetColor(bool snapCurrent)
    {
        var activeBrush = !IsMonitoring
            ? IdleBrush
            : IsWarning
                ? WarningBrush
                : IsPreWarning
                    ? PreWarningBrush
                    : NormalBrush;

        var fallback = !IsMonitoring
            ? FallbackIdleColor
            : IsWarning
                ? FallbackWarningColor
                : IsPreWarning
                    ? FallbackPreWarningColor
                    : FallbackNormalColor;

        _targetColor = ExtractColor(activeBrush, fallback);

        if (snapCurrent)
        {
            _currentColor = _targetColor;
            _smoothedAlphaMix = !IsMonitoring ? 0.0 : IsWarning ? 2.0 : 1.0;
        }

        ApplyTrackColors();
    }

    private void ApplyTrackColors()
    {
        var mix = Math.Clamp(_smoothedAlphaMix, 0.0, 2.0);
        for (var i = 0; i < TrackCount; i++)
        {
            double opacity;
            if (mix <= 1.0)
            {
                opacity = TrackIdleAlpha[i] + (TrackActiveAlpha[i] - TrackIdleAlpha[i]) * mix;
            }
            else
            {
                opacity = TrackActiveAlpha[i] + (TrackWarningAlpha[i] - TrackActiveAlpha[i]) * (mix - 1.0);
            }

            var a = (byte)Math.Clamp((int)Math.Round(opacity * 255.0), 0, 255);
            _brushes[i].Color = Color.FromArgb(a, _currentColor.R, _currentColor.G, _currentColor.B);
        }
    }

    // ------------------------------------------------------------------
    // 矢量绘制
    // ------------------------------------------------------------------

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 8 || height <= 8 || !double.IsFinite(width) || !double.IsFinite(height))
        {
            return;
        }

        var midY = height * 0.5;
        var maxAmp = (height * 0.5) - 6.0;
        if (maxAmp <= 1.0)
        {
            return;
        }

        // 静态模式（关闭系统动画或离线渲染自检时）根据当前状态给出合理幅值
        var energy = _timer.IsEnabled
            ? _smoothedEnergy
            : !IsMonitoring
                ? 0.12
                : IsWarning
                    ? 0.52
                    : 0.14 + 0.72 * Math.Clamp((Level - 24.0) / 68.0, 0.0, 1.0);

        var stepX = width / (SampleCount - 1);

        // 先绘远景轨（2 -> 1 -> 0），让主声波始终位于最上层
        for (var track = TrackCount - 1; track >= 0; track--)
        {
            var geometry = _geometries[track];
            geometry.Clear();

            var cycles = TrackCycles[track];
            var phase = (_phaseTime * TrackSpeeds[track]) + TrackPhaseBias[track];
            var amp = maxAmp * energy * TrackAmpScale[track];
            var harmonicFreq = cycles * 1.55;
            var harmonicPhase = phase * 0.7 + 0.9;

            using (var ctx = geometry.Open())
            {
                for (var i = 0; i < SampleCount; i++)
                {
                    var u = (double)i / (SampleCount - 1);
                    var angle = (u * cycles * 2.0 * Math.PI) + phase;
                    var primary = Math.Sin(angle);
                    var harmonic = 0.24 * Math.Sin((u * harmonicFreq * 2.0 * Math.PI) - harmonicPhase);
                    var y = midY + ((primary + harmonic) * amp * _hannWindow[i]);
                    var point = new Point(i * stepX, y);

                    if (i == 0)
                    {
                        ctx.BeginFigure(point, isFilled: false, isClosed: false);
                    }
                    else
                    {
                        ctx.LineTo(point, isStroked: true, isSmoothJoin: true);
                    }
                }
            }

            drawingContext.DrawGeometry(null, _pens[track], geometry);
        }
    }

    // ------------------------------------------------------------------
    // 辅助函数
    // ------------------------------------------------------------------

    private static Color ExtractColor(Brush? brush, Color fallback)
        => brush is SolidColorBrush solid ? solid.Color : fallback;

    private static Color LerpColor(Color from, Color to, double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * clamped),
            (byte)Math.Round(from.G + (to.G - from.G) * clamped),
            (byte)Math.Round(from.B + (to.B - from.B) * clamped));
    }

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
