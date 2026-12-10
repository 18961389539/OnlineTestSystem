using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class CalibrationViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly AuditLogger? _audit;
    /// <summary>恢复上次标定要读审计历史；为 null 时该功能直接说明"不可用"，不静默失败。</summary>
    private readonly AuditService? _auditService;
    private CalibrationProfile _amend3a = new() { ProfileKey = "Amend3a", StandardVoltage = 223 };
    private CalibrationProfile _amend3b = new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    private bool _isLoading;

    [ObservableProperty] private bool _isAmend3a = true;
    [ObservableProperty] private bool _isAmend3b;
    [ObservableProperty] private double _standardVoltage = 220;
    [ObservableProperty] private double _kShutH = 1.0;
    [ObservableProperty] private double _kOpenQ = 1.0;
    [ObservableProperty] private double _kOpenPow = 1.0;
    [ObservableProperty] private double _kOpenCur = 1.0;
    [ObservableProperty] private double _kP2 = 1.0;
    [ObservableProperty] private double _kEta = 1.0;
    [ObservableProperty] private double _kRpm = 1.0;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public CalibrationViewModel(
        OnlineTestRepository repo,
        AuditLogger? audit = null,
        AuditService? auditService = null)
    {
        _repo = repo;
        _audit = audit;
        _auditService = auditService;
    }

    /// <summary>载入档位后刷新试算：换了档，"当前系数"这一侧就变了。</summary>
    public async Task LoadAsync(double currentVoltage, double ratedVoltageFallback = 220)
    {
        _isLoading = true;
        try
        {
            (_amend3a, _amend3b) = await _repo.GetCalibrationProfilesAsync();
            double effectiveV = currentVoltage > 0 ? currentVoltage : (ratedVoltageFallback > 0 ? ratedVoltageFallback : 220);
            bool use3b = effectiveV <= 150;
            IsAmend3b = use3b;
            IsAmend3a = !use3b;
            var active = use3b ? _amend3b : _amend3a;
            StandardVoltage = currentVoltage > 0 ? Math.Round(currentVoltage, 0) : active.StandardVoltage;
            ApplyProfile(active);
        }
        finally
        {
            _isLoading = false;
        }

        RefreshPreview();
    }

    partial void OnIsAmend3aChanged(bool value)
    {
        if (_isLoading) return;
        if (value)
        {
            IsAmend3b = false;
            StandardVoltage = _amend3a.StandardVoltage;
            ApplyProfile(_amend3a);
            RefreshPreview();
        }
    }

    partial void OnIsAmend3bChanged(bool value)
    {
        if (_isLoading) return;
        if (value)
        {
            IsAmend3a = false;
            StandardVoltage = _amend3b.StandardVoltage;
            ApplyProfile(_amend3b);
            RefreshPreview();
        }
    }

    private void ApplyProfile(CalibrationProfile p)
    {
        KShutH = p.KShutH;
        KOpenQ = p.KOpenQ;
        KOpenPow = p.KOpenPow;
        KOpenCur = p.KOpenCur;
        KP2 = p.KP2;
        KEta = p.KEta;
        KRpm = p.KRpm;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (!AreFactorsValid())
        {
            StatusMessage = Loc.T("ValCalibrationFactor", "All calibration factors and standard voltage must be greater than 0.");
            return;
        }

        string key = IsAmend3b ? "Amend3b" : "Amend3a";
        var profile = new CalibrationProfile
        {
            ProfileKey = key,
            StandardVoltage = StandardVoltage,
            KShutH = KShutH,
            KOpenQ = KOpenQ,
            KOpenPow = KOpenPow,
            KOpenCur = KOpenCur,
            KP2 = KP2,
            KEta = KEta,
            KRpm = KRpm
        };

        object? before = key == "Amend3a" ? _amend3a : _amend3b;
        var audit = _audit?.Create(AuditActions.SaveCalibration, key, before, profile);

        try
        {
            // 校准系数与审计共用一次 SaveChanges：审计失败则校准不生效。
            await _repo.SaveCalibrationWithAuditAsync(profile, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save calibration profile {Key} failed", key);
            StatusMessage = Loc.F("MsgSaveCalibrationFailed", "Save failed: {0}", ex.Message);
            return;
        }

        if (key == "Amend3a") _amend3a = profile; else _amend3b = profile;
        StatusMessage = Loc.F("MsgCalibrationSaved", "Saved calibration profile: {0}", key);

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
    }

    private bool AreFactorsValid()
        => IsPositiveFinite(StandardVoltage)
           && IsPositiveFinite(KShutH)
           && IsPositiveFinite(KOpenQ)
           && IsPositiveFinite(KOpenPow)
           && IsPositiveFinite(KOpenCur)
           && IsPositiveFinite(KP2)
           && IsPositiveFinite(KEta)
           && IsPositiveFinite(KRpm);

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;
}
