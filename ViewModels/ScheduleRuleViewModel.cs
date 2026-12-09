using System.Globalization;
using Sonora.Models;

namespace Sonora.ViewModels;

/// <summary>
/// 单条早读日程规则的可绑定包装，面向大屏触控（独立开关、时分下拉选择、周一至周日切换）。
/// </summary>
public sealed class ScheduleRuleViewModel : ObservableObject
{
    public static IReadOnlyList<string> HourOptions { get; } =
        Enumerable.Range(0, 24).Select(h => h.ToString("00", CultureInfo.InvariantCulture)).ToArray();

    public static IReadOnlyList<string> MinuteOptions { get; } =
        Enumerable.Range(0, 60).Select(m => m.ToString("00", CultureInfo.InvariantCulture)).ToArray();

    private static readonly DayOfWeek[] OrderedDays =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    private readonly ScheduleRule _rule;
    private readonly Action<string> _onChanged;

    public ScheduleRuleViewModel(ScheduleRule rule, Action<string> onChanged)
    {
        _rule = rule ?? throw new ArgumentNullException(nameof(rule));
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
    }

    public string Id => _rule.Id;

    public string Name => _rule.Name;

    public bool Enabled
    {
        get => _rule.Enabled;
        set
        {
            if (_rule.Enabled == value)
            {
                return;
            }

            _rule.Enabled = value;
            OnPropertyChanged();
            _onChanged(_rule.Id);
        }
    }

    public string StartHour
    {
        get => GetTimeComponent(_rule.StartTime, isHour: true);
        set => UpdateStartTime(value, StartMinute);
    }

    public string StartMinute
    {
        get => GetTimeComponent(_rule.StartTime, isHour: false);
        set => UpdateStartTime(StartHour, value);
    }

    public string EndHour
    {
        get => GetTimeComponent(_rule.EndTime, isHour: true);
        set => UpdateEndTime(value, EndMinute);
    }

    public string EndMinute
    {
        get => GetTimeComponent(_rule.EndTime, isHour: false);
        set => UpdateEndTime(EndHour, value);
    }

    public string TimeRangeText => $"{_rule.StartTime} – {_rule.EndTime}";

    public string DaysSummaryText
    {
        get
        {
            if (_rule.Days.Count == 0)
            {
                return "未选择任何星期（不会自动触发）";
            }

            if (_rule.Days.Count == 7)
            {
                return "每天";
            }

            if (_rule.Days.Count == 5
                && IsMonday && IsTuesday && IsWednesday && IsThursday && IsFriday)
            {
                return "周一至周五";
            }

            if (_rule.Days.Count == 2 && IsSaturday && IsSunday)
            {
                return "周六、周日";
            }

            return string.Join("、", OrderedDays.Where(d => _rule.Days.Contains(d)).Select(FormatShortDay));
        }
    }

    public bool IsMonday
    {
        get => _rule.Days.Contains(DayOfWeek.Monday);
        set => SetDay(DayOfWeek.Monday, value, nameof(IsMonday));
    }

    public bool IsTuesday
    {
        get => _rule.Days.Contains(DayOfWeek.Tuesday);
        set => SetDay(DayOfWeek.Tuesday, value, nameof(IsTuesday));
    }

    public bool IsWednesday
    {
        get => _rule.Days.Contains(DayOfWeek.Wednesday);
        set => SetDay(DayOfWeek.Wednesday, value, nameof(IsWednesday));
    }

    public bool IsThursday
    {
        get => _rule.Days.Contains(DayOfWeek.Thursday);
        set => SetDay(DayOfWeek.Thursday, value, nameof(IsThursday));
    }

    public bool IsFriday
    {
        get => _rule.Days.Contains(DayOfWeek.Friday);
        set => SetDay(DayOfWeek.Friday, value, nameof(IsFriday));
    }

    public bool IsSaturday
    {
        get => _rule.Days.Contains(DayOfWeek.Saturday);
        set => SetDay(DayOfWeek.Saturday, value, nameof(IsSaturday));
    }

    public bool IsSunday
    {
        get => _rule.Days.Contains(DayOfWeek.Sunday);
        set => SetDay(DayOfWeek.Sunday, value, nameof(IsSunday));
    }

    private void SetDay(DayOfWeek day, bool selected, string propertyName)
    {
        var currentlySelected = _rule.Days.Contains(day);
        if (currentlySelected == selected)
        {
            return;
        }

        if (selected)
        {
            _rule.Days.Add(day);
        }
        else
        {
            _rule.Days.RemoveAll(d => d == day);
        }

        _rule.Days = _rule.Days
            .Distinct()
            .OrderBy(d => Array.IndexOf(OrderedDays, d))
            .ToList();

        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(DaysSummaryText));
        _onChanged(_rule.Id);
    }

    private void UpdateStartTime(string? hourText, string? minuteText)
    {
        if (!TryBuildTime(hourText, minuteText, out var newStart))
        {
            return;
        }

        var oldStart = ParseOrFallback(_rule.StartTime, new TimeOnly(6, 30));
        var end = ParseOrFallback(_rule.EndTime, new TimeOnly(7, 25));

        if (newStart == oldStart)
        {
            return;
        }

        if (newStart >= end)
        {
            if (newStart >= new TimeOnly(23, 59))
            {
                newStart = new TimeOnly(23, 58);
                end = new TimeOnly(23, 59);
            }
            else
            {
                var total = Math.Min(23 * 60 + 59, newStart.Hour * 60 + newStart.Minute + 5);
                end = new TimeOnly(total / 60, total % 60);
            }
        }

        ApplyTimePair(newStart, end);
    }

    private void UpdateEndTime(string? hourText, string? minuteText)
    {
        if (!TryBuildTime(hourText, minuteText, out var newEnd))
        {
            return;
        }

        var start = ParseOrFallback(_rule.StartTime, new TimeOnly(6, 30));
        var oldEnd = ParseOrFallback(_rule.EndTime, new TimeOnly(7, 25));

        if (newEnd == oldEnd)
        {
            return;
        }

        if (newEnd <= start)
        {
            if (newEnd <= new TimeOnly(0, 0))
            {
                start = new TimeOnly(0, 0);
                newEnd = new TimeOnly(0, 1);
            }
            else
            {
                var total = Math.Max(0, newEnd.Hour * 60 + newEnd.Minute - 5);
                start = new TimeOnly(total / 60, total % 60);
            }
        }

        ApplyTimePair(start, newEnd);
    }

    private void ApplyTimePair(TimeOnly start, TimeOnly end)
    {
        var startStr = ScheduleRule.FormatTime(start);
        var endStr = ScheduleRule.FormatTime(end);
        if (string.Equals(_rule.StartTime, startStr, StringComparison.Ordinal)
            && string.Equals(_rule.EndTime, endStr, StringComparison.Ordinal))
        {
            return;
        }

        _rule.StartTime = startStr;
        _rule.EndTime = endStr;

        OnPropertyChanged(nameof(StartHour));
        OnPropertyChanged(nameof(StartMinute));
        OnPropertyChanged(nameof(EndHour));
        OnPropertyChanged(nameof(EndMinute));
        OnPropertyChanged(nameof(TimeRangeText));
        _onChanged(_rule.Id);
    }

    private static string GetTimeComponent(string timeText, bool isHour)
    {
        var time = ParseOrFallback(timeText, new TimeOnly(6, 30));
        return (isHour ? time.Hour : time.Minute).ToString("00", CultureInfo.InvariantCulture);
    }

    private static TimeOnly ParseOrFallback(string? text, TimeOnly fallback)
        => ScheduleRule.TryParseTime(text, out var parsed) ? parsed : fallback;

    private static bool TryBuildTime(string? hourText, string? minuteText, out TimeOnly time)
    {
        time = default;
        if (!int.TryParse(hourText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(minuteText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute))
        {
            return false;
        }

        if (hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return false;
        }

        time = new TimeOnly(hour, minute);
        return true;
    }

    private static string FormatShortDay(DayOfWeek day) => day switch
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
}
