using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Sonora.Helpers;
using Wpf.Ui.Appearance;

namespace Sonora.Controls;

/// <summary>
/// Sonora 品牌字标控件：跟随系统深浅色主题热切换透明 PNG 字标，
/// 并支持首次启动时的柔和上浮淡入动效（受系统动画开关约束）。
/// </summary>
public partial class SonoraWordmark : UserControl
{
    public const string LightWordmarkUriString = "pack://application:,,,/Sonora;component/Assets/SonoraWordmark.Light.png";
    public const string DarkWordmarkUriString = "pack://application:,,,/Sonora;component/Assets/SonoraWordmark.Dark.png";

    public static readonly DependencyProperty PlayIntroAnimationProperty = DependencyProperty.Register(
        nameof(PlayIntroAnimation),
        typeof(bool),
        typeof(SonoraWordmark),
        new PropertyMetadata(true));

    private static readonly CubicEase EaseOut = CreateFrozenEase();
    private static readonly Lazy<BitmapImage> LightBitmap = new(() => LoadFrozenBitmap(LightWordmarkUriString));
    private static readonly Lazy<BitmapImage> DarkBitmap = new(() => LoadFrozenBitmap(DarkWordmarkUriString));

    private bool _introPlayed;

    public SonoraWordmark()
    {
        InitializeComponent();
        ApplyThemeImage(ResolveCurrentTheme());
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>是否在首次加载时播放一次性入场动画（关于页可设为 false 直接静态呈现）。</summary>
    public bool PlayIntroAnimation
    {
        get => (bool)GetValue(PlayIntroAnimationProperty);
        set => SetValue(PlayIntroAnimationProperty, value);
    }

    /// <summary>当前正在显示的字标图像源（供自检验证深浅色切换）。</summary>
    public ImageSource? CurrentImageSource => WordmarkImage.Source;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SonoraThemeManager.PaletteChanged -= OnPaletteChanged;
        SonoraThemeManager.PaletteChanged += OnPaletteChanged;
        ApplyThemeImage(ResolveCurrentTheme());

        if (_introPlayed || !PlayIntroAnimation || !SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        _introPlayed = true;
        RunIntroAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        SonoraThemeManager.PaletteChanged -= OnPaletteChanged;
    }

    private void OnPaletteChanged(object? sender, ApplicationTheme theme)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyThemeImage(theme));
            return;
        }

        ApplyThemeImage(theme);
    }

    private void ApplyThemeImage(ApplicationTheme theme)
    {
        WordmarkImage.Source = theme == ApplicationTheme.Dark
            ? DarkBitmap.Value
            : LightBitmap.Value;
    }

    private static ApplicationTheme ResolveCurrentTheme()
    {
        var current = SonoraThemeManager.CurrentTheme;
        return current == ApplicationTheme.Unknown
            ? ApplicationThemeManager.GetAppTheme()
            : current;
    }

    private void RunIntroAnimation()
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(340));

        WordmarkRoot.Opacity = 0;
        RootTranslate.Y = 8;

        var fadeAnim = new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = EaseOut,
        };
        var slideAnim = new DoubleAnimation(8, 0, duration)
        {
            EasingFunction = EaseOut,
        };

        WordmarkRoot.BeginAnimation(OpacityProperty, fadeAnim);
        RootTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private static BitmapImage LoadFrozenBitmap(string packUri)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(packUri, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
