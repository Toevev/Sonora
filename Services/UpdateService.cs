using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sonora.Models;

namespace Sonora.Services;

/// <summary>
/// 客户端自更新服务：
/// 1. 按优先级探测更新清单（单源 5 秒超时，失败或非合法 JSON 自动切下一源）；
/// 2. 使用 <see cref="System.Version"/> 比对 <see cref="AppMetadata.DisplayVersion"/> 与远端版本；
/// 3. 下载更新包时强制校验 SHA-256（防校园网认证页劫持返回 HTML 伪装 200 OK）；
/// 4. 校验通过后解压至 <c>_update_staging\</c> 并生成免管理员权限的独立 PowerShell 原子替换脚本。
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string StagingFolderName = "_update_staging";
    public const string ExecutableFileName = "Sonora.exe";
    public const string BackupFileName = "Sonora.exe.bak";
    public const string UpdateScriptFileName = "apply_update.ps1";

    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly IReadOnlyList<UpdateSourceEndpoint> _sources;
    private readonly string _baseDirectory;
    private readonly string _currentVersion;
    private readonly TimeSpan _perSourceTimeout;
    private readonly TimeSpan _downloadHeadersTimeout;
    private readonly TimeSpan _streamReadIdleTimeout;
    private bool _disposed;

    public UpdateService(
        HttpClient? httpClient = null,
        IReadOnlyList<UpdateSourceEndpoint>? sources = null,
        string? baseDirectory = null,
        string? currentVersion = null,
        TimeSpan? perSourceTimeout = null,
        TimeSpan? downloadHeadersTimeout = null,
        TimeSpan? streamReadIdleTimeout = null)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _sources = sources is { Count: > 0 } ? sources : UpdateSources.DefaultSources;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? AppMetadata.DisplayVersion
            : currentVersion;
        _perSourceTimeout = perSourceTimeout is { } customTimeout && customTimeout > TimeSpan.Zero
            ? customTimeout
            : UpdateSources.PerSourceTimeout;
        _downloadHeadersTimeout = downloadHeadersTimeout is { } customHeadersTimeout && customHeadersTimeout > TimeSpan.Zero
            ? customHeadersTimeout
            : UpdateSources.DownloadResponseHeadersTimeout;
        _streamReadIdleTimeout = streamReadIdleTimeout is { } customReadTimeout && customReadTimeout > TimeSpan.Zero
            ? customReadTimeout
            : UpdateSources.DownloadReadIdleTimeout;
    }

    public string StagingDirectory => Path.Combine(_baseDirectory, StagingFolderName);

    public string CurrentVersion => _currentVersion;

    // ------------------------------------------------------------------
    // 1. 版本号解析与比对（基于 System.Version）
    // ------------------------------------------------------------------

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].TrimStart();
        }

        var separatorIndex = trimmed.IndexOfAny(['+', '-']);
        if (separatorIndex >= 0)
        {
            trimmed = trimmed[..separatorIndex].Trim();
        }

        if (!Version.TryParse(trimmed, out var parsed) || parsed is null)
        {
            return false;
        }

        version = new Version(
            parsed.Major,
            parsed.Minor,
            parsed.Build >= 0 ? parsed.Build : 0,
            parsed.Revision >= 0 ? parsed.Revision : 0);
        return true;
    }

    public static int CompareVersions(string? currentVersion, string? remoteVersion)
    {
        if (!TryParseVersion(currentVersion, out var current))
        {
            throw new ArgumentException($"无效的当前版本号：{currentVersion}", nameof(currentVersion));
        }

        if (!TryParseVersion(remoteVersion, out var remote))
        {
            throw new ArgumentException($"无效的远端版本号：{remoteVersion}", nameof(remoteVersion));
        }

        return remote.CompareTo(current);
    }

    public static bool IsNewerVersion(string? currentVersion, string? remoteVersion)
        => TryParseVersion(currentVersion, out var current)
           && TryParseVersion(remoteVersion, out var remote)
           && remote > current;

    // ------------------------------------------------------------------
    // 2. 更新清单探测（5 秒单源超时 + 自动降级切换）
    // ------------------------------------------------------------------

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string? lastFailure = null;

        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                sourceCts.CancelAfter(_perSourceTimeout);

                using var request = new HttpRequestMessage(HttpMethod.Get, source.ManifestUrl);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, sourceCts.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    lastFailure = $"{source.Name} 返回状态 {(int)response.StatusCode}";
                    continue;
                }

                if (IsHtmlContentType(response))
                {
                    lastFailure = $"{source.Name} 返回网页内容（可能被网络认证劫持）";
                    continue;
                }

                var rawJson = await response.Content.ReadAsStringAsync(sourceCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    lastFailure = $"{source.Name} 返回空的更新清单";
                    continue;
                }

                UpdateManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<UpdateManifest>(rawJson, ManifestJsonOptions);
                }
                catch (JsonException)
                {
                    lastFailure = $"{source.Name} 返回非合法 JSON";
                    continue;
                }

                if (manifest is null)
                {
                    lastFailure = $"{source.Name} 更新清单为空";
                    continue;
                }

                if (!manifest.TryValidate(out var validationError))
                {
                    lastFailure = $"{source.Name}：{validationError}";
                    continue;
                }

                manifest.Sha256 = manifest.Sha256.Trim().ToLowerInvariant();
                manifest.Notes ??= new List<string>();

                var hasUpdate = IsNewerVersion(_currentVersion, manifest.Version);
                return new UpdateCheckResult(
                    hasUpdate ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                    manifest,
                    source,
                    ErrorMessage: null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastFailure = $"{source.Name} 请求超时";
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                lastFailure = $"{source.Name} 连接失败：{ex.Message}";
            }
        }

        return new UpdateCheckResult(
            UpdateCheckStatus.Failed,
            Manifest: null,
            ResolvedSource: null,
            ErrorMessage: string.IsNullOrWhiteSpace(lastFailure)
                ? "无法连接任何更新源，请检查网络后重试。"
                : $"检查更新失败：{lastFailure}");
    }

    // ------------------------------------------------------------------
    // 3. 下载更新包与强制 SHA-256 校验（多源加速队列 + 防劫持回退）
    // ------------------------------------------------------------------

    /// <summary>
    /// 构建有序下载候选 URL 队列：
    /// 先按顺序保留清单 <c>download_urls</c> 中的合法 <c>https://</c> 链接，
    /// 再将内置默认更新源生成的下载链接追加至队列末尾并按忽略大小写去重。
    /// </summary>
    public static IReadOnlyList<string> BuildDownloadCandidateUrls(
        UpdateManifest manifest,
        IReadOnlyList<UpdateSourceEndpoint> defaultSources)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(defaultSources);

        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static void TryAddHttpsUrl(string? rawUrl, List<string> target, HashSet<string> dedup)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return;
            }

            var trimmed = rawUrl.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                return;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                return;
            }

            var canonical = uri.AbsoluteUri;
            if (dedup.Add(canonical))
            {
                target.Add(canonical);
            }
        }

        if (manifest.DownloadUrls is { Count: > 0 })
        {
            foreach (var rawUrl in manifest.DownloadUrls)
            {
                TryAddHttpsUrl(rawUrl, candidates, seen);
            }
        }

        foreach (var source in defaultSources)
        {
            TryAddHttpsUrl(source.BuildDownloadUrl(manifest.Version, manifest.AssetName), candidates, seen);
        }

        return candidates;
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        UpdateManifest manifest,
        UpdateSourceEndpoint? preferredSource = null,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(manifest);

        if (!manifest.TryValidate(out var validationError))
        {
            return new UpdateDownloadResult(false, null, null, false, validationError);
        }

        Directory.CreateDirectory(StagingDirectory);

        var expectedHash = manifest.Sha256.Trim().ToLowerInvariant();
        var finalPath = Path.Combine(StagingDirectory, manifest.AssetName);
        var tempDownloadPath = finalPath + ".download";

        var orderedSources = OrderSources(preferredSource);
        var candidateUrls = BuildDownloadCandidateUrls(manifest, orderedSources);
        var anyHashMismatch = false;
        string? lastError = null;

        foreach (var downloadUrl in candidateUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDeleteFile(tempDownloadPath);

            var nodeHost = TryExtractHost(downloadUrl);
            var matchedSource = MatchSourceByHost(orderedSources, nodeHost);

            try
            {
                progress?.Report(new UpdateDownloadProgress(0, null, 0, nodeHost));

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(_downloadHeadersTimeout);

                using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
                using var response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    lastError = $"{nodeHost} 下载返回状态 {(int)response.StatusCode}";
                    continue;
                }

                if (IsHtmlContentType(response))
                {
                    anyHashMismatch = true;
                    lastError = $"{nodeHost} 返回网页内容而非安装包（可能被网络认证页劫持），已拒绝";
                    continue;
                }

                var totalBytes = response.Content.Headers.ContentLength;
                string actualHash;

                using (var remoteStream = await response.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false))
                using (var fileStream = new FileStream(
                                 tempDownloadPath,
                                 FileMode.Create,
                                 FileAccess.Write,
                                 FileShare.None,
                                 bufferSize: 81920,
                                 useAsync: true))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920];
                    long received = 0;

                    while (true)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        readCts.CancelAfter(_streamReadIdleTimeout);

                        var read = await remoteStream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, read);
                        received += read;

                        var pct = totalBytes is > 0
                            ? Math.Clamp(received * 100.0 / totalBytes.Value, 0, 100)
                            : 0;
                        progress?.Report(new UpdateDownloadProgress(received, totalBytes, pct, nodeHost));
                    }

                    await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                }

                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(tempDownloadPath);
                    anyHashMismatch = true;
                    lastError = $"{nodeHost} 安装包 SHA-256 校验未通过（可能被网络劫持或文件损坏），已自动删除临时文件";
                    continue;
                }

                File.Move(tempDownloadPath, finalPath, overwrite: true);
                return new UpdateDownloadResult(true, finalPath, matchedSource, false, null, downloadUrl);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(tempDownloadPath);
                lastError = $"{nodeHost} 下载超时或连接中断";
            }
            catch (OperationCanceledException)
            {
                TryDeleteFile(tempDownloadPath);
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                TryDeleteFile(tempDownloadPath);
                lastError = $"{nodeHost} 下载失败：{ex.Message}";
            }
        }

        TryDeleteFile(tempDownloadPath);
        return new UpdateDownloadResult(
            false,
            null,
            null,
            anyHashMismatch,
            lastError ?? "下载更新包失败，请稍后重试或改用浏览器手动下载。");
    }

    public static string ComputeSha256Hex(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<bool> VerifyFileSha256Async(
        string filePath,
        string expectedSha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedSha256))
        {
            return false;
        }

        var actual = await ComputeFileSha256Async(filePath, cancellationToken).ConfigureAwait(false);
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------
    // 4. 暂存解压与免管理员原子替换脚本
    // ------------------------------------------------------------------

    public UpdateStageResult StageAndPrepareScript(string verifiedZipPath, int currentProcessId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(verifiedZipPath) || !File.Exists(verifiedZipPath))
        {
            return new UpdateStageResult(false, null, null, "未找到已校验的安装包文件。");
        }

        var stagingDir = StagingDirectory;
        var payloadDir = Path.Combine(stagingDir, "payload");
        var scriptPath = Path.Combine(stagingDir, UpdateScriptFileName);

        try
        {
            TryDeleteDirectory(payloadDir);
            Directory.CreateDirectory(payloadDir);

            ExtractZipSafely(verifiedZipPath, payloadDir);

            var effectivePayloadDir = ResolvePayloadRoot(payloadDir);
            if (!File.Exists(Path.Combine(effectivePayloadDir, ExecutableFileName)))
            {
                TryDeleteDirectory(payloadDir);
                return new UpdateStageResult(false, stagingDir, null, $"更新包中缺少 {ExecutableFileName}，已取消安装。");
            }

            var appDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_baseDirectory));
            var scriptContent = BuildUpdateScriptContent(
                currentProcessId,
                appDir,
                Path.GetFullPath(stagingDir),
                Path.GetFullPath(effectivePayloadDir),
                ExecutableFileName);

            File.WriteAllText(scriptPath, scriptContent, Utf8WithBom);
            return new UpdateStageResult(true, stagingDir, scriptPath, null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(payloadDir);
            return new UpdateStageResult(false, stagingDir, null, $"解压更新包失败：{ex.Message}");
        }
    }

    public static string BuildUpdateScriptContent(
        int targetPid,
        string appDir,
        string stagingDir,
        string payloadDir,
        string exeName = ExecutableFileName)
    {
        static string EscapePsSingleQuoted(string value) => value.Replace("'", "''", StringComparison.Ordinal);

        var safeAppDir = EscapePsSingleQuoted(appDir);
        var safeStagingDir = EscapePsSingleQuoted(stagingDir);
        var safePayloadDir = EscapePsSingleQuoted(payloadDir);
        var safeExeName = EscapePsSingleQuoted(exeName);

        return $$"""
            $ErrorActionPreference = 'Stop'

            $TargetPid = {{targetPid}}
            $AppDir = '{{safeAppDir}}'
            $StagingDir = '{{safeStagingDir}}'
            $PayloadDir = '{{safePayloadDir}}'
            $ExeName = '{{safeExeName}}'

            $TargetExe = Join-Path $AppDir $ExeName
            $BackupExe = Join-Path $AppDir ($ExeName + '.bak')

            # 1. 等待原主进程退出（最多 10 秒）
            $deadline = (Get-Date).AddSeconds(10)
            while ((Get-Date) -lt $deadline) {
                $proc = Get-Process -Id $TargetPid -ErrorAction SilentlyContinue
                if ($null -eq $proc) {
                    break
                }
                Start-Sleep -Milliseconds 200
            }

            $stillAlive = Get-Process -Id $TargetPid -ErrorAction SilentlyContinue
            if ($null -ne $stillAlive) {
                exit 1
            }

            Start-Sleep -Milliseconds 300

            # 受保护的用户配置、历史记录与简报目录，绝不覆盖
            $ProtectedTopLevel = @(
                'config.json',
                'config.bad.json',
                'config.json.tmp',
                'history.json',
                'history.bad.json',
                'history.json.tmp',
                'Reports',
                '_update_staging',
                'Sonora.exe.bak'
            )

            function Test-ProtectedPath {
                param([string]$RelativePath)
                $normalized = $RelativePath.Replace('/', '\').TrimStart('\')
                if ([string]::IsNullOrWhiteSpace($normalized)) { return $true }
                $firstSegment = ($normalized -split '\\')[0]
                foreach ($item in $ProtectedTopLevel) {
                    if ($firstSegment.Equals($item, [System.StringComparison]::OrdinalIgnoreCase)) {
                        return $true
                    }
                }
                if ($normalized.EndsWith('.log', [System.StringComparison]::OrdinalIgnoreCase)) {
                    return $true
                }
                return $false
            }

            function Restore-BackupAndRestart {
                try {
                    if (Test-Path -LiteralPath $BackupExe) {
                        Copy-Item -LiteralPath $BackupExe -Destination $TargetExe -Force
                        Remove-Item -LiteralPath $BackupExe -Force -ErrorAction SilentlyContinue
                    }
                    if (Test-Path -LiteralPath $TargetExe) {
                        Start-Process -FilePath $TargetExe -WorkingDirectory $AppDir | Out-Null
                    }
                }
                catch {
                }
            }

            # 2. 备份旧 Sonora.exe 为 Sonora.exe.bak
            if (Test-Path -LiteralPath $TargetExe) {
                $backedUp = $false
                for ($attempt = 0; $attempt -lt 10; $attempt++) {
                    try {
                        Copy-Item -LiteralPath $TargetExe -Destination $BackupExe -Force
                        $backedUp = $true
                        break
                    }
                    catch {
                        Start-Sleep -Milliseconds 250
                    }
                }
                if (-not $backedUp) {
                    exit 2
                }
            }

            # 3. 覆盖可执行文件与程序资源，跳过配置与简报目录
            try {
                $payloadPrefix = $PayloadDir.TrimEnd('\') + '\'
                Get-ChildItem -LiteralPath $PayloadDir -Recurse -Force | ForEach-Object {
                    $full = $_.FullName
                    if (-not $full.StartsWith($payloadPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                        return
                    }

                    $rel = $full.Substring($payloadPrefix.Length)
                    if (Test-ProtectedPath -RelativePath $rel) {
                        return
                    }

                    $dest = Join-Path $AppDir $rel
                    if ($_.PSIsContainer) {
                        if (-not (Test-Path -LiteralPath $dest)) {
                            New-Item -ItemType Directory -Path $dest -Force | Out-Null
                        }
                        return
                    }

                    $destParent = Split-Path -Parent $dest
                    if (-not [string]::IsNullOrWhiteSpace($destParent) -and -not (Test-Path -LiteralPath $destParent)) {
                        New-Item -ItemType Directory -Path $destParent -Force | Out-Null
                    }

                    $copied = $false
                    for ($attempt = 0; $attempt -lt 10; $attempt++) {
                        try {
                            Copy-Item -LiteralPath $full -Destination $dest -Force
                            $copied = $true
                            break
                        }
                        catch {
                            Start-Sleep -Milliseconds 250
                        }
                    }

                    if (-not $copied) {
                        throw "无法写入文件: $dest"
                    }
                }
            }
            catch {
                Restore-BackupAndRestart
                exit 3
            }

            # 4. 拉起新版 Sonora.exe；若拉起失败则回滚 .bak
            $launched = $null
            try {
                $launched = Start-Process -FilePath $TargetExe -WorkingDirectory $AppDir -PassThru
                Start-Sleep -Milliseconds 800
                if ($null -eq $launched -or ($launched.HasExited -and $launched.ExitCode -ne 0)) {
                    throw "新版进程启动后异常退出"
                }
            }
            catch {
                Restore-BackupAndRestart
                exit 4
            }

            # 5. 清理备份与 staging 目录
            Remove-Item -LiteralPath $BackupExe -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $StagingDir -Recurse -Force -ErrorAction SilentlyContinue
            exit 0
            """;
    }

    public static bool LaunchUpdateScript(string scriptPath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
        {
            errorMessage = "未找到更新脚本。";
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                WorkingDirectory = Path.GetTempPath(),
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false,
            };

            var process = Process.Start(startInfo);
            if (process is null)
            {
                errorMessage = "无法启动后台更新脚本。";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法启动后台更新脚本：{ex.Message}";
            return false;
        }
    }

    public void CleanupLeftoverArtifacts()
    {
        TryDeleteFile(Path.Combine(_baseDirectory, BackupFileName));
        TryDeleteDirectory(StagingDirectory);
    }

    // ------------------------------------------------------------------
    // 内部辅助
    // ------------------------------------------------------------------

    private IReadOnlyList<UpdateSourceEndpoint> OrderSources(UpdateSourceEndpoint? preferredSource)
    {
        if (preferredSource is null)
        {
            return _sources;
        }

        var list = new List<UpdateSourceEndpoint>(_sources.Count) { preferredSource };
        foreach (var source in _sources)
        {
            if (!string.Equals(source.ManifestUrl, preferredSource.ManifestUrl, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(source);
            }
        }

        return list;
    }

    private static string TryExtractHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : url;

    private static UpdateSourceEndpoint? MatchSourceByHost(IReadOnlyList<UpdateSourceEndpoint> sources, string host)
    {
        foreach (var source in sources)
        {
            if (Uri.TryCreate(source.ManifestUrl, UriKind.Absolute, out var sourceUri)
                && string.Equals(sourceUri.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }
        }

        return null;
    }

    private static bool IsHtmlContentType(HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType)
            && mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (response.Content.Headers.TryGetValues("Content-Type", out var rawValues))
        {
            foreach (var raw in rawValues)
            {
                if (raw.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDestRoot += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var targetPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
            if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"更新包包含非法路径条目：{entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static string ResolvePayloadRoot(string payloadDir)
    {
        if (File.Exists(Path.Combine(payloadDir, ExecutableFileName)))
        {
            return payloadDir;
        }

        var subDirs = Directory.GetDirectories(payloadDir);
        if (subDirs.Length == 1 && Directory.GetFiles(payloadDir).Length == 0)
        {
            var nestedExe = Path.Combine(subDirs[0], ExecutableFileName);
            if (File.Exists(nestedExe))
            {
                return subDirs[0];
            }
        }

        return payloadDir;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Sonora/{AppMetadata.DisplayVersion}");
        return client;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // ignore
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
