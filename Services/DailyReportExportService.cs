using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using Sonora.Models;

namespace Sonora.Services;

/// <summary>
/// 每日早读统计简报离线 HTML 归档服务。
/// 每次写入有效会话后按日期合并当天全部有效记录，原子生成单文件自包含 HTML：
/// <c>Reports\YYYY-MM-DD.html</c>（默认位于 <see cref="AppContext.BaseDirectory"/> 下）。
/// </summary>
public sealed class DailyReportExportService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public DailyReportExportService(string? reportsDirectory = null)
    {
        ReportsDirectory = string.IsNullOrWhiteSpace(reportsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Reports")
            : reportsDirectory;
    }

    public string ReportsDirectory { get; }

    public string? LastError { get; private set; }

    public string GetDailyReportPath(DateOnly date)
        => Path.Combine(ReportsDirectory, $"{date:yyyy-MM-dd}.html");

    public string GetSampleReportPath(DateOnly date)
        => Path.Combine(ReportsDirectory, $"示例简报_{date:yyyy-MM-dd}.html");

    /// <summary>
    /// 按日期汇总 <paramref name="allHistory"/> 中当天有效会话（>= 60s）并导出为离线 HTML。
    /// 当天无有效记录时返回 null；导出失败仅记录 <see cref="LastError"/>，绝不抛异常阻断主流程。
    /// </summary>
    public string? ExportDailyReport(DateOnly date, IReadOnlyList<SessionReport> allHistory)
    {
        ArgumentNullException.ThrowIfNull(allHistory);

        var dayReports = allHistory
            .Where(r => r is not null
                        && DateOnly.FromDateTime(r.EndedAt) == date
                        && r.EffectiveDurationSeconds >= SessionStatsService.MinEffectiveDurationSeconds)
            .OrderBy(r => r.StartedAt)
            .ToList();

        if (dayReports.Count == 0)
        {
            return null;
        }

        return WriteHtmlReport(GetDailyReportPath(date), date, dayReports, isSample: false);
    }

    /// <summary>
    /// 生成不污染 history.json 的本地示例简报（供大屏/浏览器预览样式）。
    /// </summary>
    public string? ExportSampleReport(DateOnly? date = null)
    {
        var targetDate = date ?? new DateOnly(2026, 12, 9);
        var baseDate = targetDate.ToDateTime(TimeOnly.MinValue);

        List<SessionReport> sampleReports =
        [
            new SessionReport
            {
                Id = "sample-morning",
                StartedAt = baseDate.AddHours(6).AddMinutes(30),
                EndedAt = baseDate.AddHours(7).AddMinutes(25),
                SourceLabel = "工作日早读",
                EffectiveDurationSeconds = 3200,
                ComplianceRate = 94.2,
                AlertCount = 2,
                AverageDecibels = 68.4,
            },
            new SessionReport
            {
                Id = "sample-manual",
                StartedAt = baseDate.AddHours(7).AddMinutes(32),
                EndedAt = baseDate.AddHours(7).AddMinutes(40),
                SourceLabel = "手动监测",
                EffectiveDurationSeconds = 460,
                ComplianceRate = 84.5,
                AlertCount = 1,
                AverageDecibels = 61.8,
            },
        ];

        foreach (var item in sampleReports)
        {
            item.Normalize();
        }

        return WriteHtmlReport(GetSampleReportPath(targetDate), targetDate, sampleReports, isSample: true);
    }

    private string? WriteHtmlReport(
        string targetPath,
        DateOnly date,
        IReadOnlyList<SessionReport> dayReports,
        bool isSample)
    {
        LastError = null;
        var tempPath = targetPath + ".tmp";

        try
        {
            Directory.CreateDirectory(ReportsDirectory);
            var html = BuildHtml(date, dayReports, isSample);
            File.WriteAllText(tempPath, html, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"无法写入每日简报文件：{ex.Message}";
            TryDelete(tempPath);
            return null;
        }
        catch (Exception ex)
        {
            LastError = $"导出每日简报失败：{ex.Message}";
            TryDelete(tempPath);
            return null;
        }
    }

    private static string BuildHtml(DateOnly date, IReadOnlyList<SessionReport> dayReports, bool isSample)
    {
        var totalEffectiveSeconds = dayReports.Sum(r => Math.Max(0, r.EffectiveDurationSeconds));
        var safeDenominator = Math.Max(1.0, totalEffectiveSeconds);

        var weightedCompliance = Math.Round(
            Math.Clamp(dayReports.Sum(r => r.ComplianceRate * r.EffectiveDurationSeconds) / safeDenominator, 0.0, 100.0),
            1,
            MidpointRounding.AwayFromZero);

        var totalAlerts = dayReports.Sum(r => Math.Max(0, r.AlertCount));

        var weightedAvgDb = Math.Round(
            Math.Clamp(dayReports.Sum(r => r.AverageDecibels * r.EffectiveDurationSeconds) / safeDenominator, AppConfig.MinLevelDb, AppConfig.MaxLevelDb),
            1,
            MidpointRounding.AwayFromZero);

        var overallLevel = SessionReport.ResolveComplianceLevel(weightedCompliance);
        var overallStatusText = SessionReport.ResolveStatusBadgeText(overallLevel);
        var overallToneClass = ResolveToneClass(overallLevel);
        var totalDurationText = SessionReport.FormatDuration(totalEffectiveSeconds);
        var complianceText = weightedCompliance.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        var complianceWidth = weightedCompliance.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        var avgDbText = weightedAvgDb.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
        var weekdayText = FormatChineseDayOfWeek(date.DayOfWeek);
        var dateDisplayText = $"{date:yyyy 年 MM 月 dd 日} · {weekdayText}";
        var groupShareText =
            $"【早读简报 {date:yyyy-MM-dd} {weekdayText}】共 {dayReports.Count} 场有效监测，总有效时长 {totalDurationText}，综合达标率 {complianceText}，低音量提醒 {totalAlerts} 次，平均音量 {avgDbText}（{overallStatusText}）。";

        var rowsBuilder = new StringBuilder();
        foreach (var item in dayReports)
        {
            var itemToneClass = ResolveToneClass(item.ComplianceLevel);
            var itemDbText = item.AverageDecibels.ToString("0.0", CultureInfo.InvariantCulture) + " dB";

            rowsBuilder.AppendLine("            <tr>");
            rowsBuilder.AppendLine($"              <td class=\"mono\">{Encode(item.TimeRangeText)}</td>");
            rowsBuilder.AppendLine($"              <td><span class=\"source-pill\">{Encode(item.SourceLabel)}</span></td>");
            rowsBuilder.AppendLine($"              <td class=\"mono\">{Encode(item.EffectiveDurationText)}</td>");
            rowsBuilder.AppendLine($"              <td class=\"mono\"><span class=\"rate-text tone-{itemToneClass}\">{Encode(item.ComplianceRateText)}</span></td>");
            rowsBuilder.AppendLine($"              <td class=\"mono\">{Encode(item.AlertCountText)}</td>");
            rowsBuilder.AppendLine($"              <td class=\"mono\">{Encode(itemDbText)}</td>");
            rowsBuilder.AppendLine("            </tr>");
        }

        var sampleBadgeHtml = isSample
            ? "<span class=\"meta-badge meta-sample\">示例预览</span>"
            : string.Empty;

        return $$"""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Sonora · 早读每日简报 {{date:yyyy-MM-dd}}</title>
  <style>
    :root {
      --bg-page: #f4f6f9;
      --bg-card: #ffffff;
      --bg-subtle: #f7f8fa;
      --bg-track: #e6e9ef;
      --border-card: rgba(15, 23, 42, 0.08);
      --border-divider: rgba(15, 23, 42, 0.08);
      --text-primary: #181c24;
      --text-secondary: #5c6473;
      --text-tertiary: #848c99;
      --accent: #0f6cbd;
      --tone-good: #0e7a3e;
      --tone-good-bg: rgba(14, 122, 62, 0.11);
      --tone-steady: #b35c00;
      --tone-steady-bg: rgba(179, 92, 0, 0.12);
      --tone-low: #c42b1c;
      --tone-low-bg: rgba(196, 43, 28, 0.11);
      --shadow-card: 0 8px 28px rgba(15, 23, 42, 0.06);
      --radius-lg: 16px;
      --radius-md: 12px;
      --radius-sm: 8px;
    }

    @media (prefers-color-scheme: dark) {
      :root {
        --bg-page: #14161b;
        --bg-card: #1d2027;
        --bg-subtle: #252932;
        --bg-track: #313642;
        --border-card: rgba(255, 255, 255, 0.10);
        --border-divider: rgba(255, 255, 255, 0.09);
        --text-primary: #f1f4f9;
        --text-secondary: #adb5c4;
        --text-tertiary: #7e8798;
        --accent: #60cdff;
        --tone-good: #4cc38a;
        --tone-good-bg: rgba(76, 195, 138, 0.16);
        --tone-steady: #f2a93b;
        --tone-steady-bg: rgba(242, 169, 59, 0.16);
        --tone-low: #ff6a5c;
        --tone-low-bg: rgba(255, 106, 92, 0.16);
        --shadow-card: 0 12px 32px rgba(0, 0, 0, 0.36);
      }
    }

    * {
      box-sizing: border-box;
    }

    body {
      margin: 0;
      padding: 28px 18px 40px;
      background: var(--bg-page);
      color: var(--text-primary);
      font-family: "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", "PingFang SC", sans-serif;
      line-height: 1.5;
      -webkit-font-smoothing: antialiased;
    }

    .container {
      max-width: 860px;
      margin: 0 auto;
      display: flex;
      flex-direction: column;
      gap: 16px;
    }

    .card {
      background: var(--bg-card);
      border: 1px solid var(--border-card);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-card);
      padding: 22px 24px;
    }

    .header-row {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: center;
      gap: 12px;
    }

    .brand-title {
      margin: 0;
      font-size: 22px;
      font-weight: 650;
      letter-spacing: -0.01em;
    }

    .date-sub {
      margin: 4px 0 0;
      font-size: 14px;
      color: var(--text-secondary);
    }

    .badges {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
    }

    .meta-badge {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      padding: 5px 11px;
      border-radius: 999px;
      font-size: 12.5px;
      font-weight: 600;
      background: var(--bg-subtle);
      border: 1px solid var(--border-card);
      color: var(--text-secondary);
    }

    .meta-sample {
      color: var(--accent);
    }

    .status-dot {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: currentColor;
    }

    .tone-good {
      color: var(--tone-good);
    }

    .tone-steady {
      color: var(--tone-steady);
    }

    .tone-low {
      color: var(--tone-low);
    }

    .badge-good {
      color: var(--tone-good);
      background: var(--tone-good-bg);
      border-color: transparent;
    }

    .badge-steady {
      color: var(--tone-steady);
      background: var(--tone-steady-bg);
      border-color: transparent;
    }

    .badge-low {
      color: var(--tone-low);
      background: var(--tone-low-bg);
      border-color: transparent;
    }

    .section-title {
      margin: 0 0 14px;
      font-size: 13px;
      font-weight: 600;
      color: var(--text-secondary);
      letter-spacing: 0.02em;
    }

    .kpi-grid {
      display: grid;
      grid-template-columns: repeat(4, minmax(0, 1fr));
      gap: 12px;
    }

    .kpi-tile {
      background: var(--bg-subtle);
      border: 1px solid var(--border-card);
      border-radius: var(--radius-md);
      padding: 14px 16px;
    }

    .kpi-label {
      font-size: 12.5px;
      color: var(--text-secondary);
    }

    .kpi-value {
      margin-top: 6px;
      font-size: 24px;
      font-weight: 700;
      font-variant-numeric: tabular-nums;
      letter-spacing: -0.01em;
    }

    .progress-track {
      margin-top: 10px;
      height: 5px;
      border-radius: 999px;
      background: var(--bg-track);
      overflow: hidden;
    }

    .progress-fill {
      height: 100%;
      border-radius: 999px;
      background: currentColor;
    }

    .table-wrap {
      overflow-x: auto;
    }

    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 14px;
    }

    th, td {
      text-align: left;
      padding: 12px 10px;
      border-bottom: 1px solid var(--border-divider);
      white-space: nowrap;
    }

    th {
      font-size: 12.5px;
      font-weight: 600;
      color: var(--text-secondary);
      padding-top: 4px;
    }

    tbody tr:last-child td {
      border-bottom: none;
      padding-bottom: 4px;
    }

    .mono {
      font-variant-numeric: tabular-nums;
    }

    .source-pill {
      display: inline-block;
      padding: 2px 9px;
      border-radius: var(--radius-sm);
      background: var(--bg-subtle);
      border: 1px solid var(--border-card);
      font-size: 13px;
      font-weight: 500;
    }

    .rate-text {
      font-weight: 700;
    }

    .share-box {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      background: var(--bg-subtle);
      border: 1px solid var(--border-card);
      border-radius: var(--radius-md);
      padding: 12px 14px;
    }

    .share-text {
      flex: 1 1 420px;
      margin: 0;
      font-size: 13.5px;
      color: var(--text-primary);
      user-select: all;
    }

    .copy-btn {
      appearance: none;
      border: 1px solid var(--border-card);
      background: var(--bg-card);
      color: var(--text-primary);
      border-radius: var(--radius-sm);
      padding: 8px 14px;
      min-height: 38px;
      font-size: 13px;
      font-weight: 600;
      cursor: pointer;
    }

    .copy-btn:hover {
      border-color: var(--accent);
      color: var(--accent);
    }

    .footer {
      text-align: center;
      font-size: 12px;
      color: var(--text-tertiary);
      padding-top: 4px;
    }

    @media (max-width: 720px) {
      .kpi-grid {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }

      .card {
        padding: 18px 16px;
      }
    }

    @media print {
      body {
        background: #ffffff;
        color: #111111;
        padding: 0;
      }

      .card {
        box-shadow: none;
        border: 1px solid #d4d8e0;
        break-inside: avoid;
      }

      .copy-btn {
        display: none;
      }
    }
  </style>
</head>
<body>
  <main class="container">
    <header class="card">
      <div class="header-row">
        <div>
          <h1 class="brand-title">Sonora · 早读每日简报</h1>
          <p class="date-sub">{{Encode(dateDisplayText)}}</p>
        </div>
        <div class="badges">
          {{sampleBadgeHtml}}
          <span class="meta-badge">当日共 {{dayReports.Count}} 场有效监测</span>
          <span class="meta-badge badge-{{overallToneClass}}">
            <span class="status-dot"></span>
            {{Encode(overallStatusText)}}
          </span>
        </div>
      </div>
    </header>

    <section class="card">
      <h2 class="section-title">当日汇总</h2>
      <div class="kpi-grid">
        <div class="kpi-tile">
          <div class="kpi-label">总有效监测时长</div>
          <div class="kpi-value">{{Encode(totalDurationText)}}</div>
        </div>
        <div class="kpi-tile">
          <div class="kpi-label">加权综合达标率</div>
          <div class="kpi-value tone-{{overallToneClass}}">{{Encode(complianceText)}}</div>
          <div class="progress-track tone-{{overallToneClass}}">
            <div class="progress-fill" style="width: {{complianceWidth}};"></div>
          </div>
        </div>
        <div class="kpi-tile">
          <div class="kpi-label">总低音量提醒</div>
          <div class="kpi-value">{{totalAlerts}} 次</div>
        </div>
        <div class="kpi-tile">
          <div class="kpi-label">综合平均音量</div>
          <div class="kpi-value">{{Encode(avgDbText)}}</div>
        </div>
      </div>
    </section>

    <section class="card">
      <h2 class="section-title">分时段明细</h2>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th>时段</th>
              <th>来源</th>
              <th>有效时长</th>
              <th>音量达标率</th>
              <th>低音量提醒</th>
              <th>平均音量</th>
            </tr>
          </thead>
          <tbody>
{{rowsBuilder}}          </tbody>
        </table>
      </div>
    </section>

    <section class="card">
      <h2 class="section-title">发群纯文本摘要</h2>
      <div class="share-box">
        <p id="shareSummaryText" class="share-text">{{Encode(groupShareText)}}</p>
        <button id="copySummaryBtn" type="button" class="copy-btn" onclick="copyShareSummary()">复制摘要</button>
      </div>
    </section>

    <footer class="footer">Generated by Sonora · Samiko</footer>
  </main>

  <script>
    function copyShareSummary() {
      var textEl = document.getElementById("shareSummaryText");
      var btnEl = document.getElementById("copySummaryBtn");
      if (!textEl || !btnEl) return;
      var text = textEl.textContent || "";

      function markCopied() {
        btnEl.textContent = "已复制";
        window.setTimeout(function () { btnEl.textContent = "复制摘要"; }, 1800);
      }

      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(markCopied).catch(fallbackSelect);
      } else {
        fallbackSelect();
      }

      function fallbackSelect() {
        var selection = window.getSelection();
        var range = document.createRange();
        range.selectNodeContents(textEl);
        selection.removeAllRanges();
        selection.addRange(range);
        try {
          if (document.execCommand("copy")) {
            markCopied();
          }
        } catch (e) {
          // 保留选中状态供手动 Ctrl+C
        }
      }
    }
  </script>
</body>
</html>
""";
    }

    private static string ResolveToneClass(SessionComplianceLevel level) => level switch
    {
        SessionComplianceLevel.Good => "good",
        SessionComplianceLevel.Steady => "steady",
        _ => "low",
    };

    private static string FormatChineseDayOfWeek(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        DayOfWeek.Sunday => "星期日",
        _ => string.Empty,
    };

    private static string Encode(string? value)
        => WebUtility.HtmlEncode(value ?? string.Empty);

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
