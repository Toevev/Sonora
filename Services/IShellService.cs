namespace Sonora.Services;

/// <summary>
/// 系统外壳交互接口（如打开配置文件目录、打开简报归档目录与复制路径到剪贴板）。
/// 由 <c>App</c> 实现、ViewModel 仅依赖接口，便于无界面自检注入空实现。
/// </summary>
public interface IShellService
{
    /// <summary>在 Windows 资源管理器中打开并高亮指定文件（若文件尚未生成，则打开其所在目录）。</summary>
    bool RevealInExplorer(string filePath, out string? errorMessage);

    /// <summary>在 Windows 资源管理器中打开目录（若目录尚未创建则先自动创建）。</summary>
    bool OpenDirectory(string directoryPath, out string? errorMessage);

    /// <summary>复制纯文本到系统剪贴板。</summary>
    bool CopyTextToClipboard(string text, out string? errorMessage);

    /// <summary>使用系统默认浏览器打开指定的 HTTP/HTTPS 链接。</summary>
    bool OpenUrl(string url, out string? errorMessage);
}
