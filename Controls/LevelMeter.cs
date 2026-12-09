using System.Windows;
using System.Windows.Media;

namespace Sonora.Controls;

/// <summary>
/// 自定义水平音量条（Fluent 风格圆角胶囊）：
/// - 支持三态色彩：正常达标（FillBrush）、预警计时（PreWarningBrush）、低音量警示（WarningBrush）；
/// - 竖直高对比度「阈值刻度线」+ 上下三角游标，远距离清晰识别阈值位置；
/// - 使用 <see cref="FrameworkElement.OnRender"/> 直接绘制，20 FPS 刷新开销极低。
/// </summary>
public sealed class LevelMeter : FrameworkElement
{
    // 注意：这些默认画刷必须在 DependencyProperty.Register 之前初始化（静态字段按文本顺序执行）
    private static readonly Brush DefaultTrackBrush = CreateFrozen(Color.FromArgb(0x28, 0x00, 0x00, 0x00));
    private static readonly Brush DefaultTrackBorderBrush = CreateFrozen(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
    private static readonly Brush DefaultLowZoneBrush = CreateFrozen(Color.FromArgb(0x16, 0xC4, 0x2B, 0x1C));
    private static readonly Brush DefaultFillBrush = CreateFrozen(Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F));
    private static readonly Brush DefaultPreWarningBrush = CreateFrozen(Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00));
    private static readonly Brush DefaultWarningBrush = CreateFrozen(Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C));
    private static readonly Brush DefaultThresholdBrush = CreateFrozen(Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C));
    private static readonly Brush ThresholdHaloBrush = CreateFrozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LevelMeter),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(LevelMeter),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LevelMeter),
        new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdProperty = DependencyProperty.Register(
        nameof(Threshold), typeof(double), typeof(LevelMeter),
        new FrameworkPropertyMetadata(55.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPreWarningProperty = DependencyProperty.Register(
        nameof(IsPreWarning), typeof(bool), typeof(LevelMeter),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsWarningProperty = DependencyProperty.Register(
        nameof(IsWarning), typeof(bool), typeof(LevelMeter),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowThresholdProperty = DependencyProperty.Register(
        nameof(ShowThreshold), typeof(bool), typeof(LevelMeter),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultTrackBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBorderBrushProperty = DependencyProperty.Register(
        nameof(TrackBorderBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultTrackBorderBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowZoneBrushProperty = DependencyProperty.Register(
        nameof(LowZoneBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultLowZoneBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultFillBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PreWarningBrushProperty = DependencyProperty.Register(
        nameof(PreWarningBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultPreWarningBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarningBrushProperty = DependencyProperty.Register(
        nameof(WarningBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultWarningBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdBrushProperty = DependencyProperty.Register(
        nameof(ThresholdBrush), typeof(Brush), typeof(LevelMeter),
        new FrameworkPropertyMetadata(DefaultThresholdBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>当前电平（dB）。</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>电平刻度下限（dB）。</summary>
    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    /// <summary>电平刻度上限（dB）。</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>低音量阈值线位置（dB）。</summary>
    public double Threshold
    {
        get => (double)GetValue(ThresholdProperty);
        set => SetValue(ThresholdProperty, value);
    }

    /// <summary>是否处于低于阈值的预警计时状态。</summary>
    public bool IsPreWarning
    {
        get => (bool)GetValue(IsPreWarningProperty);
        set => SetValue(IsPreWarningProperty, value);
    }

    /// <summary>是否处于「声音太小」红屏警示状态。</summary>
    public bool IsWarning
    {
        get => (bool)GetValue(IsWarningProperty);
        set => SetValue(IsWarningProperty, value);
    }

    /// <summary>是否绘制阈值线。</summary>
    public bool ShowThreshold
    {
        get => (bool)GetValue(ShowThresholdProperty);
        set => SetValue(ShowThresholdProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? TrackBorderBrush
    {
        get => (Brush?)GetValue(TrackBorderBrushProperty);
        set => SetValue(TrackBorderBrushProperty, value);
    }

    public Brush? LowZoneBrush
    {
        get => (Brush?)GetValue(LowZoneBrushProperty);
        set => SetValue(LowZoneBrushProperty, value);
    }

    public Brush FillBrush
    {
        get => (Brush)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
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

    public Brush ThresholdBrush
    {
        get => (Brush)GetValue(ThresholdBrushProperty);
        set => SetValue(ThresholdBrushProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 4 || height <= 2 || !double.IsFinite(width) || !double.IsFinite(height))
        {
            return;
        }

        var radius = height / 2.0;
        var trackRect = new Rect(0, 0, width, height);
        var trackClip = new RectangleGeometry(trackRect, radius, radius);
        trackClip.Freeze();

        var min = Minimum;
        var max = Math.Max(Maximum, min + 1);
        var hasValidThreshold = ShowThreshold && Threshold > min && Threshold < max;
        var thresholdX = hasValidThreshold
            ? Math.Clamp(((Threshold - min) / (max - min)) * width, radius, width - radius)
            : 0;

        // 1. 轨道底色 + 低音量侧轻底纹 + 当前电平填充（统一裁剪在圆角胶囊内）
        drawingContext.PushClip(trackClip);

        drawingContext.DrawRectangle(TrackBrush, null, trackRect);

        if (hasValidThreshold && LowZoneBrush is not null)
        {
            drawingContext.DrawRectangle(LowZoneBrush, null, new Rect(0, 0, thresholdX, height));
        }

        var fraction = Math.Clamp((Value - min) / (max - min), 0.0, 1.0);
        if (fraction > 0.0005)
        {
            var fillWidth = Math.Min(width, width * fraction);
            var activeBrush = IsWarning
                ? WarningBrush
                : IsPreWarning
                    ? PreWarningBrush
                    : FillBrush;

            var fillRect = new Rect(0, 0, fillWidth, height);
            var fillRadius = Math.Min(radius, fillWidth / 2.0);
            drawingContext.DrawRoundedRectangle(activeBrush, null, fillRect, fillRadius, fillRadius);
        }

        drawingContext.Pop();

        // 2. 轨道细描边，强化浅色/深色 Mica 表面上的轮廓层次
        if (TrackBorderBrush is not null)
        {
            var borderPen = new Pen(TrackBorderBrush, 1.0);
            borderPen.Freeze();
            var strokeRect = new Rect(0.5, 0.5, Math.Max(0, width - 1.0), Math.Max(0, height - 1.0));
            var strokeRadius = Math.Max(0, radius - 0.5);
            drawingContext.DrawRoundedRectangle(null, borderPen, strokeRect, strokeRadius, strokeRadius);
        }

        if (!hasValidThreshold)
        {
            return;
        }

        // 3. 高对比度阈值刻度线（外层淡光边 + 核心色线 + 上下三角游标）
        var isLarge = height >= 18;
        var lineThickness = isLarge ? 3.0 : 2.2;
        var haloPen = new Pen(ThresholdHaloBrush, lineThickness + 2.0);
        haloPen.Freeze();
        drawingContext.DrawLine(haloPen, new Point(thresholdX, 0), new Point(thresholdX, height));

        var thresholdPen = new Pen(ThresholdBrush, lineThickness);
        thresholdPen.Freeze();
        drawingContext.DrawLine(thresholdPen, new Point(thresholdX, 0), new Point(thresholdX, height));

        var markerHalfWidth = isLarge ? 5.5 : 3.8;
        var markerHeight = isLarge ? 6.0 : 4.0;

        // 顶部三角游标
        var topMarker = new StreamGeometry();
        using (var context = topMarker.Open())
        {
            context.BeginFigure(new Point(thresholdX - markerHalfWidth, 0), isFilled: true, isClosed: true);
            context.LineTo(new Point(thresholdX + markerHalfWidth, 0), isStroked: false, isSmoothJoin: false);
            context.LineTo(new Point(thresholdX, markerHeight), isStroked: false, isSmoothJoin: false);
        }

        topMarker.Freeze();
        drawingContext.DrawGeometry(ThresholdBrush, null, topMarker);

        // 底部三角游标（大号音量条时成对出现，远距离锁定阈值更清晰）
        if (isLarge)
        {
            var bottomMarker = new StreamGeometry();
            using (var context = bottomMarker.Open())
            {
                context.BeginFigure(new Point(thresholdX - markerHalfWidth, height), isFilled: true, isClosed: true);
                context.LineTo(new Point(thresholdX + markerHalfWidth, height), isStroked: false, isSmoothJoin: false);
                context.LineTo(new Point(thresholdX, height - markerHeight), isStroked: false, isSmoothJoin: false);
            }

            bottomMarker.Freeze();
            drawingContext.DrawGeometry(ThresholdBrush, null, bottomMarker);
        }
    }
}
