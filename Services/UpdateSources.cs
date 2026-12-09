namespace Sonora.Services;

/// <summary>单个更新源定义（清单地址与版本化下载模板）。</summary>
public sealed record UpdateSourceEndpoint(
    string Name,
    string ManifestUrl,
    string DownloadUrlTemplate)
{
    public string BuildDownloadUrl(string version, string assetName)
    {
        var normalizedVersion = (version ?? string.Empty).Trim().TrimStart('v', 'V');
        return DownloadUrlTemplate
            .Replace("{version}", Uri.EscapeDataString(normalizedVersion), StringComparison.Ordinal)
            .Replace("{asset_name}", Uri.EscapeDataString(assetName ?? string.Empty), StringComparison.Ordinal);
    }
}

/// <summary>
/// 集中定义客户端自更新源与超时常量。
/// 按优先级探测：先走自有域名中转，失败或返回非合法 JSON 时自动切换 GitHub Releases 直连兜底源。
/// </summary>
public static class UpdateSources
{
    public static readonly TimeSpan PerSourceTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan DownloadResponseHeadersTimeout = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan DownloadReadIdleTimeout = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan SilentCheckDelay = TimeSpan.FromSeconds(20);

    public const string PrimarySourceName = "自有加速源 (update.samiko.top)";
    public const string PrimaryManifestUrl = "https://update.samiko.top/sonora/latest.json";
    public const string PrimaryDownloadUrlTemplate = "https://update.samiko.top/sonora/download/v{version}/{asset_name}";

    public const string FallbackSourceName = "GitHub Releases 直连";
    public const string FallbackManifestUrl = "https://github.com/Toevev/Sonora/releases/latest/download/latest.json";
    public const string FallbackDownloadUrlTemplate = "https://github.com/Toevev/Sonora/releases/download/v{version}/{asset_name}";

    public static IReadOnlyList<UpdateSourceEndpoint> DefaultSources { get; } =
    [
        new UpdateSourceEndpoint(PrimarySourceName, PrimaryManifestUrl, PrimaryDownloadUrlTemplate),
        new UpdateSourceEndpoint(FallbackSourceName, FallbackManifestUrl, FallbackDownloadUrlTemplate),
    ];
}
