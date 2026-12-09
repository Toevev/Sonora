using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sonora.Models;

namespace Sonora.Services;

/// <summary>
/// 早读统计简报引擎与本地持久化服务（history.json）。
/// 职责：
/// 1. 追踪单次监测会话的有效时长、达标率、低音量提醒次数与加权平均分贝；
/// 2. 自动剔除麦克风静音、无信号（极低 RMS）或采样断流时段，不计入有效时长与达标率；
/// 3. 有效监测时长满 60 秒才生成并保存简报，最多滚动保留最近 60 条记录。
/// </summary>
public sealed class SessionStatsService
{
    public const double MinEffectiveDurationSeconds = 60.0;
    public const int MaxHistoryCount = 60;
    public const long MaxValidSampleGapMs = 1000;
    public const double SilenceRmsThreshold = 1e-6;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Func<DateTime> _nowProvider;
    private readonly DailyReportExportService _dailyExporter;
    private readonly List<SessionReport> _history = new();

    private bool _hasActiveSession;
    private string _sessionSourceLabel = SessionReport.DefaultManualSourceLabel;
    private DateTime _sessionStartedAt;
    private bool _hasLastSample;
    private bool _lastSampleWasValid;
    private long _lastSampleMs;
    private double _effectiveMs;
    private double _warningMs;
    private double _weightedDbMs;
    private int _alertCount;

    public SessionStatsService(
        string? historyPath = null,
        Func<DateTime>? nowProvider = null,
        DailyReportExportService? dailyExporter = null)
    {
        HistoryPath = historyPath ?? Path.Combine(AppContext.BaseDirectory, "history.json");
        _nowProvider = nowProvider ?? (() => DateTime.Now);

        var baseDir = Path.GetDirectoryName(HistoryPath);
        var defaultReportsDir = string.IsNullOrWhiteSpace(baseDir)
            ? Path.Combine(AppContext.BaseDirectory, "Reports")
            : Path.Combine(baseDir, "Reports");
        _dailyExporter = dailyExporter ?? new DailyReportExportService(defaultReportsDir);

        LoadHistory();
    }

    public string HistoryPath { get; }

    public string ReportsDirectory => _dailyExporter.ReportsDirectory;

    public DailyReportExportService DailyExporter => _dailyExporter;

    public string? LastError { get; private set; }

    public bool HasActiveSession => _hasActiveSession;

    public IReadOnlyList<SessionReport> History => _history;

    public SessionReport? LatestReport => _history.Count > 0 ? _history[0] : null;

    public event EventHandler? HistoryChanged;

    /// <summary>开启一次新的监测统计会话。</summary>
    public void BeginSession(string? sourceLabel, DateTime? startedAt = null)
    {
        _sessionSourceLabel = string.IsNullOrWhiteSpace(sourceLabel)
            ? SessionReport.DefaultManualSourceLabel
            : sourceLabel.Trim();
        _sessionStartedAt = startedAt ?? _nowProvider();
        _hasActiveSession = true;
        ResetAccumulators();
    }

    /// <summary>运行中切换麦克风设备时重置采样锚点，保持同一次会话统计不中断。</summary>
    public void PauseForDeviceSwitch()
    {
        if (!_hasActiveSession)
        {
            return;
        }

        _hasLastSample = false;
        _lastSampleWasValid = false;
    }

    /// <summary>
    /// 喂入一帧音频检测结果。
    /// 静音（<paramref name="isMuted"/>）、无信号（RMS 极低）或采样断流时段不计入有效时长，也不累计提醒次数。
    /// </summary>
    public void RecordSample(
        double db,
        double rms,
        long timestampMs,
        bool isWarning,
        bool warningStarted,
        bool isMuted = false)
    {
        if (!_hasActiveSession)
        {
            return;
        }

        var isValid = !isMuted
                      && double.IsFinite(db)
                      && double.IsFinite(rms)
                      && rms > SilenceRmsThreshold;

        if (!_hasLastSample)
        {
            _hasLastSample = true;
            _lastSampleMs = timestampMs;
            _lastSampleWasValid = isValid;
            if (isValid && warningStarted)
            {
                _alertCount++;
            }

            return;
        }

        var dtMs = timestampMs - _lastSampleMs;
        if (dtMs < 0)
        {
            // 时钟异常回退时重置锚点，避免出现负时长
            _lastSampleMs = timestampMs;
            _lastSampleWasValid = isValid;
            return;
        }

        if (isValid)
        {
            if (_lastSampleWasValid && dtMs > 0 && dtMs <= MaxValidSampleGapMs)
            {
                _effectiveMs += dtMs;
                if (isWarning)
                {
                    _warningMs += dtMs;
                }

                var clampedDb = Math.Clamp(db, AppConfig.MinLevelDb, AppConfig.MaxLevelDb);
                _weightedDbMs += clampedDb * dtMs;
            }

            if (warningStarted)
            {
                _alertCount++;
            }
        }

        _lastSampleMs = timestampMs;
        _lastSampleWasValid = isValid;
    }

    /// <summary>
    /// 结束当前统计会话；有效时长不足 60 秒时返回 null 且不落盘。
    /// </summary>
    public SessionReport? EndSession(bool persist = true, DateTime? endedAt = null)
    {
        if (!_hasActiveSession)
        {
            return null;
        }

        _hasActiveSession = false;
        var sourceLabel = _sessionSourceLabel;
        var startedAt = _sessionStartedAt;
        var effectiveMs = _effectiveMs;
        var warningMs = _warningMs;
        var weightedDbMs = _weightedDbMs;
        var alertCount = _alertCount;

        ResetAccumulators();

        var effectiveSeconds = effectiveMs / 1000.0;
        if (effectiveSeconds < MinEffectiveDurationSeconds || effectiveMs <= 0)
        {
            return null;
        }

        var endTime = endedAt ?? _nowProvider();
        if (endTime < startedAt)
        {
            endTime = startedAt;
        }

        var complianceRate = Math.Round(
            Math.Clamp((effectiveMs - warningMs) / effectiveMs * 100.0, 0.0, 100.0),
            1,
            MidpointRounding.AwayFromZero);

        var averageDb = Math.Round(
            Math.Clamp(weightedDbMs / effectiveMs, AppConfig.MinLevelDb, AppConfig.MaxLevelDb),
            1,
            MidpointRounding.AwayFromZero);

        var report = new SessionReport
        {
            Id = Guid.NewGuid().ToString("N"),
            StartedAt = startedAt,
            EndedAt = endTime,
            SourceLabel = sourceLabel,
            EffectiveDurationSeconds = Math.Round(effectiveSeconds, 1, MidpointRounding.AwayFromZero),
            ComplianceRate = complianceRate,
            AlertCount = alertCount,
            AverageDecibels = averageDb,
        };
        report.Normalize();

        if (persist)
        {
            AppendAndSave(report);
        }

        return report;
    }

    /// <summary>清空全部历史简报并同步落盘。</summary>
    public bool ClearHistory()
    {
        _history.Clear();
        var saved = SaveHistory();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    private void ResetAccumulators()
    {
        _hasLastSample = false;
        _lastSampleWasValid = false;
        _lastSampleMs = 0;
        _effectiveMs = 0;
        _warningMs = 0;
        _weightedDbMs = 0;
        _alertCount = 0;
    }

    private void AppendAndSave(SessionReport report)
    {
        _history.Insert(0, report);
        TrimAndSortHistory();
        SaveHistory();

        if (_dailyExporter.ExportDailyReport(DateOnly.FromDateTime(report.EndedAt), _history) is null
            && !string.IsNullOrWhiteSpace(_dailyExporter.LastError))
        {
            LastError ??= _dailyExporter.LastError;
        }

        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadHistory()
    {
        LastError = null;
        _history.Clear();

        try
        {
            if (!File.Exists(HistoryPath))
            {
                return;
            }

            var json = File.ReadAllText(HistoryPath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var items = JsonSerializer.Deserialize<List<SessionReport>>(json, JsonOptions);
            if (items is null)
            {
                return;
            }

            foreach (var item in items)
            {
                if (item is null)
                {
                    continue;
                }

                item.Normalize();
                _history.Add(item);
            }

            TrimAndSortHistory();
        }
        catch (JsonException)
        {
            LastError = "history.json 内容不是合法的 JSON，已忽略并重置历史记录（原文件已备份为 history.bad.json）。";
            BackupBrokenHistory();
            _history.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"无法读取历史记录文件：{ex.Message}";
            _history.Clear();
        }
    }

    private bool SaveHistory()
    {
        LastError = null;
        var tempPath = HistoryPath + ".tmp";

        try
        {
            var directory = Path.GetDirectoryName(HistoryPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(_history, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, HistoryPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"无法保存历史记录（请检查程序目录是否可写）：{ex.Message}";
            TryDelete(tempPath);
            return false;
        }
        catch (Exception ex)
        {
            LastError = $"保存历史记录失败：{ex.Message}";
            TryDelete(tempPath);
            return false;
        }
    }

    private void TrimAndSortHistory()
    {
        _history.Sort((left, right) => right.EndedAt.CompareTo(left.EndedAt));
        if (_history.Count > MaxHistoryCount)
        {
            _history.RemoveRange(MaxHistoryCount, _history.Count - MaxHistoryCount);
        }
    }

    private void BackupBrokenHistory()
    {
        try
        {
            if (!File.Exists(HistoryPath))
            {
                return;
            }

            var backupPath = Path.Combine(Path.GetDirectoryName(HistoryPath) ?? string.Empty, "history.bad.json");
            File.Copy(HistoryPath, backupPath, overwrite: true);
        }
        catch
        {
            // 备份只是尽力而为，失败不影响主流程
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
