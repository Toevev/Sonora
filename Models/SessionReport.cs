using System.Globalization;
using System.Text.Json.Serialization;

namespace Sonora.Models;

/// <summary>单次早读或手动监测会话的达标评级。</summary>
public enum SessionComplianceLevel
{
    /// <summary>达标率 &gt;= 90%，朗读状态良好。</summary>
    Good,

    /// <summary>达标率 75% ~ 89.9%，整体平稳。</summary>
    Steady,

    /// <summary>达标率 &lt; 75%，建议提高音量。</summary>
    NeedsImprovement,
}

/// <summary>
/// 单次有效监测会话的纯本地统计简报（写入程序目录下的 history.json）。
/// </summary>
public sealed class SessionReport
{
    public const string DefaultManualSourceLabel = "手动监测";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTime StartedAt { get; set; }

    public DateTime EndedAt { get; set; }

    public string SourceLabel { get; set; } = DefaultManualSourceLabel;

    public double EffectiveDurationSeconds { get; set; }

    /// <summary>音量达标率（0~100%，保留 1 位小数）。</summary>
    public double ComplianceRate { get; set; }

    /// <summary>低音量警告触发次数。</summary>
    public int AlertCount { get; set; }

    /// <summary>有效时段平均分贝（dB，保留 1 位小数）。</summary>
    public double AverageDecibels { get; set; }

    [JsonIgnore]
    public SessionComplianceLevel ComplianceLevel => ResolveComplianceLevel(ComplianceRate);

    [JsonIgnore]
    public string StatusBadgeText => ResolveStatusBadgeText(ComplianceLevel);

    [JsonIgnore]
    public string TimeRangeText => StartedAt.Date == EndedAt.Date
        ? $"{StartedAt:HH:mm} - {EndedAt:HH:mm}"
        : $"{StartedAt:MM/dd HH:mm} - {EndedAt:MM/dd HH:mm}";

    [JsonIgnore]
    public string HeaderMetaText => string.IsNullOrWhiteSpace(SourceLabel)
        ? TimeRangeText
        : $"{SourceLabel} · {TimeRangeText}";

    [JsonIgnore]
    public string HistoryDateAndTimeText => StartedAt.Date == EndedAt.Date
        ? $"{StartedAt:MM/dd} {StartedAt:HH:mm} - {EndedAt:HH:mm}"
        : $"{StartedAt:MM/dd HH:mm} - {EndedAt:MM/dd HH:mm}";

    [JsonIgnore]
    public string EffectiveDurationText => FormatDuration(EffectiveDurationSeconds);

    public static SessionComplianceLevel ResolveComplianceLevel(double complianceRate) => complianceRate switch
    {
        >= 90.0 => SessionComplianceLevel.Good,
        >= 75.0 => SessionComplianceLevel.Steady,
        _ => SessionComplianceLevel.NeedsImprovement,
    };

    public static string ResolveStatusBadgeText(SessionComplianceLevel level) => level switch
    {
        SessionComplianceLevel.Good => "朗读状态良好",
        SessionComplianceLevel.Steady => "整体平稳",
        _ => "建议提高音量",
    };

    public static string FormatDuration(double totalSecondsRaw)
    {
        var totalSeconds = Math.Max(0, (int)Math.Round(totalSecondsRaw, MidpointRounding.AwayFromZero));
        if (totalSeconds < 60)
        {
            return $"{totalSeconds} 秒";
        }

        if (totalSeconds < 3600)
        {
            var minutes = totalSeconds / 60;
            var seconds = totalSeconds % 60;
            return seconds == 0 ? $"{minutes} 分钟" : $"{minutes} 分 {seconds} 秒";
        }

        var hours = totalSeconds / 3600;
        var remMinutes = (totalSeconds % 3600) / 60;
        return $"{hours} 小时 {remMinutes:00} 分";
    }

    [JsonIgnore]
    public string ComplianceRateText => ComplianceRate.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    [JsonIgnore]
    public string AlertCountText => AlertCount.ToString(CultureInfo.InvariantCulture) + " 次";

    [JsonIgnore]
    public string AverageDecibelsText => $"平均音量 {AverageDecibels.ToString("0.0", CultureInfo.InvariantCulture)} dB";

    [JsonIgnore]
    public string SummaryLineText =>
        $"{EffectiveDurationText} · 达标 {ComplianceRateText} · 提醒 {AlertCountText} · 均音 {AverageDecibels.ToString("0.0", CultureInfo.InvariantCulture)} dB";

    /// <summary>校验并夹紧反序列化后的字段，避免异常数据影响展示。</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            Id = Guid.NewGuid().ToString("N");
        }

        SourceLabel = string.IsNullOrWhiteSpace(SourceLabel)
            ? DefaultManualSourceLabel
            : SourceLabel.Trim();

        if (EndedAt < StartedAt)
        {
            EndedAt = StartedAt;
        }

        EffectiveDurationSeconds = double.IsFinite(EffectiveDurationSeconds)
            ? Math.Max(0, EffectiveDurationSeconds)
            : 0;

        ComplianceRate = double.IsFinite(ComplianceRate)
            ? Math.Round(Math.Clamp(ComplianceRate, 0.0, 100.0), 1, MidpointRounding.AwayFromZero)
            : 0;

        AlertCount = Math.Max(0, AlertCount);

        AverageDecibels = double.IsFinite(AverageDecibels)
            ? Math.Round(Math.Clamp(AverageDecibels, AppConfig.MinLevelDb, AppConfig.MaxLevelDb), 1, MidpointRounding.AwayFromZero)
            : AppConfig.MinLevelDb;
    }

    /// <summary>生成无历史记录时供「预览简报弹窗」使用的示例报告。</summary>
    public static SessionReport CreatePreviewSample(DateTime? now = null)
    {
        var date = (now ?? DateTime.Now).Date;
        return new SessionReport
        {
            Id = "preview-sample",
            StartedAt = date.AddHours(6).AddMinutes(30),
            EndedAt = date.AddHours(7).AddMinutes(25),
            SourceLabel = "工作日早读",
            EffectiveDurationSeconds = 3150,
            ComplianceRate = 93.6,
            AlertCount = 2,
            AverageDecibels = 67.8,
        };
    }
}
