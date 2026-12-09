using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Sonora.Models;
using Sonora.Services;

namespace Sonora.ViewModels;

/// <summary>
/// 主界面 ViewModel：把音频服务（后台线程 / 20 FPS）与检测状态机桥接到 UI，
/// 并负责设置持久化、电源状态与窗口模式切换。
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const string NoDevicesMessage = AudioMonitorService.NoDeviceMessage;
    private const int MaxDisplayHistoryCount = 10;

    private readonly AppConfig _config;
    private readonly ConfigService _configService;
    private readonly AudioMonitorService _audio;
    private readonly PowerService _power;
    private readonly ScheduleService _schedule;
    private readonly SessionStatsService _statsService;
    private readonly IWindowModeController _windowMode;
    private readonly IShellService _shellService;
    private readonly UpdateService _updateService;
    private readonly bool _ownsUpdateService;
    private readonly Dispatcher _dispatcher;
    private readonly LowVolumeDetector _detector = new();
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _copyFeedbackTimer;
    private readonly DispatcherTimer _versionCopyFeedbackTimer;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private int _levelUpdatePending;
    private bool _suppressDevicePersistence;
    private AppPage _currentPage = AppPage.Home;
    private bool _isMonitoring;
    private bool _isWarning;
    private double _levelValue = AppConfig.MinLevelDb;
    private double _sustainProgress;
    private double _belowSeconds;
    private AudioDeviceInfo? _selectedDevice;
    private string? _noticeMessage;
    private bool _noticeIsError;
    private bool _isHistoryExpanded;
    private bool _isClearHistoryConfirming;
    private bool _isReportsPathCopied;
    private bool _isVersionInfoCopied;
    private bool _isCheckingForUpdates;
    private bool _isDownloadingUpdate;
    private bool _isApplyingUpdate;
    private bool _hasUpdateError;
    private string _updateStatusText = "尚未检查更新";
    private UpdateManifest? _pendingUpdateManifest;
    private UpdateSourceEndpoint? _resolvedUpdateSource;
    private double _updateDownloadProgress;
    private string _updateProgressText = string.Empty;
    private bool _disposed;

    public MainViewModel(
        AppConfig config,
        ConfigService configService,
        AudioMonitorService audioService,
        PowerService powerService,
        ScheduleService scheduleService,
        SessionStatsService statsService,
        IWindowModeController windowMode,
        IShellService shellService,
        UpdateService? updateService = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(configService);
        ArgumentNullException.ThrowIfNull(audioService);
        ArgumentNullException.ThrowIfNull(powerService);
        ArgumentNullException.ThrowIfNull(scheduleService);
        ArgumentNullException.ThrowIfNull(statsService);
        ArgumentNullException.ThrowIfNull(windowMode);
        ArgumentNullException.ThrowIfNull(shellService);

        _config = config;
        _configService = configService;
        _audio = audioService;
        _power = powerService;
        _schedule = scheduleService;
        _statsService = statsService;
        _windowMode = windowMode;
        _shellService = shellService;
        _ownsUpdateService = updateService is null;
        _updateService = updateService ?? new UpdateService();
        _dispatcher = Dispatcher.CurrentDispatcher;

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(600),
        };
        _saveTimer.Tick += OnSaveTimerTick;

        _copyFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _copyFeedbackTimer.Tick += OnCopyFeedbackTimerTick;

        _versionCopyFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _versionCopyFeedbackTimer.Tick += OnVersionCopyFeedbackTimerTick;

        StartStopCommand = new RelayCommand(ToggleMonitoring);
        ToggleMiniModeCommand = new RelayCommand(ToggleMiniMode);
        ExitMiniModeCommand = new RelayCommand(() => _windowMode.ExitMiniMode());
        RefreshDevicesCommand = new RelayCommand(() => RefreshDevices());
        ResetSettingsCommand = new RelayCommand(ResetToDefaults);
        ClearNoticeCommand = new RelayCommand(() => SetNotice(null, false));
        OpenConfigFolderCommand = new RelayCommand(OpenConfigFolder);
        OpenReportsFolderCommand = new RelayCommand(OpenReportsFolder);
        CopyReportsPathCommand = new RelayCommand(CopyReportsPath);
        CopyVersionInfoCommand = new RelayCommand(CopyVersionInfo);
        CheckForUpdatesCommand = new RelayCommand(() => _ = CheckForUpdatesAsync(silent: false), () => !IsUpdateBusy);
        ApplyUpdateCommand = new RelayCommand(() => _ = ApplyUpdateAsync(), () => HasAvailableUpdate && !IsUpdateBusy);
        OpenManualDownloadCommand = new RelayCommand(OpenManualDownload);
        PreviewSessionSummaryCommand = new RelayCommand(PreviewSessionSummary);
        ShowHistoryReportCommand = new RelayCommand(ShowHistoryReport);
        ToggleHistoryExpandedCommand = new RelayCommand(ToggleHistoryExpanded);
        RequestClearHistoryCommand = new RelayCommand(RequestClearHistory, () => HasHistory);
        CancelClearHistoryCommand = new RelayCommand(() => IsClearHistoryConfirming = false);
        ConfirmClearHistoryCommand = new RelayCommand(ConfirmClearHistory);

        DecreaseThresholdCommand = new RelayCommand(
            () => LowVolumeThresholdDb -= 1,
            () => LowVolumeThresholdDb > AppConfig.MinThresholdDb + 0.001);
        IncreaseThresholdCommand = new RelayCommand(
            () => LowVolumeThresholdDb += 1,
            () => LowVolumeThresholdDb < AppConfig.MaxThresholdDb - 0.001);

        DecreaseSustainSecondsCommand = new RelayCommand(
            () => SustainSeconds -= 0.5,
            () => SustainSeconds > AppConfig.MinSustainSeconds + 0.001);
        IncreaseSustainSecondsCommand = new RelayCommand(
            () => SustainSeconds += 0.5,
            () => SustainSeconds < AppConfig.MaxSustainSeconds - 0.001);

        DecreaseCalibrationOffsetCommand = new RelayCommand(
            () => CalibrationOffsetDb -= 1,
            () => CalibrationOffsetDb > AppConfig.MinCalibrationOffsetDb + 0.001);
        IncreaseCalibrationOffsetCommand = new RelayCommand(
            () => CalibrationOffsetDb += 1,
            () => CalibrationOffsetDb < AppConfig.MaxCalibrationOffsetDb - 0.001);

        ApplySettingsToEngine();
        RebuildScheduleRules();
        RefreshHistoryCollections();

        _audio.LevelUpdated += OnAudioLevelUpdated;
        _audio.Faulted += OnAudioFaulted;
        _schedule.ScheduleStartRequested += OnScheduleStartRequested;
        _schedule.ScheduleStopRequested += OnScheduleStopRequested;
        _schedule.StatusChanged += OnScheduleStatusChanged;
        _statsService.HistoryChanged += OnHistoryChanged;

        RefreshDevices(initial: true);
    }

    // ------------------------------------------------------------------
    // 命令
    // ------------------------------------------------------------------

    public ICommand StartStopCommand { get; }

    public ICommand ToggleMiniModeCommand { get; }

    public ICommand ExitMiniModeCommand { get; }

    public ICommand RefreshDevicesCommand { get; }

    public ICommand ResetSettingsCommand { get; }

    public ICommand ClearNoticeCommand { get; }

    public ICommand OpenConfigFolderCommand { get; }

    public ICommand OpenReportsFolderCommand { get; }

    public ICommand CopyReportsPathCommand { get; }

    public ICommand CopyVersionInfoCommand { get; }

    public ICommand CheckForUpdatesCommand { get; }

    public ICommand ApplyUpdateCommand { get; }

    public ICommand OpenManualDownloadCommand { get; }

    public ICommand PreviewSessionSummaryCommand { get; }

    public ICommand ShowHistoryReportCommand { get; }

    public ICommand ToggleHistoryExpandedCommand { get; }

    public ICommand RequestClearHistoryCommand { get; }

    public ICommand CancelClearHistoryCommand { get; }

    public ICommand ConfirmClearHistoryCommand { get; }

    public ICommand DecreaseThresholdCommand { get; }

    public ICommand IncreaseThresholdCommand { get; }

    public ICommand DecreaseSustainSecondsCommand { get; }

    public ICommand IncreaseSustainSecondsCommand { get; }

    public ICommand DecreaseCalibrationOffsetCommand { get; }

    public ICommand IncreaseCalibrationOffsetCommand { get; }

    // ------------------------------------------------------------------
    // 只读展示
    // ------------------------------------------------------------------

    /// <summary>窗口标题 / 任务栏显示名。</summary>
    public string AppTitle => AppMetadata.ProductName;

    /// <summary>版本与开发者摘要（保留用于元信息展示与自检）。</summary>
    public string AuthorFooterText => AppMetadata.AuthorFooterText;

    /// <summary>关于页标题行。</summary>
    public string AboutTitle => AppMetadata.AboutTitle;

    /// <summary>配置文件完整路径。</summary>
    public string ConfigPath => _configService.ConfigPath;

    public string ConfigPathDisplay => $"配置文件：{_configService.ConfigPath}";

    /// <summary>应用数据根目录完整路径。</summary>
    public string DataDirectoryPath => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    /// <summary>每日早读简报归档目录完整路径。</summary>
    public string ReportsDirectoryPath => _statsService.ReportsDirectory;

    public bool IsReportsPathCopied
    {
        get => _isReportsPathCopied;
        private set
        {
            if (SetProperty(ref _isReportsPathCopied, value))
            {
                OnPropertyChanged(nameof(CopyReportsPathButtonText));
            }
        }
    }

    public string CopyReportsPathButtonText => IsReportsPathCopied ? "已复制" : "复制路径";

    public bool IsVersionInfoCopied
    {
        get => _isVersionInfoCopied;
        private set
        {
            if (SetProperty(ref _isVersionInfoCopied, value))
            {
                OnPropertyChanged(nameof(CopyVersionInfoBadgeText));
            }
        }
    }

    public string CopyVersionInfoBadgeText => IsVersionInfoCopied ? "已复制" : AppMetadata.FullVersion;

    // ------------------------------------------------------------------
    // 自更新状态展示
    // ------------------------------------------------------------------

    public ObservableCollection<string> UpdateNotes { get; } = new();

    public bool IsCheckingForUpdates
    {
        get => _isCheckingForUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingForUpdates, value))
            {
                NotifyUpdateStateChanged();
            }
        }
    }

    public bool IsDownloadingUpdate
    {
        get => _isDownloadingUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingUpdate, value))
            {
                NotifyUpdateStateChanged();
            }
        }
    }

    public bool IsApplyingUpdate
    {
        get => _isApplyingUpdate;
        private set
        {
            if (SetProperty(ref _isApplyingUpdate, value))
            {
                NotifyUpdateStateChanged();
            }
        }
    }

    public bool IsUpdateBusy => IsCheckingForUpdates || IsDownloadingUpdate || IsApplyingUpdate;

    public bool HasAvailableUpdate => _pendingUpdateManifest is not null;

    public bool HasUpdateError
    {
        get => _hasUpdateError;
        private set
        {
            if (SetProperty(ref _hasUpdateError, value))
            {
                OnPropertyChanged(nameof(ShowUpdateActionCard));
            }
        }
    }

    public bool ShowUpdateActionCard => HasAvailableUpdate || HasUpdateError || IsDownloadingUpdate || IsApplyingUpdate;

    public bool HasUpdateNotes => UpdateNotes.Count > 0;

    public string? AvailableUpdateVersion => _pendingUpdateManifest?.Version;

    public string AvailableUpdateHeaderText => _pendingUpdateManifest is { } m
        ? $"发现新版本 v{m.Version}"
        : string.Empty;

    public string AvailableUpdateMetaText => _pendingUpdateManifest is { } m
        ? $"安装包：{m.AssetName}{(_resolvedUpdateSource is not null ? $" · 来源：{_resolvedUpdateSource.Name}" : string.Empty)}"
        : string.Empty;

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public string CheckUpdateButtonText => IsCheckingForUpdates ? "正在检查..." : "检查更新";

    public string ApplyUpdateButtonText => IsApplyingUpdate
        ? "正在准备重启..."
        : IsDownloadingUpdate
            ? "正在下载..."
            : "立即更新";

    public double UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set => SetProperty(ref _updateDownloadProgress, value);
    }

    public string UpdateProgressText
    {
        get => _updateProgressText;
        private set => SetProperty(ref _updateProgressText, value);
    }

    public bool IsClassroomBusy => IsMonitoring || _schedule.IsInActiveScheduleWindow;

    public bool ShowBusyUpdateHint => HasAvailableUpdate && IsClassroomBusy;

    /// <summary>当前激活的底部导航页。</summary>
    public AppPage CurrentPage
    {
        get => _currentPage;
        set
        {
            if (!SetProperty(ref _currentPage, value))
            {
                return;
            }

            if (value == AppPage.Settings && !IsMonitoring)
            {
                RefreshDevices();
            }
        }
    }

    public ObservableCollection<AudioDeviceInfo> Devices { get; } = new();

    public ObservableCollection<ScheduleRuleViewModel> ScheduleRules { get; } = new();

    public ObservableCollection<SessionReport> RecentReports { get; } = new();

    public SessionReport? LatestReport => RecentReports.FirstOrDefault();

    public bool HasHistory => TotalHistoryCount > 0;

    public bool HasNoHistory => !HasHistory;

    public int TotalHistoryCount => _statsService.History.Count;

    public string HistoryCountSummaryText => TotalHistoryCount > RecentReports.Count
        ? $"展示最近 {RecentReports.Count} 条（共保存 {TotalHistoryCount} 条）"
        : $"共 {TotalHistoryCount} 条记录（最多保留 {SessionStatsService.MaxHistoryCount} 条）";

    public bool IsHistoryExpanded
    {
        get => _isHistoryExpanded;
        set
        {
            if (SetProperty(ref _isHistoryExpanded, value))
            {
                OnPropertyChanged(nameof(HistoryToggleButtonText));
            }
        }
    }

    public string HistoryToggleButtonText => IsHistoryExpanded ? "收起记录" : "查看最近记录";

    public bool IsClearHistoryConfirming
    {
        get => _isClearHistoryConfirming;
        private set
        {
            if (SetProperty(ref _isClearHistoryConfirming, value))
            {
                OnPropertyChanged(nameof(ShowClearHistoryButton));
            }
        }
    }

    public bool ShowClearHistoryButton => !IsClearHistoryConfirming;

    public string ScheduleStatusText => _schedule.StatusSummary;

    public double LevelValue
    {
        get => _levelValue;
        private set
        {
            if (Math.Abs(_levelValue - value) < 0.01)
            {
                return;
            }

            _levelValue = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentDbText));
        }
    }

    public string CurrentDbText => IsMonitoring
        ? _levelValue.ToString("0.0", CultureInfo.InvariantCulture)
        : "--";

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set
        {
            if (!SetProperty(ref _isMonitoring, value))
            {
                return;
            }

            OnPropertyChanged(nameof(StartButtonText));
            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusSubtitle));
            OnPropertyChanged(nameof(CurrentDbText));
            OnPropertyChanged(nameof(ShowSustainProgress));
            OnPropertyChanged(nameof(ShowIdleOrNormalSubtitle));
            OnPropertyChanged(nameof(IsPreWarning));
            OnPropertyChanged(nameof(IsNormal));
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(MiniStatusText));
            OnPropertyChanged(nameof(IsClassroomBusy));
            OnPropertyChanged(nameof(ShowBusyUpdateHint));
        }
    }

    public bool IsIdle => !IsMonitoring;

    public bool IsWarning
    {
        get => _isWarning;
        private set
        {
            if (!SetProperty(ref _isWarning, value))
            {
                return;
            }

            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusSubtitle));
            OnPropertyChanged(nameof(MiniStatusText));
            OnPropertyChanged(nameof(IsPreWarning));
            OnPropertyChanged(nameof(IsNormal));
            // 提醒期间隐藏「持续计时」进度条，让位给醒目警示条
            OnPropertyChanged(nameof(ShowSustainProgress));
            OnPropertyChanged(nameof(ShowIdleOrNormalSubtitle));
        }
    }

    public bool IsPreWarning => IsMonitoring && !IsWarning && _sustainProgress > 0.02;

    public bool IsNormal => IsMonitoring && !IsWarning && !IsPreWarning;

    public double SustainProgress
    {
        get => _sustainProgress;
        private set
        {
            if (Math.Abs(_sustainProgress - value) < 0.001)
            {
                return;
            }

            var wasPreWarning = IsPreWarning;
            _sustainProgress = value;
            OnPropertyChanged();

            if (wasPreWarning != IsPreWarning)
            {
                OnPropertyChanged(nameof(IsPreWarning));
                OnPropertyChanged(nameof(IsNormal));
                OnPropertyChanged(nameof(ShowSustainProgress));
                OnPropertyChanged(nameof(ShowIdleOrNormalSubtitle));
                OnPropertyChanged(nameof(StatusTitle));
                OnPropertyChanged(nameof(MiniStatusText));
            }
        }
    }

    public bool ShowSustainProgress => IsPreWarning;

    public bool ShowIdleOrNormalSubtitle => !IsPreWarning && !IsWarning;

    public double BelowSeconds
    {
        get => _belowSeconds;
        private set
        {
            if (Math.Abs(_belowSeconds - value) < 0.01)
            {
                return;
            }

            _belowSeconds = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusSubtitle));
            OnPropertyChanged(nameof(SustainHintText));
        }
    }

    public string SustainHintText =>
        $"持续低于阈值 {_belowSeconds:0.0} 秒 / 需连续 {SustainSeconds:0.0} 秒";

    public string StartButtonText => IsMonitoring ? "暂停监测" : "开始监测";

    public string StatusTitle => !IsMonitoring
        ? "未开始监测"
        : IsWarning
            ? "低音量持续过久"
            : IsPreWarning
                ? "音量偏低 · 请提高声音"
                : "音量达标 · 朗读良好";

    public string StatusSubtitle
    {
        get
        {
            if (!IsMonitoring)
            {
                return "点击「开始监测」进入早读模式；只有持续过小声才会提醒。";
            }

            if (IsWarning)
            {
                return "音量持续偏低 · 提高声音后自动解除";
            }

            if (_belowSeconds > 0.05)
            {
                return $"音量偏低 {_belowSeconds:0.0} 秒，尚未达到提醒时长";
            }

            return "正在监测 · 持续过小声才会提醒";
        }
    }

    public string MiniStatusText => !IsMonitoring
        ? "已暂停"
        : IsWarning
            ? "请大声朗读"
            : IsPreWarning
                ? "音量偏低"
                : "监测中";

    public string ThresholdBadgeText => $"阈值 {LowVolumeThresholdDb:0} dB";

    public string ThresholdText => $"{LowVolumeThresholdDb:0} dB";

    public string SustainSecondsText => $"{SustainSeconds:0.0} 秒";

    public string CalibrationOffsetText => $"{CalibrationOffsetDb:0} dB";

    public string DeviceHint => Devices.Count <= 1
        ? "未检测到麦克风，请检查设备连接与隐私权限。"
        : $"共 {Devices.Count - 1} 个可用麦克风";

    public bool HasNotice => !string.IsNullOrWhiteSpace(_noticeMessage);

    public string? NoticeMessage
    {
        get => _noticeMessage;
        private set
        {
            if (SetProperty(ref _noticeMessage, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool NoticeIsError
    {
        get => _noticeIsError;
        private set => SetProperty(ref _noticeIsError, value);
    }

    public bool IsMiniMode => _windowMode.IsMiniMode;

    public string MiniModeButtonText => IsMiniMode ? "返回主界面" : "迷你条模式";

    // ------------------------------------------------------------------
    // 可写设置（每个 setter 都会夹紧取值范围并延迟持久化）
    // ------------------------------------------------------------------

    public AudioDeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value))
            {
                return;
            }

            if (_suppressDevicePersistence)
            {
                return;
            }

            _config.SelectedDeviceId = value?.Id ?? string.Empty;
            ScheduleSave();

            if (IsMonitoring)
            {
                // 运行中切换麦克风：保持监测与本次会话统计不中断，用新设备重新开始采集
                StopMonitoringInternal(notice: null, releasePower: false, stopReason: SessionStopReason.DeviceSwitch);
                if (!StartMonitoring(silentRestart: true))
                {
                    FinalizeSession(SessionStopReason.Fault);
                }
            }
        }
    }

    public double LowVolumeThresholdDb
    {
        get => _config.LowVolumeThresholdDb;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), AppConfig.MinThresholdDb, AppConfig.MaxThresholdDb);
            if (Math.Abs(_config.LowVolumeThresholdDb - clamped) < 0.001)
            {
                return;
            }

            _config.LowVolumeThresholdDb = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThresholdText));
            OnPropertyChanged(nameof(ThresholdBadgeText));
            OnPropertyChanged(nameof(StatusSubtitle));
            _detector.ThresholdDb = clamped;
            CommandManager.InvalidateRequerySuggested();
            ScheduleSave();
        }
    }

    public double SustainSeconds
    {
        get => _config.SustainSeconds;
        set
        {
            var clamped = Math.Clamp(
                Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2,
                AppConfig.MinSustainSeconds,
                AppConfig.MaxSustainSeconds);

            if (Math.Abs(_config.SustainSeconds - clamped) < 0.001)
            {
                return;
            }

            _config.SustainSeconds = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SustainSecondsText));
            OnPropertyChanged(nameof(SustainHintText));
            _detector.SustainSeconds = clamped;
            CommandManager.InvalidateRequerySuggested();
            ScheduleSave();
        }
    }

    public double CalibrationOffsetDb
    {
        get => _config.CalibrationOffsetDb;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), AppConfig.MinCalibrationOffsetDb, AppConfig.MaxCalibrationOffsetDb);
            if (Math.Abs(_config.CalibrationOffsetDb - clamped) < 0.001)
            {
                return;
            }

            _config.CalibrationOffsetDb = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CalibrationOffsetText));
            _audio.CalibrationOffsetDb = clamped;
            CommandManager.InvalidateRequerySuggested();
            ScheduleSave();
        }
    }

    public bool IsTopmost
    {
        get => _config.IsTopmost;
        set
        {
            if (_config.IsTopmost == value)
            {
                return;
            }

            _config.IsTopmost = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool EnableBeep
    {
        get => _config.EnableBeep;
        set
        {
            if (_config.EnableBeep == value)
            {
                return;
            }

            _config.EnableBeep = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool ScheduleEnabled
    {
        get => _config.ScheduleEnabled;
        set
        {
            if (_config.ScheduleEnabled == value)
            {
                return;
            }

            _config.ScheduleEnabled = value;
            OnPropertyChanged();
            _schedule.NotifyRulesChanged(null);
            OnPropertyChanged(nameof(ScheduleStatusText));
            ScheduleSave();
        }
    }

    public bool AutoEnterMiniMode
    {
        get => _config.AutoEnterMiniMode;
        set
        {
            if (_config.AutoEnterMiniMode == value)
            {
                return;
            }

            _config.AutoEnterMiniMode = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool AutoHideToTrayOnEnd
    {
        get => _config.AutoHideToTrayOnEnd;
        set
        {
            if (_config.AutoHideToTrayOnEnd == value)
            {
                return;
            }

            _config.AutoHideToTrayOnEnd = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public bool ShowSessionSummary
    {
        get => _config.ShowSessionSummary;
        set
        {
            if (_config.ShowSessionSummary == value)
            {
                return;
            }

            _config.ShowSessionSummary = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    // ------------------------------------------------------------------
    // 对外操作
    // ------------------------------------------------------------------

    /// <summary>展示一条提示（是否为错误样式）。</summary>
    public void ShowNotice(string message, bool isError = false) => SetNotice(message, isError);

    /// <summary>隐藏当前界面至系统托盘（供迷你条关闭与调度器复用）。</summary>
    public void HideToTray() => _windowMode.HideToTray();

    /// <summary>请求彻底退出程序。</summary>
    public void RequestExit() => _windowMode.RequestExit();

    /// <summary>迷你模式切换后由 App 回调，用于刷新按钮文案。</summary>
    public void NotifyMiniModeChanged()
    {
        OnPropertyChanged(nameof(IsMiniMode));
        OnPropertyChanged(nameof(MiniModeButtonText));
    }

    public (double Left, double Top)? GetSavedMiniPosition()
        => _config.MiniWindowLeft is { } left && _config.MiniWindowTop is { } top
            ? (left, top)
            : null;

    public void SaveMiniPosition(double left, double top)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top))
        {
            return;
        }

        _config.MiniWindowLeft = left;
        _config.MiniWindowTop = top;
        ScheduleSave();
    }

    /// <summary>关闭窗口或退出程序时调用：停止采集、静默落盘统计、恢复电源策略、落盘配置。</summary>
    public void Shutdown()
    {
        _lifetimeCts.Cancel();
        _saveTimer.Stop();
        _copyFeedbackTimer.Stop();
        _versionCopyFeedbackTimer.Stop();
        StopMonitoringInternal(notice: null, releasePower: true, stopReason: SessionStopReason.Shutdown);
        SaveConfig();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCts.Cancel();

        try
        {
            _saveTimer.Stop();
            _copyFeedbackTimer.Stop();
            _versionCopyFeedbackTimer.Stop();
        }
        catch (InvalidOperationException)
        {
            // 退出阶段 Dispatcher 可能已关闭
        }

        _saveTimer.Tick -= OnSaveTimerTick;
        _copyFeedbackTimer.Tick -= OnCopyFeedbackTimerTick;
        _versionCopyFeedbackTimer.Tick -= OnVersionCopyFeedbackTimerTick;

        _audio.LevelUpdated -= OnAudioLevelUpdated;
        _audio.Faulted -= OnAudioFaulted;
        _schedule.ScheduleStartRequested -= OnScheduleStartRequested;
        _schedule.ScheduleStopRequested -= OnScheduleStopRequested;
        _schedule.StatusChanged -= OnScheduleStatusChanged;
        _statsService.HistoryChanged -= OnHistoryChanged;
        _audio.Dispose();
        _power.Release();
        SaveConfig();
        if (_ownsUpdateService)
        {
            _updateService.Dispose();
        }
        _lifetimeCts.Dispose();
    }

    // ------------------------------------------------------------------
    // 监测控制
    // ------------------------------------------------------------------

    private void ToggleMonitoring()
    {
        if (IsMonitoring)
        {
            StopMonitoringInternal(
                notice: "监测已暂停，麦克风已释放。",
                releasePower: true,
                stopReason: SessionStopReason.Manual);
            _schedule.NotifyManualStop();
            return;
        }

        if (StartMonitoring(silentRestart: false, sourceLabel: SessionReport.DefaultManualSourceLabel))
        {
            _schedule.NotifyManualStart();
        }
    }

    private bool StartMonitoring(bool silentRestart, string sourceLabel = SessionReport.DefaultManualSourceLabel)
    {
        if (_disposed)
        {
            return false;
        }

        if (Devices.Count <= 1)
        {
            RefreshDevices();
        }

        if (Devices.Count <= 1)
        {
            SetNotice(NoDevicesMessage, true);
            return false;
        }

        try
        {
            var result = _audio.Start(SelectedDevice?.Id);
            ApplySettingsToEngine();
            _detector.Reset();
            IsWarning = false;

            if (!silentRestart || !_statsService.HasActiveSession)
            {
                _statsService.BeginSession(sourceLabel);
            }

            if (_power.KeepAwake() is false)
            {
                SetNotice("提示：未能阻止系统息屏（不影响音量监测）。", false);
            }

            IsMonitoring = true;

            if (!string.IsNullOrWhiteSpace(result.NoticeMessage))
            {
                SetNotice(result.NoticeMessage, false);
            }
            else if (!silentRestart)
            {
                SetNotice(null, false);
            }

            return true;
        }
        catch (Exception ex)
        {
            IsMonitoring = false;
            _power.Release();
            SetNotice(ex.Message, true);
            RefreshDevices();
            return false;
        }
    }

    private void StopMonitoringInternal(string? notice, bool releasePower, SessionStopReason stopReason)
    {
        try
        {
            _audio.Stop();
        }
        catch
        {
            // 释放麦克风失败不应阻塞界面
        }

        IsMonitoring = false;
        IsWarning = false;
        _detector.Reset();
        SustainProgress = 0;
        BelowSeconds = 0;
        LevelValue = AppConfig.MinLevelDb;

        if (releasePower)
        {
            _power.Release();
        }

        if (stopReason == SessionStopReason.DeviceSwitch)
        {
            _statsService.PauseForDeviceSwitch();
        }
        else
        {
            FinalizeSession(stopReason);
        }

        if (notice is not null)
        {
            SetNotice(notice, false);
        }
    }

    private void FinalizeSession(SessionStopReason stopReason)
    {
        if (!_statsService.HasActiveSession)
        {
            return;
        }

        var report = _statsService.EndSession(persist: true);
        if (report is not null && stopReason != SessionStopReason.Shutdown && ShowSessionSummary)
        {
            _windowMode.ShowSessionSummary(report, isPreview: false);
        }
    }

    private void ToggleMiniMode()
    {
        if (_windowMode.IsMiniMode)
        {
            _windowMode.ExitMiniMode();
            return;
        }

        // 迷你条没有开始按钮：切过去时若还没监测，直接开始采集，避免进入后无法启动
        if (!IsMonitoring)
        {
            if (!StartMonitoring(silentRestart: false, sourceLabel: SessionReport.DefaultManualSourceLabel))
            {
                return;
            }

            _schedule.NotifyManualStart();
        }

        _windowMode.EnterMiniMode();
    }

    private void OpenConfigFolder()
    {
        if (!_shellService.RevealInExplorer(_configService.ConfigPath, out var error)
            && !string.IsNullOrWhiteSpace(error))
        {
            SetNotice(error, true);
        }
    }

    private void OpenReportsFolder()
    {
        if (!_shellService.OpenDirectory(ReportsDirectoryPath, out var error)
            && !string.IsNullOrWhiteSpace(error))
        {
            SetNotice(error, true);
        }
    }

    private void CopyReportsPath()
    {
        if (!_shellService.CopyTextToClipboard(ReportsDirectoryPath, out var error))
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                SetNotice(error, true);
            }

            return;
        }

        IsReportsPathCopied = true;
        try
        {
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
        }
        catch (InvalidOperationException)
        {
            // 退出阶段 Dispatcher 已关闭
        }
    }

    private void OnCopyFeedbackTimerTick(object? sender, EventArgs e)
    {
        _copyFeedbackTimer.Stop();
        IsReportsPathCopied = false;
    }

    private void CopyVersionInfo()
    {
        if (!_shellService.CopyTextToClipboard(AppMetadata.BuildEnvironmentInfo(), out var error))
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                SetNotice(error, true);
            }

            return;
        }

        IsVersionInfoCopied = true;
        RestartTimer(_versionCopyFeedbackTimer);
    }

    private void OnVersionCopyFeedbackTimerTick(object? sender, EventArgs e)
    {
        _versionCopyFeedbackTimer.Stop();
        IsVersionInfoCopied = false;
    }

    public async Task CheckForUpdatesAsync(bool silent = false)
    {
        if (_disposed || IsUpdateBusy)
        {
            return;
        }

        HasUpdateError = false;
        IsCheckingForUpdates = true;
        if (!silent)
        {
            UpdateStatusText = "正在检查更新...";
        }

        try
        {
            var result = await _updateService.CheckForUpdatesAsync(_lifetimeCts.Token);
            if (_disposed)
            {
                return;
            }

            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Manifest is not null)
            {
                ApplyPendingUpdateManifest(result.Manifest, result.ResolvedSource);
                HasUpdateError = false;
                UpdateStatusText = $"发现新版本 v{result.Manifest.Version}（当前 {AppMetadata.DisplayVersion}）";
            }
            else if (result.Status == UpdateCheckStatus.UpToDate)
            {
                ClearPendingUpdateManifest();
                HasUpdateError = false;
                if (!silent || _updateStatusText == "尚未检查更新")
                {
                    UpdateStatusText = $"当前已是最新版本（v{AppMetadata.DisplayVersion}）";
                }
            }
            else
            {
                if (!silent)
                {
                    HasUpdateError = true;
                    UpdateStatusText = result.ErrorMessage ?? "检查更新失败，请稍后重试或手动下载。";
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 程序退出取消，忽略
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                HasUpdateError = true;
                UpdateStatusText = $"检查更新失败：{ex.Message}";
            }
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    public async Task ApplyUpdateAsync()
    {
        if (_disposed || IsUpdateBusy || _pendingUpdateManifest is not { } manifest)
        {
            return;
        }

        HasUpdateError = false;
        UpdateDownloadProgress = 0;
        UpdateProgressText = "正在连接更新源...";
        UpdateStatusText = $"正在下载 v{manifest.Version}...";
        IsDownloadingUpdate = true;

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(report =>
            {
                if (_disposed)
                {
                    return;
                }

                var nodeSuffix = string.IsNullOrWhiteSpace(report.SourceName)
                    ? string.Empty
                    : $" · {report.SourceName}";

                if (!string.IsNullOrWhiteSpace(report.SourceName))
                {
                    UpdateStatusText = $"正在从 {report.SourceName} 下载 v{manifest.Version}...";
                }

                if (report.BytesReceived == 0 && report.TotalBytes is null)
                {
                    UpdateDownloadProgress = 0;
                    UpdateProgressText = string.IsNullOrWhiteSpace(report.SourceName)
                        ? "正在连接更新源..."
                        : $"正在连接 {report.SourceName}...";
                    return;
                }

                UpdateDownloadProgress = report.Percentage;
                var receivedMb = report.BytesReceived / (1024.0 * 1024.0);
                UpdateProgressText = report.TotalBytes is > 0
                    ? $"{receivedMb:0.0} MB / {report.TotalBytes.Value / (1024.0 * 1024.0):0.0} MB ({report.Percentage:0}%){nodeSuffix}"
                    : $"已下载 {receivedMb:0.0} MB{nodeSuffix}";
            });

            var downloadResult = await _updateService.DownloadAndVerifyAsync(
                manifest,
                _resolvedUpdateSource,
                progress,
                _lifetimeCts.Token);

            if (_disposed)
            {
                return;
            }

            if (!downloadResult.Succeeded || string.IsNullOrWhiteSpace(downloadResult.PackagePath))
            {
                IsDownloadingUpdate = false;
                HasUpdateError = true;
                UpdateProgressText = string.Empty;
                UpdateStatusText = downloadResult.ErrorMessage ?? "下载或校验失败，请重试或改用浏览器手动下载。";
                return;
            }

            IsDownloadingUpdate = false;
            IsApplyingUpdate = true;
            UpdateDownloadProgress = 100;
            UpdateProgressText = "SHA-256 校验通过，正在准备安装...";
            UpdateStatusText = "校验通过，即将重启并完成更新...";

            var stageResult = await Task.Run(
                () => _updateService.StageAndPrepareScript(downloadResult.PackagePath, Environment.ProcessId),
                _lifetimeCts.Token);

            if (_disposed)
            {
                return;
            }

            if (!stageResult.Succeeded || string.IsNullOrWhiteSpace(stageResult.ScriptPath))
            {
                IsApplyingUpdate = false;
                HasUpdateError = true;
                UpdateProgressText = string.Empty;
                UpdateStatusText = stageResult.ErrorMessage ?? "准备更新失败，请重试。";
                return;
            }

            if (!UpdateService.LaunchUpdateScript(stageResult.ScriptPath, out var launchError))
            {
                IsApplyingUpdate = false;
                HasUpdateError = true;
                UpdateProgressText = string.Empty;
                UpdateStatusText = launchError ?? "无法启动更新程序，请手动下载替换。";
                return;
            }

            _windowMode.RequestExit();
        }
        catch (OperationCanceledException)
        {
            IsDownloadingUpdate = false;
            IsApplyingUpdate = false;
        }
        catch (Exception ex)
        {
            IsDownloadingUpdate = false;
            IsApplyingUpdate = false;
            HasUpdateError = true;
            UpdateProgressText = string.Empty;
            UpdateStatusText = $"更新失败：{ex.Message}";
        }
    }

    private void OpenManualDownload()
    {
        var targetUrl = _pendingUpdateManifest is { } manifest
            ? (_resolvedUpdateSource ?? UpdateSources.DefaultSources[0]).BuildDownloadUrl(manifest.Version, manifest.AssetName)
            : AppMetadata.ReleasesUrl;

        if (!_shellService.OpenUrl(targetUrl, out var error) && !string.IsNullOrWhiteSpace(error))
        {
            SetNotice(error, true);
        }
    }

    private void ApplyPendingUpdateManifest(UpdateManifest manifest, UpdateSourceEndpoint? source)
    {
        _pendingUpdateManifest = manifest;
        _resolvedUpdateSource = source;

        UpdateNotes.Clear();
        foreach (var note in manifest.Notes)
        {
            if (!string.IsNullOrWhiteSpace(note))
            {
                UpdateNotes.Add(note.Trim());
            }
        }

        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(AvailableUpdateVersion));
        OnPropertyChanged(nameof(AvailableUpdateHeaderText));
        OnPropertyChanged(nameof(AvailableUpdateMetaText));
        OnPropertyChanged(nameof(ShowUpdateActionCard));
        OnPropertyChanged(nameof(HasUpdateNotes));
        OnPropertyChanged(nameof(ShowBusyUpdateHint));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ClearPendingUpdateManifest()
    {
        _pendingUpdateManifest = null;
        _resolvedUpdateSource = null;
        UpdateNotes.Clear();
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(AvailableUpdateVersion));
        OnPropertyChanged(nameof(AvailableUpdateHeaderText));
        OnPropertyChanged(nameof(AvailableUpdateMetaText));
        OnPropertyChanged(nameof(ShowUpdateActionCard));
        OnPropertyChanged(nameof(HasUpdateNotes));
        OnPropertyChanged(nameof(ShowBusyUpdateHint));
        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyUpdateStateChanged()
    {
        OnPropertyChanged(nameof(IsUpdateBusy));
        OnPropertyChanged(nameof(CheckUpdateButtonText));
        OnPropertyChanged(nameof(ApplyUpdateButtonText));
        OnPropertyChanged(nameof(ShowUpdateActionCard));
        CommandManager.InvalidateRequerySuggested();
    }

    private static void RestartTimer(DispatcherTimer timer)
    {
        try
        {
            timer.Stop();
            timer.Start();
        }
        catch (InvalidOperationException)
        {
            // 退出阶段 Dispatcher 已关闭
        }
    }

    private void ResetToDefaults()
    {
        LowVolumeThresholdDb = AppConfig.DefaultThresholdDb;
        SustainSeconds = AppConfig.DefaultSustainSeconds;
        CalibrationOffsetDb = AppConfig.DefaultCalibrationOffsetDb;
        IsTopmost = false;
        EnableBeep = false;
        _config.ScheduleEnabled = true;
        _config.AutoEnterMiniMode = true;
        _config.AutoHideToTrayOnEnd = true;
        _config.ShowSessionSummary = true;
        _config.ScheduleRules = ScheduleRule.CreateDefaultRules();
        OnPropertyChanged(nameof(ScheduleEnabled));
        OnPropertyChanged(nameof(AutoEnterMiniMode));
        OnPropertyChanged(nameof(AutoHideToTrayOnEnd));
        OnPropertyChanged(nameof(ShowSessionSummary));
        RebuildScheduleRules();
        _schedule.NotifyRulesChanged(null);
        OnPropertyChanged(nameof(ScheduleStatusText));
        ApplySettingsToEngine();
        RefreshDevices();
        ScheduleSave();
        SetNotice("已恢复默认设置。", false);
    }

    private void RebuildScheduleRules()
    {
        ScheduleRules.Clear();
        foreach (var rule in _config.ScheduleRules)
        {
            ScheduleRules.Add(new ScheduleRuleViewModel(rule, OnScheduleRuleChanged));
        }
    }

    private void OnScheduleRuleChanged(string ruleId)
    {
        _schedule.NotifyRulesChanged(ruleId);
        OnPropertyChanged(nameof(ScheduleStatusText));
        ScheduleSave();
    }

    private void OnScheduleStartRequested(object? sender, ScheduleStartEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var started = StartMonitoring(silentRestart: false, sourceLabel: e.Rule.Name);
        e.Succeeded = started;

        if (started)
        {
            SetNotice($"已按「{e.Rule.Name}」计划自动开始监测。", false);
            if (e.AutoEnterMiniMode)
            {
                _windowMode.EnterMiniMode();
            }
        }
    }

    private void OnScheduleStopRequested(object? sender, ScheduleStopEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        StopMonitoringInternal(
            notice: $"「{e.RuleName}」时段已结束，监测已自动停止。",
            releasePower: true,
            stopReason: SessionStopReason.Schedule);

        if (e.AutoHideToTray)
        {
            _windowMode.HideToTray();
        }
    }

    private void OnScheduleStatusChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ScheduleStatusText));
        OnPropertyChanged(nameof(IsClassroomBusy));
        OnPropertyChanged(nameof(ShowBusyUpdateHint));
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            RefreshHistoryCollections();
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, RefreshHistoryCollections);
        }
        catch (InvalidOperationException)
        {
            // 退出阶段忽略
        }
    }

    private void RefreshHistoryCollections()
    {
        RecentReports.Clear();
        foreach (var item in _statsService.History.Take(MaxDisplayHistoryCount))
        {
            RecentReports.Add(item);
        }

        if (!HasHistory)
        {
            IsHistoryExpanded = false;
            IsClearHistoryConfirming = false;
        }

        OnPropertyChanged(nameof(LatestReport));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HasNoHistory));
        OnPropertyChanged(nameof(TotalHistoryCount));
        OnPropertyChanged(nameof(HistoryCountSummaryText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void PreviewSessionSummary()
    {
        var sample = LatestReport ?? SessionReport.CreatePreviewSample();
        _windowMode.ShowSessionSummary(sample, isPreview: true);
    }

    private void ShowHistoryReport(object? parameter)
    {
        if (parameter is SessionReport report)
        {
            _windowMode.ShowSessionSummary(report, isPreview: false);
        }
    }

    private void ToggleHistoryExpanded()
    {
        IsHistoryExpanded = !IsHistoryExpanded;
        if (!IsHistoryExpanded)
        {
            IsClearHistoryConfirming = false;
        }
    }

    private void RequestClearHistory()
    {
        if (HasHistory)
        {
            IsClearHistoryConfirming = true;
        }
    }

    private void ConfirmClearHistory()
    {
        IsClearHistoryConfirming = false;
        IsHistoryExpanded = false;

        if (_statsService.ClearHistory())
        {
            SetNotice("已清空全部早读统计记录。", false);
        }
        else if (!string.IsNullOrWhiteSpace(_statsService.LastError))
        {
            SetNotice(_statsService.LastError!, true);
        }
    }

    private void RefreshDevices(bool initial = false)
    {
        var previousId = _selectedDevice?.Id ?? _config.SelectedDeviceId ?? string.Empty;
        var devices = _audio.GetCaptureDevices();

        _suppressDevicePersistence = true;
        try
        {
            Devices.Clear();
            foreach (var device in devices)
            {
                Devices.Add(device);
            }

            var match = Devices.FirstOrDefault(d =>
                            string.Equals(d.Id, previousId, StringComparison.OrdinalIgnoreCase))
                        ?? Devices.FirstOrDefault(d => d.IsSystemDefault)
                        ?? Devices.FirstOrDefault();

            _selectedDevice = match;
            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _suppressDevicePersistence = false;
        }

        _config.SelectedDeviceId = _selectedDevice?.Id ?? string.Empty;
        OnPropertyChanged(nameof(DeviceHint));

        if (Devices.Count <= 1)
        {
            if (!initial)
            {
                SetNotice(NoDevicesMessage, true);
            }
        }
        else if (string.Equals(_noticeMessage, NoDevicesMessage, StringComparison.Ordinal))
        {
            SetNotice(null, false);
        }
    }

    // ------------------------------------------------------------------
    // 音频回调
    // ------------------------------------------------------------------

    /// <summary>在采集线程被调用：先合并丢弃积压帧，再以 20 FPS 切到 UI 线程。</summary>
    private void OnAudioLevelUpdated(object? sender, AudioLevelEventArgs e)
    {
        if (!_isMonitoring)
        {
            return;
        }

        if (Interlocked.Exchange(ref _levelUpdatePending, 1) == 1)
        {
            // UI 还没处理完上一帧，丢弃本帧，避免 Dispatcher 队列堆积
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                Interlocked.Exchange(ref _levelUpdatePending, 0);
                ApplyLevel(e);
            }));
        }
        catch (InvalidOperationException)
        {
            // 程序正在退出
            Interlocked.Exchange(ref _levelUpdatePending, 0);
        }
    }

    private void ApplyLevel(AudioLevelEventArgs e)
    {
        if (!IsMonitoring || _disposed)
        {
            return;
        }

        LevelValue = e.Db;

        var result = _detector.Update(e.Db, e.TimestampMs);
        SustainProgress = result.SustainProgress;
        BelowSeconds = result.BelowSeconds;
        _statsService.RecordSample(e.Db, e.Rms, e.TimestampMs, result.IsWarning, result.WarningStarted, e.IsMuted);

        if (result.WarningStarted)
        {
            PlayBeepIfEnabled();
        }

        if (IsWarning != result.IsWarning)
        {
            IsWarning = result.IsWarning;
        }
    }

    private void OnAudioFaulted(object? sender, string message)
    {
        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (_disposed)
                {
                    return;
                }

                var wasMonitoring = IsMonitoring;
                StopMonitoringInternal(notice: null, releasePower: true, stopReason: SessionStopReason.Fault);
                RefreshDevices();

                if (wasMonitoring)
                {
                    SetNotice(message, true);
                }
            }));
        }
        catch (InvalidOperationException)
        {
            // 程序正在退出
        }
    }

    private void PlayBeepIfEnabled()
    {
        if (!EnableBeep)
        {
            return;
        }

        try
        {
            SystemSounds.Exclamation.Play();
        }
        catch
        {
            // 提示音失败不影响提醒
        }
    }

    // ------------------------------------------------------------------
    // 配置持久化
    // ------------------------------------------------------------------

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveConfig();
    }

    private void ScheduleSave()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }
        catch (InvalidOperationException)
        {
            // 退出阶段 Dispatcher 已关闭，直接同步保存
            SaveConfig();
        }
    }

    private void SaveConfig()
    {
        _config.LowVolumeThresholdDb = LowVolumeThresholdDb;
        _config.SustainSeconds = SustainSeconds;
        _config.CalibrationOffsetDb = CalibrationOffsetDb;

        if (!_configService.Save(_config) && _configService.LastError is { Length: > 0 } error)
        {
            SetNotice(error, true);
        }
    }

    private void ApplySettingsToEngine()
    {
        _detector.ThresholdDb = LowVolumeThresholdDb;
        _detector.SustainSeconds = SustainSeconds;
        _detector.HysteresisDb = AppConfig.HysteresisDb;
        _detector.RecoverySeconds = AppConfig.RecoverySeconds;
        _audio.CalibrationOffsetDb = CalibrationOffsetDb;
    }

    private void SetNotice(string? message, bool isError)
    {
        var normalized = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        NoticeIsError = isError && normalized is not null;
        NoticeMessage = normalized;
    }

    private enum SessionStopReason
    {
        Manual,
        Schedule,
        Fault,
        Shutdown,
        DeviceSwitch,
    }
}
