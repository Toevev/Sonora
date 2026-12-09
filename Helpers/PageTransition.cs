using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sonora.Helpers;

/// <summary>
/// 轻量页面切换过渡（附加属性）：当元素从隐藏变为可见时，执行 220ms 淡入 + 轻微上移（10px -> 0）。
/// 若系统关闭了客户端区域动画，则直接静态呈现。
/// </summary>
public static class PageTransition
{
    private static readonly Duration TransitionDuration = new(TimeSpan.FromMilliseconds(220));
    private static readonly CubicEase EaseOut = CreateFrozenEase();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(PageTransition),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj)
        => (bool)obj.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject obj, bool value)
        => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        if (e.OldValue is true)
        {
            element.IsVisibleChanged -= OnElementIsVisibleChanged;
        }

        if (e.NewValue is true)
        {
            element.IsVisibleChanged += OnElementIsVisibleChanged;
        }
    }

    private static void OnElementIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element || e.NewValue is not true)
        {
            return;
        }

        var transform = EnsureTranslateTransform(element);

        if (!SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = 0;
            return;
        }

        var fadeIn = new DoubleAnimation(0.0, 1.0, TransitionDuration)
        {
            EasingFunction = EaseOut,
        };

        var slideUp = new DoubleAnimation(10.0, 0.0, TransitionDuration)
        {
            EasingFunction = EaseOut,
        };

        element.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        transform.BeginAnimation(TranslateTransform.YProperty, slideUp);
    }

    private static TranslateTransform EnsureTranslateTransform(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
        {
            return existing;
        }

        var translate = new TranslateTransform();
        element.RenderTransform = translate;
        return translate;
    }

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
