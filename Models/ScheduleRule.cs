using System.Globalization;

namespace Sonora.Models;

/// <summary>
/// 早读自动启停规则：包含唯一标识、名称、启用开关、适用星期与起止时间（HH:mm）。
/// </summary>
public sealed class ScheduleRule
{
    public const string WeekdayDefaultId = "weekday-morning";
    public const string WeekendDefaultId = "weekend-morning";

    private static readonly string[] TimeFormats = ["HH:mm", "H:mm"];

    private static readonly DayOfWeek[] OrderedDaysOfWeek =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public List<DayOfWeek> Days { get; set; } = new();

    public string StartTime { get; set; } = "06:30";

    public string EndTime { get; set; } = "07:25";

    /// <summary>生成预置的默认早读日程规则（工作日 06:30-07:25 与周末 07:00-07:40）。</summary>
    public static List<ScheduleRule> CreateDefaultRules() =>
    [
        new ScheduleRule
        {
            Id = WeekdayDefaultId,
            Name = "工作日早读",
            Enabled = true,
            Days =
            [
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday,
                DayOfWeek.Friday,
            ],
            StartTime = "06:30",
            EndTime = "07:25",
        },
        new ScheduleRule
        {
            Id = WeekendDefaultId,
            Name = "周末早读",
            Enabled = true,
            Days =
            [
                DayOfWeek.Saturday,
                DayOfWeek.Sunday,
            ],
            StartTime = "07:00",
            EndTime = "07:40",
        },
    ];

    /// <summary>解析起止时间并校验 <c>start &lt; end</c>。</summary>
    public bool TryGetTimeRange(out TimeOnly start, out TimeOnly end)
    {
        end = default;
        if (!TryParseTime(StartTime, out start) || !TryParseTime(EndTime, out end))
        {
            return false;
        }

        return start < end;
    }

    /// <summary>判断给定本地时间是否命中当前规则（半开区间 <c>[StartTime, EndTime)</c>）。</summary>
    public bool IsActiveAt(DateTime localNow)
    {
        if (!Enabled || Days is null || !Days.Contains(localNow.DayOfWeek))
        {
            return false;
        }

        if (!TryGetTimeRange(out var start, out var end))
        {
            return false;
        }

        var current = TimeOnly.FromDateTime(localNow);
        return current >= start && current < end;
    }

    /// <summary>规范化规则字段，防止手工编辑导致的空值、重复星期或倒挂时间。</summary>
    public void Normalize(int fallbackIndex)
    {
        Id = string.IsNullOrWhiteSpace(Id)
            ? $"rule-{fallbackIndex + 1}"
            : Id.Trim();

        Name = string.IsNullOrWhiteSpace(Name)
            ? $"早读规则 {fallbackIndex + 1}"
            : Name.Trim();

        Days = (Days ?? new List<DayOfWeek>())
            .Where(d => Enum.IsDefined(typeof(DayOfWeek), d))
            .Distinct()
            .OrderBy(d => Array.IndexOf(OrderedDaysOfWeek, d))
            .ToList();

        var hasStart = TryParseTime(StartTime, out var start);
        var hasEnd = TryParseTime(EndTime, out var end);

        if (!hasStart)
        {
            start = new TimeOnly(6, 30);
        }

        if (!hasEnd)
        {
            end = start < new TimeOnly(7, 25)
                ? new TimeOnly(7, 25)
                : ClampEndAfterStart(start);
        }

        if (end <= start)
        {
            if (start >= new TimeOnly(23, 59))
            {
                start = new TimeOnly(23, 50);
                end = new TimeOnly(23, 59);
            }
            else
            {
                end = ClampEndAfterStart(start);
            }
        }

        StartTime = FormatTime(start);
        EndTime = FormatTime(end);
    }

    public ScheduleRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        Days = Days is null ? new List<DayOfWeek>() : new List<DayOfWeek>(Days),
        StartTime = StartTime,
        EndTime = EndTime,
    };

    public static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return TimeOnly.TryParseExact(
            text.Trim(),
            TimeFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out time);
    }

    public static string FormatTime(TimeOnly time)
        => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static TimeOnly ClampEndAfterStart(TimeOnly start)
    {
        var totalMinutes = start.Hour * 60 + start.Minute + 30;
        if (totalMinutes > 23 * 60 + 59)
        {
            totalMinutes = 23 * 60 + 59;
        }

        return new TimeOnly(totalMinutes / 60, totalMinutes % 60);
    }
}
