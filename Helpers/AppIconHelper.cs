using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sonora.Helpers;

/// <summary>
/// 应用全局图标加载工具：统一从嵌入的 WPF Resource 读取多分辨率 Sonora.ico，
/// 兼容单文件自包含发布（PublishSingleFile），并预留系统托盘直接读取原始 ICO 流的能力。
/// </summary>
public static class AppIconHelper
{
    public const string IconPackUriString = "pack://application:,,,/Sonora;component/Assets/Sonora.ico";

    private static readonly Uri IconPackUri = new(IconPackUriString, UriKind.Absolute);

    private static ImageSource? _cachedWindowIcon;

    /// <summary>
    /// 获取可用于 WPF <see cref="Window.Icon"/> 的冻结图标实例。
    /// </summary>
    public static ImageSource GetWindowIcon()
    {
        if (_cachedWindowIcon is not null)
        {
            return _cachedWindowIcon;
        }

        using var stream = OpenIconStream();
        var decoder = new IconBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        // 优先取最高清帧作为 WPF Window.Icon（WPF 会按当前 DPI 自动下采样）
        BitmapFrame frame = decoder.Frames
            .OrderByDescending(f => f.PixelWidth)
            .First();

        if (frame.CanFreeze)
        {
            frame.Freeze();
        }

        _cachedWindowIcon = frame;
        return frame;
    }

    /// <summary>
    /// 打开嵌入的多分辨率 <c>Sonora.ico</c> 二进制流（调用方负责释放），
    /// 供后续系统托盘图标（如 <c>new System.Drawing.Icon(stream)</c>）直接加载。
    /// </summary>
    public static Stream OpenIconStream()
    {
        var resource = Application.GetResourceStream(IconPackUri)
            ?? throw new FileNotFoundException($"无法从嵌入资源加载应用图标：{IconPackUriString}");
        return resource.Stream;
    }
}
