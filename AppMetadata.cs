using System.Reflection;
using System.Runtime.InteropServices;

namespace Sonora;

/// <summary>
/// 应用元信息的唯一来源。UI 上的版本号 / 作者 / 版权 / 仓库与开源协议均从这里读取，
/// 版本号通过反射读取程序集，与 <c>Sonora.csproj</c> 中的
/// <c>&lt;Version&gt;/&lt;AssemblyVersion&gt;</c> 自动同步 —— 发版时只改 csproj，不需要改任何界面代码。
/// </summary>
public static class AppMetadata
{
    /// <summary>短产品名（用于配置/内部标识）。</summary>
    public const string ProductName = "Sonora";

    /// <summary>完整显示名称。</summary>
    public const string ProductDisplayName = "Sonora • 朗声";

    /// <summary>开发者。</summary>
    public const string Developer = "Samiko";

    /// <summary>开发者兼容别名。</summary>
    public const string Author = Developer;

    /// <summary>一句话定位。</summary>
    public const string Tagline = "早读音量监测与提醒";

    /// <summary>关于页简短说明。</summary>
    public const string Description =
        "只在声音持续过小时提醒大声朗读；声音达标时保持安静，不打扰早读。";

    /// <summary>GitHub 开源仓库地址。</summary>
    public const string RepoUrl = "https://github.com/Toevev/Sonora";

    /// <summary>GitHub Releases 下载与更新页地址。</summary>
    public const string ReleasesUrl = "https://github.com/Toevev/Sonora/releases";

    /// <summary>仓库短路径展示名。</summary>
    public const string RepoDisplayName = "Toevev/Sonora";

    /// <summary>开源协议名称。</summary>
    public const string LicenseName = "MIT License";

    /// <summary>开源仓库主页兼容常量。</summary>
    public const string ProjectUrl = RepoUrl;

    private static readonly Assembly SelfAssembly = typeof(AppMetadata).Assembly;

    /// <summary>纯版本号（剥离 InformationalVersion 中 + 后的提交哈希，用于后续更新比对）。</summary>
    public static string DisplayVersion { get; } = ResolveDisplayVersion();

    /// <summary>InformationalVersion 中 + 后面的前 7 位短哈希（无哈希时为空字符串）。</summary>
    public static string CommitHash { get; } = ResolveCommitHash();

    /// <summary>完整版本展示文本（有哈希时为 "26.12.1 (a1b2c3d)"，否则为 "26.12.1"）。</summary>
    public static string FullVersion { get; } = string.IsNullOrEmpty(CommitHash)
        ? DisplayVersion
        : $"{DisplayVersion} ({CommitHash})";

    /// <summary>语义化版本兼容属性（等同 <see cref="DisplayVersion"/>）。</summary>
    public static string Version => DisplayVersion;

    /// <summary>带 v 前缀的版本号，例如 v26.12.1。</summary>
    public static string VersionText => $"v{DisplayVersion}";

    /// <summary>底栏或摘要尾注：Sonora v26.12.1 · by Samiko。</summary>
    public static string AuthorFooterText => $"{ProductName} {VersionText} · by {Developer}";

    /// <summary>版权声明（读取程序集 CopyrightAttribute，与 csproj 同步）。</summary>
    public static string Copyright { get; } = ResolveCopyright();

    /// <summary>主页地址展示文本。</summary>
    public static string ProjectUrlDisplay => RepoUrl;

    /// <summary>关于页标题行：产品名 + 版本。</summary>
    public static string AboutTitle => $"{ProductName} {VersionText}";

    /// <summary>程序集级产品名（自检 / 诊断用，验证 csproj 元数据是否生效）。</summary>
    public static string? AssemblyProductName { get; } =
        SelfAssembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product;

    /// <summary>程序集级公司名（自检 / 诊断用）。</summary>
    public static string? AssemblyCompanyName { get; } =
        SelfAssembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company;

    /// <summary>程序集级标题（自检 / 诊断用）。</summary>
    public static string? AssemblyTitleName { get; } =
        SelfAssembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title;

    /// <summary>构建用于剪贴板复制的版本与系统环境摘要（不包含用户名或本地路径）。</summary>
    public static string BuildEnvironmentInfo() =>
        $"{ProductDisplayName} {FullVersion}{Environment.NewLine}" +
        $"OS: {RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture}){Environment.NewLine}" +
        $"Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})";

    private static string ResolveDisplayVersion()
    {
        var informational = SelfAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            var trimmed = (plusIndex >= 0 ? informational[..plusIndex] : informational).Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        var version = SelfAssembly.GetName().Version;
        if (version is null)
        {
            return "0.0.0";
        }

        return version.Build >= 0
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : $"{version.Major}.{version.Minor}.0";
    }

    private static string ResolveCommitHash()
    {
        var informational = SelfAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational))
        {
            return string.Empty;
        }

        var plusIndex = informational.IndexOf('+');
        if (plusIndex < 0 || plusIndex + 1 >= informational.Length)
        {
            return string.Empty;
        }

        var revision = informational[(plusIndex + 1)..].Trim();
        if (revision.Length == 0)
        {
            return string.Empty;
        }

        return revision.Length <= 7 ? revision : revision[..7];
    }

    private static string ResolveCopyright() =>
        SelfAssembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright
        ?? $"Copyright © 2026 {Developer}";
}
