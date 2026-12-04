using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class CalibrationViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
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

    public CalibrationViewModel(OnlineTestRepository repo) => _repo = repo;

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
    }

    partial void OnIsAmend3aChanged(bool value)
    {
        if (_isLoading) return;
        if (value)
        {
            IsAmend3b = false;
            StandardVoltage = _amend3a.StandardVoltage;
            ApplyProfile(_amend3a);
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
        await _repo.SaveCalibrationProfileAsync(profile);
        if (key == "Amend3a") _amend3a = profile; else _amend3b = profile;
        StatusMessage = $"Saved {key} calibration coefficients.";
    }
}
