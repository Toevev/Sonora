using System.Globalization;
using System.Windows.Threading;
using Microsoft.Win32;
using Sonora.Models;

namespace Sonora.Services;

public sealed class ScheduleStartEventArgs : EventArgs
{
    public ScheduleStartEventArgs(ScheduleRule rule, bool autoEnterMiniMode)
    {
        Rule = rule;
        AutoEnterMiniMode = autoEnterMiniMode;
    }

    public ScheduleRule Rule { get; }

    public bool AutoEnterMiniMode { get; }

    /// <summary>由订阅方回填是否成功启动音频采集，失败时避免 5 秒轮询连续报错。</summary>
    public bool Succeeded { get; set; }
}

public sealed class ScheduleStopEventArgs : EventArgs
{
    public ScheduleStopEventArgs(string ruleId, string ruleName, bool autoHideToTray)
    {
        RuleId = ruleId;
        RuleName = ruleName;
        AutoHideToTray = autoHideToTray;
    }

    public string RuleId { get; }

    public string RuleName { get; }

    public bool AutoHideToTray { get; }
}

/// <summary>
/// 早读日程自动启停引擎：
/// 按 5 秒间隔轮询早读规则，并监听系统休眠唤醒（PowerModeChanged）与系统时间变更（TimeChanged）；
/// 内置「手动覆盖防冲突状态机」，避免时段内手动暂停被强制重启，也不误停非早读时段的手动监测。
/// </summary>
public sealed class ScheduleService : IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly AppConfig _config;
    private readonly Func<bool> _isMonitoringProvider;
    private readonly Dispatcher? _dispatcher;
    private readonly Func<DateTime> _nowProvider;
    private readonly bool _subscribeSystemEvents;
    private readonly DispatcherTimer? _timer;

    private readonly HashSet<SessionKey> _manualOverrides = new();
    private readonly HashSet<SessionKey> _failedAttempts = new();
    private ActiveAutoSession? _activeAutoSession;
    private DateOnly _lastEvaluatedDate;
    private string _statusSummary = string.Empty;
    private bool _systemEventsSubscribed;
    private bool _disposed;

    public ScheduleService(
        AppConfig config,
        Func<bool> isMonitoringProvider,
        Dispatcher? dispatcher = null,
        Func<DateTime>? nowProvider = null,
        bool subscribeSystemEvents = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(isMonitoringProvider);

        _config = config;
        _isMonitoringProvider = isMonitoringProvider;
        _dispatcher = dispatcher;
        _nowProvider = nowProvider ?? (() => DateTime.Now);
        _subscribeSystemEvents = subscribeSystemEvents;

        _lastEvaluatedDate = DateOnly.FromDateTime(_nowProvider());
        _statusSummary = ComputeStatusSummary(_nowProvider());

        if (_dispatcher is not null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = PollInterval,
            };
            _timer.Tick += OnTimerTick;
        }
    }

    public event EventHandler<ScheduleStartEventArgs>? ScheduleStartRequested;

    public event EventHandler<ScheduleStopEventArgs>? ScheduleStopRequested;

    public event EventHandler? StatusChanged;

    public string StatusSummary => _statusSummary;

    public bool HasActiveAutoSession => _activeAutoSession.HasValue;

    public bool IsInActiveScheduleWindow => FindActiveRule(_nowProvider()) is not null;

    public bool IsInScheduleWindowAt(DateTime now) => FindActiveRule(now) is not null;

    public bool IsRuleManuallyOverridden(DateOnly date, string ruleId)
        => _manualOverrides.Contains(new SessionKey(date, ruleId));

    /// <summary>启动定时轮询与系统电源/时间监听（首轮评估将在首个 Tick 执行，确保 --silent 启动瞬间不采集）。</summary>
    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        if (_subscribeSystemEvents && !_systemEventsSubscribed)
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.TimeChanged += OnTimeChanged;
            _systemEventsSubscribed = true;
        }

        RefreshStatusSummary();
        _timer?.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
    }

    /// <summary>用户手动点击「暂停/停止」时调用：若处于早读时段内，按「日期 + Rule.Id」标记为手动覆盖。</summary>
    public void NotifyManualStop()
    {
        if (_disposed)
        {
            return;
        }

        var now = _nowProvider();
        var today = DateOnly.FromDateTime(now);
        PruneExpiredEntries(today);

        _activeAutoSession = null;

        if (_config.ScheduleEnabled)
        {
            foreach (var rule in _config.ScheduleRules)
            {
                if (rule.IsActiveAt(now))
                {
                    _manualOverrides.Add(new SessionKey(today, rule.Id));
                }
            }
        }

        UpdateStatusSummary(now);
    }

    /// <summary>用户手动启动监测时调用：清除失败抑制记录，不建立自动托管会话（非早读时段绝不自动停止）。</summary>
    public void NotifyManualStart()
    {
        if (_disposed)
        {
            return;
        }

        _failedAttempts.Clear();
        UpdateStatusSummary(_nowProvider());
    }

    /// <summary>规则或总开关被修改时调用：刷新状态提示并清理对应覆盖记录。</summary>
    public void NotifyRulesChanged(string? changedRuleId = null)
    {
        if (_disposed)
        {
            return;
        }

        _failedAttempts.Clear();

        if (string.IsNullOrWhiteSpace(changedRuleId))
        {
            _manualOverrides.Clear();
        }
        else
        {
            _manualOverrides.RemoveWhere(key =>
                string.Equals(key.RuleId, changedRuleId, StringComparison.OrdinalIgnoreCase));
        }

        UpdateStatusSummary(_nowProvider());
    }

    /// <summary>执行一次日程状态评估（由 5 秒定时器、休眠恢复或自测驱动）。</summary>
    public void EvaluateNow()
    {
        if (_disposed)
        {
            return;
        }

        var now = _nowProvider();
        var today = DateOnly.FromDateTime(now);
        PruneExpiredEntries(today);

        var activeRule = FindActiveRule(now);

        // 1. 检查当前由调度器开启的自动早读会话是否需要结束或衔接
        if (_activeAutoSession is { } session)
        {
            if (!_config.ScheduleEnabled)
            {
                // 总开关被用户主动关闭：交还控制权，不再强行停止
                _activeAutoSession = null;
                UpdateStatusSummary(now);
                return;
            }

            if (activeRule is not null)
            {
                // 同规则延续，或衔接进入了下一条重叠/紧邻规则
                if (!string.Equals(session.RuleId, activeRule.Id, StringComparison.OrdinalIgnoreCase)
                    || session.Date != today)
                {
                    if (activeRule.TryGetTimeRange(out _, out var nextEndTime))
                    {
                        _activeAutoSession = new ActiveAutoSession(today, activeRule.Id, activeRule.Name, nextEndTime);
                    }
                }

                UpdateStatusSummary(now);
                return;
            }

            // 当前已不在任何启用规则的时段内（到达结束时间、跨天或休眠唤醒后已超时）
            _activeAutoSession = null;

            if (_isMonitoringProvider())
            {
                ScheduleStopRequested?.Invoke(
                    this,
                    new ScheduleStopEventArgs(session.RuleId, session.RuleName, _config.AutoHideToTrayOnEnd));
            }

            UpdateStatusSummary(now);
            return;
        }

        // 2. 当前未由调度器托管：若处于某条规则时段内，按防冲突状态机决定是否自动启动
        if (_config.ScheduleEnabled && activeRule is not null)
        {
            var key = new SessionKey(today, activeRule.Id);

            if (!_manualOverrides.Contains(key)
                && !_failedAttempts.Contains(key)
                && !_isMonitoringProvider())
            {
                var startArgs = new ScheduleStartEventArgs(activeRule, _config.AutoEnterMiniMode);
                ScheduleStartRequested?.Invoke(this, startArgs);

                if (startArgs.Succeeded)
                {
                    if (activeRule.TryGetTimeRange(out _, out var endTime))
                    {
                        _activeAutoSession = new ActiveAutoSession(today, activeRule.Id, activeRule.Name, endTime);
                    }
                }
                else
                {
                    _failedAttempts.Add(key);
                }
            }
        }

        // 3. 若当前无命中规则且无自动会话（如非早读时段手动启动），绝不干预正在运行的监测
        UpdateStatusSummary(now);
    }

    public void RefreshStatusSummary()
    {
        if (_disposed)
        {
            return;
        }

        UpdateStatusSummary(_nowProvider());
    }

    public string ComputeStatusSummary(DateTime now)
    {
        if (!_config.ScheduleEnabled)
        {
            return "早读定时计划已关闭";
        }

        var enabledRules = _config.ScheduleRules
            .Where(r => r.Enabled && r.Days is { Count: > 0 } && r.TryGetTimeRange(out _, out _))
            .ToList();

        if (enabledRules.Count == 0)
        {
            return "未启用任何早读规则";
        }

        var activeRule = enabledRules.FirstOrDefault(r => r.IsActiveAt(now));
        if (activeRule is not null)
        {
            var key = new SessionKey(DateOnly.FromDateTime(now), activeRule.Id);
            if (_manualOverrides.Contains(key))
            {
                var nextAfterOverride = FindNextStart(now, enabledRules, skipRuleIdToday: activeRule.Id);
                return nextAfterOverride is { } nextItem
                    ? $"当前处于「{activeRule.Name}」时段内（本次已手动暂停）· 下次：{FormatOccurrence(now, nextItem.Start, nextItem.RuleName)}"
                    : $"当前处于「{activeRule.Name}」时段内（本次已手动暂停）";
            }

            return $"当前处于「{activeRule.Name}」时段内（{activeRule.StartTime} – {activeRule.EndTime}）";
        }

        var nextOccurrence = FindNextStart(now, enabledRules, skipRuleIdToday: null);
        return nextOccurrence is { } upcoming
            ? $"下次自动监测：{FormatOccurrence(now, upcoming.Start, upcoming.RuleName)}"
            : "暂无即将触发的早读日程";
    }

    private ScheduleRule? FindActiveRule(DateTime now)
    {
        if (!_config.ScheduleEnabled)
        {
            return null;
        }

        foreach (var rule in _config.ScheduleRules)
        {
            if (rule.IsActiveAt(now))
            {
                return rule;
            }
        }

        return null;
    }

    private void PruneExpiredEntries(DateOnly today)
    {
        if (today == _lastEvaluatedDate)
        {
            return;
        }

        _manualOverrides.RemoveWhere(key => key.Date < today);
        _failedAttempts.RemoveWhere(key => key.Date < today);
        _lastEvaluatedDate = today;
    }

    private void UpdateStatusSummary(DateTime now)
    {
        var nextSummary = ComputeStatusSummary(now);
        if (string.Equals(_statusSummary, nextSummary, StringComparison.Ordinal))
        {
            return;
        }

        _statusSummary = nextSummary;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private static (DateTime Start, string RuleName)? FindNextStart(
        DateTime now,
        IReadOnlyList<ScheduleRule> enabledRules,
        string? skipRuleIdToday)
    {
        (DateTime Start, string RuleName)? best = null;
        var baseDate = DateOnly.FromDateTime(now);

        for (var offset = 0; offset <= 7; offset++)
        {
            var date = baseDate.AddDays(offset);
            foreach (var rule in enabledRules)
            {
                if (offset == 0
                    && skipRuleIdToday is not null
                    && string.Equals(rule.Id, skipRuleIdToday, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!rule.Days.Contains(date.DayOfWeek) || !rule.TryGetTimeRange(out var start, out _))
                {
                    continue;
                }

                var candidate = date.ToDateTime(start);
                if (candidate <= now)
                {
                    continue;
                }

                if (best is null || candidate < best.Value.Start)
                {
                    best = (candidate, rule.Name);
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return best;
    }

    private static string FormatOccurrence(DateTime now, DateTime targetStart, string ruleName)
    {
        var today = DateOnly.FromDateTime(now);
        var targetDate = DateOnly.FromDateTime(targetStart);
        var timeText = targetStart.ToString("HH:mm", CultureInfo.InvariantCulture);
        var dayDiff = targetDate.DayNumber - today.DayNumber;

        var dayPrefix = dayDiff switch
        {
            0 => "今日",
            1 => "明日",
            _ => FormatChineseDayOfWeek(targetStart.DayOfWeek),
        };

        return $"{dayPrefix} {timeText}（{ruleName}）";
    }

    private static string FormatChineseDayOfWeek(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        DayOfWeek.Sunday => "周日",
        _ => string.Empty,
    };

    private void OnTimerTick(object? sender, EventArgs e) => EvaluateNow();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
        {
            return;
        }

        DispatchEvaluate();
    }

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        DispatchEvaluate();
    }

    /// <summary>SystemEvents 回调运行在系统辅助线程，必须通过 Dispatcher.BeginInvoke 切回 UI 线程执行状态评估。</summary>
    private void DispatchEvaluate()
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher is null)
        {
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, EvaluateNow);
        }
        catch (InvalidOperationException)
        {
            // 退出阶段 Dispatcher 已关闭
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _timer?.Stop();
        }
        catch (InvalidOperationException)
        {
            // ignore
        }

        if (_timer is not null)
        {
            _timer.Tick -= OnTimerTick;
        }

        if (_systemEventsSubscribed)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.TimeChanged -= OnTimeChanged;
            _systemEventsSubscribed = false;
        }
    }

    private readonly record struct SessionKey(DateOnly Date, string RuleId);

    private readonly record struct ActiveAutoSession(DateOnly Date, string RuleId, string RuleName, TimeOnly EndTime);
}
