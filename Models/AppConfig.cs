namespace Sonora.Models;

/// <summary>
/// 所有需要持久化的用户设置。序列化为程序目录下的 config.json。
/// 所有取值范围都集中在这里，避免 UI 与算法各写一套常量。
/// </summary>
public sealed class AppConfig
{
    // ---- 音量与阈值范围 ----
    public const double MinLevelDb = 20;
    public const double MaxLevelDb = 120;

    public const double MinThresholdDb = 30;
    public const double MaxThresholdDb = 90;
    public const double DefaultThresholdDb = 55;

    public const double MinSustainSeconds = 1;
    public const double MaxSustainSeconds = 10;
    public const double DefaultSustainSeconds = 3;

    public const double MinCalibrationOffsetDb = 60;
    public const double MaxCalibrationOffsetDb = 120;
    public const double DefaultCalibrationOffsetDb = 95;

    /// <summary>恢复迟滞：触发提醒后，音量需高于「阈值 + HysteresisDb」才可能解除。</summary>
    public const double HysteresisDb = 3;

    /// <summary>恢复持续时间：音量需持续高于迟滞线该时长后才解除提醒。</summary>
    public const double RecoverySeconds = 0.5;

    /// <summary>
    /// 配置结构版本。新增 / 调整配置字段时把 <see cref="CurrentConfigVersion"/> +1，
    /// 并在 ConfigService.Migrate 中补上对应迁移，保证老用户升级后配置平滑兼容。
    /// </summary>
    public const int CurrentConfigVersion = 3;

    /// <summary>当前配置文件实际版本，写入 config.json 的 <c>configVersion</c> 字段。</summary>
    public int ConfigVersion { get; set; } = CurrentConfigVersion;

    /// <summary>选中的麦克风设备 Id；空字符串表示系统默认麦克风。</summary>
    public string SelectedDeviceId { get; set; } = string.Empty;

    /// <summary>低音量阈值（dB）。</summary>
    public double LowVolumeThresholdDb { get; set; } = DefaultThresholdDb;

    /// <summary>连续低于阈值多久后触发提醒（秒）。</summary>
    public double SustainSeconds { get; set; } = DefaultSustainSeconds;

    /// <summary>校准偏移量（dB），把 dBFS 映射为近似环境分贝。</summary>
    public double CalibrationOffsetDb { get; set; } = DefaultCalibrationOffsetDb;

    /// <summary>主窗口是否置顶。</summary>
    public bool IsTopmost { get; set; }

    /// <summary>低音量提醒时是否播放轻量提示音（默认关闭，仅视觉提醒）。</summary>
    public bool EnableBeep { get; set; }

    /// <summary>设置区是否展开。</summary>
    public bool IsSettingsExpanded { get; set; }

    /// <summary>迷你条上次停靠位置（屏幕 DIP 坐标），null 表示从未拖动过。</summary>
    public double? MiniWindowLeft { get; set; }

    public double? MiniWindowTop { get; set; }

    /// <summary>是否启用早读定时自动启停计划。</summary>
    public bool ScheduleEnabled { get; set; } = true;

    /// <summary>早读日程自动触发开始时是否直接进入置顶迷你条。</summary>
    public bool AutoEnterMiniMode { get; set; } = true;

    /// <summary>到达早读结束时间后是否停止采集并隐藏回系统托盘。</summary>
    public bool AutoHideToTrayOnEnd { get; set; } = true;

    /// <summary>监测结束且有效时长满 60 秒时是否自动弹出早读统计简报。</summary>
    public bool ShowSessionSummary { get; set; } = true;

    /// <summary>早读定时规则列表。</summary>
    public List<ScheduleRule> ScheduleRules { get; set; } = ScheduleRule.CreateDefaultRules();

    /// <summary>把手工编辑或旧版本留下的越界值夹紧到合法区间，避免 UI/算法异常。</summary>
    public void Normalize()
    {
        if (ConfigVersion < 1)
        {
            ConfigVersion = CurrentConfigVersion;
        }

        SelectedDeviceId ??= string.Empty;
        LowVolumeThresholdDb = Clamp(LowVolumeThresholdDb, MinThresholdDb, MaxThresholdDb, DefaultThresholdDb);
        SustainSeconds = Clamp(SustainSeconds, MinSustainSeconds, MaxSustainSeconds, DefaultSustainSeconds);
        CalibrationOffsetDb = Clamp(CalibrationOffsetDb, MinCalibrationOffsetDb, MaxCalibrationOffsetDb, DefaultCalibrationOffsetDb);

        if (MiniWindowLeft is { } left && !double.IsFinite(left))
        {
            MiniWindowLeft = null;
        }

        if (MiniWindowTop is { } top && !double.IsFinite(top))
        {
            MiniWindowTop = null;
        }

        NormalizeScheduleRules();
    }

    private void NormalizeScheduleRules()
    {
        if (ScheduleRules is null)
        {
            ScheduleRules = ScheduleRule.CreateDefaultRules();
        }
        else
        {
            ScheduleRules.RemoveAll(rule => rule is null);
            if (ScheduleRules.Count == 0)
            {
                ScheduleRules = ScheduleRule.CreateDefaultRules();
            }
        }

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ScheduleRules.Count; i++)
        {
            var rule = ScheduleRules[i];
            rule.Normalize(i);

            var baseId = rule.Id;
            var candidate = baseId;
            var suffix = 2;
            while (!usedIds.Add(candidate))
            {
                candidate = $"{baseId}-{suffix++}";
            }

            rule.Id = candidate;
        }
    }

    private static double Clamp(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
