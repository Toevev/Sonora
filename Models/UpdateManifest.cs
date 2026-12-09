using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sonora.Services;

namespace Sonora.Models;

/// <summary>
/// 更新清单（<c>latest.json</c>）数据模型。
/// 固定字段：version、pub_date、min_supported、asset_name、sha256、notes，
/// 可选扩展字段：download_urls（由更新代理动态注入的多节点加速直链队列）。
/// </summary>
public sealed partial class UpdateManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("pub_date")]
    public string PubDate { get; set; } = string.Empty;

    [JsonPropertyName("min_supported")]
    public string MinSupported { get; set; } = string.Empty;

    [JsonPropertyName("asset_name")]
    public string AssetName { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("notes")]
    public List<string> Notes { get; set; } = new();

    [JsonPropertyName("download_urls")]
    public List<string>? DownloadUrls { get; set; }

    public bool TryValidate(out string? errorMessage)
    {
        if (!UpdateService.TryParseVersion(Version, out _))
        {
            errorMessage = "更新清单中的 version 格式无效。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(AssetName)
            || AssetName.Contains("..", StringComparison.Ordinal)
            || AssetName.Contains('/')
            || AssetName.Contains('\\')
            || !AssetNameRegex().IsMatch(AssetName))
        {
            errorMessage = "更新清单中的 asset_name 格式无效或包含非法路径字符。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Sha256) || !Sha256Regex().IsMatch(Sha256.Trim()))
        {
            errorMessage = "更新清单中的 sha256 格式无效（必须为 64 位十六进制哈希）。";
            return false;
        }

        errorMessage = null;
        return true;
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex AssetNameRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Regex();
}

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    UpdateManifest? Manifest,
    UpdateSourceEndpoint? ResolvedSource,
    string? ErrorMessage);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double Percentage,
    string SourceName);

public sealed record UpdateDownloadResult(
    bool Succeeded,
    string? PackagePath,
    UpdateSourceEndpoint? UsedSource,
    bool HashMismatch,
    string? ErrorMessage,
    string? UsedDownloadUrl = null);

public sealed record UpdateStageResult(
    bool Succeeded,
    string? StagingDirectory,
    string? ScriptPath,
    string? ErrorMessage);
