using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sonora.Models;

namespace Sonora.Services;

/// <summary>
/// 配置读写。文件固定放在 <see cref="AppContext.BaseDirectory"/> 下，
/// 不使用 Assembly.Location（单文件发布时该值为空）、不写注册表、不写 AppData。
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // 允许中文原样输出，方便用户手工查看/修改
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public ConfigService(string? configPath = null)
    {
        ConfigPath = configPath ?? Path.Combine(AppContext.BaseDirectory, "config.json");
    }

    public string ConfigPath { get; }

    /// <summary>最近一次读写失败的原因（用于界面友好提示），成功时为 null。</summary>
    public string? LastError { get; private set; }

    /// <summary>读取配置；文件不存在或损坏时返回默认配置，绝不抛异常打断启动。</summary>
    public AppConfig Load()
    {
        LastError = null;

        try
        {
            if (!File.Exists(ConfigPath))
            {
                return new AppConfig();
            }

            var json = File.ReadAllText(ConfigPath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new AppConfig();
            }

            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (config is null)
            {
                return new AppConfig();
            }

            MigrateIfNeeded(config);
            config.Normalize();
            return config;
        }
        catch (JsonException)
        {
            LastError = "config.json 内容不是合法的 JSON，已使用默认设置（原文件已备份为 config.bad.json）。";
            BackupBrokenConfig();
            return new AppConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"无法读取配置文件，已使用默认设置：{ex.Message}";
            return new AppConfig();
        }
    }

    /// <summary>保存配置。先写临时文件再原子替换，避免写入中断导致配置损坏。</summary>
    public bool Save(AppConfig config)
    {
        // 始终以当前结构版本落盘，迁移逻辑只负责补齐旧字段
        config.ConfigVersion = AppConfig.CurrentConfigVersion;
        LastError = null;
        var tempPath = ConfigPath + ".tmp";

        try
        {
            var directory = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"无法保存配置文件（请检查程序目录是否可写）：{ex.Message}";
            TryDelete(tempPath);
            return false;
        }
        catch (Exception ex)
        {
            LastError = $"保存配置失败：{ex.Message}";
            TryDelete(tempPath);
            return false;
        }
    }

    /// <summary>
    /// 配置结构迁移入口：对旧版配置文件补齐新增字段默认值，
    /// 迁移完成后统一把版本号提升到 <see cref="AppConfig.CurrentConfigVersion"/>。
    /// </summary>
    private static void MigrateIfNeeded(AppConfig config)
    {
        if (config.ConfigVersion >= AppConfig.CurrentConfigVersion)
        {
            config.ConfigVersion = AppConfig.CurrentConfigVersion;
            return;
        }

        if (config.ConfigVersion < 2)
        {
            // v1 -> v2：bool 字段缺失时已由 AppConfig 默认值补齐为 true，此处确保规则列表完整
            if (config.ScheduleRules is null || config.ScheduleRules.Count == 0)
            {
                config.ScheduleRules = ScheduleRule.CreateDefaultRules();
            }
        }

        // v2 -> v3：ShowSessionSummary 在旧配置缺省时已由 AppConfig 属性默认值补齐为 true
        config.ConfigVersion = AppConfig.CurrentConfigVersion;
    }

    private void BackupBrokenConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                return;
            }

            var backupPath = Path.Combine(Path.GetDirectoryName(ConfigPath) ?? string.Empty, "config.bad.json");
            File.Copy(ConfigPath, backupPath, overwrite: true);
        }
        catch
        {
            // 备份只是尽力而为，失败不影响回退默认配置
        }
    }

    private static void TryDelete(string path)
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
}
