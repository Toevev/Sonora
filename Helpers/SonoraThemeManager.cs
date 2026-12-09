using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Sonora.Helpers;

/// <summary>
/// 管理 Sonora 自定义调色板字典（浅色 / 深色）的热切换：
/// 订阅 WPF-UI 的 <see cref="ApplicationThemeManager.Changed"/>，先替换应用资源中的调色板字典，
/// 再触发 <see cref="PaletteChanged"/> 通知自绘控件（如 <c>SoundWaveView</c>）刷新内部缓存色。
/// </summary>
public static class SonoraThemeManager
{
    public static readonly Uri LightPaletteUri = new(
        "pack://application:,,,/Sonora;component/Styles/Themes/SonoraColors.Light.xaml",
        UriKind.Absolute);

    public static readonly Uri DarkPaletteUri = new(
        "pack://application:,,,/Sonora;component/Styles/Themes/SonoraColors.Dark.xaml",
        UriKind.Absolute);

    private static bool _initialized;
    private static ApplicationTheme _currentTheme = ApplicationTheme.Unknown;

    /// <summary>调色板字典完成热替换后触发，确保监听方读取到最新的资源色值。</summary>
    public static event EventHandler<ApplicationTheme>? PaletteChanged;

    /// <summary>当前生效的主题。</summary>
    public static ApplicationTheme CurrentTheme => _currentTheme;

    /// <summary>绑定 WPF-UI 主题变更事件，并立即同步当前主题对应的调色板。</summary>
    public static void Initialize()
    {
        if (!_initialized)
        {
            ApplicationThemeManager.Changed += OnWpfUiThemeChanged;
            _initialized = true;
        }

        ApplyPalette(ApplicationThemeManager.GetAppTheme());
    }

    /// <summary>根据主题替换 <c>Application.Current.Resources</c> 中的调色板字典。</summary>
    public static void ApplyPalette(ApplicationTheme theme)
    {
        var normalized = theme == ApplicationTheme.Dark
            ? ApplicationTheme.Dark
            : ApplicationTheme.Light;

        if (_currentTheme == normalized)
        {
            return;
        }

        _currentTheme = normalized;

        var app = Application.Current;
        if (app is not null)
        {
            var merged = app.Resources.MergedDictionaries;
            var targetUri = normalized == ApplicationTheme.Dark ? DarkPaletteUri : LightPaletteUri;
            var replacement = new ResourceDictionary { Source = targetUri };

            var existingIndex = -1;
            for (var i = 0; i < merged.Count; i++)
            {
                var source = merged[i].Source?.OriginalString;
                if (source is not null &&
                    source.Contains("SonoraColors.", StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                merged[existingIndex] = replacement;
            }
            else
            {
                // 放在设计系统字典之前插入，保持资源查找顺序一致
                merged.Add(replacement);
            }
        }

        PaletteChanged?.Invoke(null, normalized);
    }

    private static void OnWpfUiThemeChanged(ApplicationTheme currentApplicationTheme, Color systemAccent)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplyPalette(currentApplicationTheme));
            return;
        }

        ApplyPalette(currentApplicationTheme);
    }
}
