using Sonora.Models;

namespace Sonora.ViewModels;

/// <summary>
/// 早读统计简报浮窗 ViewModel：承载单次统计报告、三态评级与 8 秒倒计时进度。
/// </summary>
public sealed class SessionSummaryViewModel : ObservableObject
{
    private SessionReport _report = SessionReport.CreatePreviewSample();
    private bool _isPreview;
    private double _countdownProgress = 1.0;
    private bool _isCountdownPaused;

    public SessionReport Report
    {
        get => _report;
        private set
        {
            if (SetProperty(ref _report, value))
            {
                RaiseReportPropertiesChanged();
            }
        }
    }

    public bool IsPreview
    {
        get => _isPreview;
        private set => SetProperty(ref _isPreview, value);
    }

    /// <summary>剩余自动关闭时间比例（1.0 -&gt; 0.0）。</summary>
    public double CountdownProgress
    {
        get => _countdownProgress;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
            if (Math.Abs(_countdownProgress - clamped) < 0.001)
            {
                return;
            }

            _countdownProgress = clamped;
            OnPropertyChanged();
        }
    }

    public bool IsCountdownPaused
    {
        get => _isCountdownPaused;
        set
        {
            if (SetProperty(ref _isCountdownPaused, value))
            {
                OnPropertyChanged(nameof(PauseHintText));
            }
        }
    }

    public string HeaderMetaText => _report.HeaderMetaText;

    public string EffectiveDurationText => _report.EffectiveDurationText;

    public string ComplianceRateText => _report.ComplianceRateText;

    public string AlertCountText => _report.AlertCountText;

    public string AverageDecibelsText => _report.AverageDecibelsText;

    public string StatusBadgeText => _report.StatusBadgeText;

    public SessionComplianceLevel ComplianceLevel => _report.ComplianceLevel;

    public bool IsGood => _report.ComplianceLevel == SessionComplianceLevel.Good;

    public bool IsSteady => _report.ComplianceLevel == SessionComplianceLevel.Steady;

    public bool IsNeedsImprovement => _report.ComplianceLevel == SessionComplianceLevel.NeedsImprovement;

    public string PauseHintText => _isCountdownPaused ? "已暂停关闭" : "8 秒后自动关闭";

    /// <summary>原地更新简报内容并重置倒计时状态，避免多窗口叠罗汉。</summary>
    public void Update(SessionReport report, bool isPreview)
    {
        ArgumentNullException.ThrowIfNull(report);

        report.Normalize();
        _report = report;
        OnPropertyChanged(nameof(Report));
        RaiseReportPropertiesChanged();

        IsPreview = isPreview;
        CountdownProgress = 1.0;
        IsCountdownPaused = false;
    }

    private void RaiseReportPropertiesChanged()
    {
        OnPropertyChanged(nameof(HeaderMetaText));
        OnPropertyChanged(nameof(EffectiveDurationText));
        OnPropertyChanged(nameof(ComplianceRateText));
        OnPropertyChanged(nameof(AlertCountText));
        OnPropertyChanged(nameof(AverageDecibelsText));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ComplianceLevel));
        OnPropertyChanged(nameof(IsGood));
        OnPropertyChanged(nameof(IsSteady));
        OnPropertyChanged(nameof(IsNeedsImprovement));
    }
}
