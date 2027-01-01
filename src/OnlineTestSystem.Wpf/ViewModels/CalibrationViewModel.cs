using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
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
    // 旧程序口径：按箱型维护两套标定系数（B 箱 = IEC62885-2，A 箱 = ASTM F558），不再按电压分 Amend3a/Amend3b。
    private CalibrationProfile _profileB = new() { ProfileKey = CalibrationProfile.BoxBProfileKey, StandardVoltage = 220 };
    private CalibrationProfile _profileA = new() { ProfileKey = CalibrationProfile.BoxAProfileKey, StandardVoltage = 220 };
    private bool _isLoading;

    [ObservableProperty] private bool _isBoxB = true;
    [ObservableProperty] private bool _isBoxA;

    /// <summary>当前编辑的箱型标定档：B 箱（IEC62885-2）或 A 箱（ASTM F558）。</summary>
    public TestBox SelectedBox => IsBoxA ? TestBox.A : TestBox.B;

    /// <summary>当前选中箱型“已保存”的标定档（预览/恢复/审计 before 使用）。</summary>
    public CalibrationProfile CurrentProfile => SelectedBox == TestBox.A ? _profileA : _profileB;

    [ObservableProperty] private double _standardVoltage = 220;
    [ObservableProperty] private double _kShutH = 1.0;
    [ObservableProperty] private double _kOpenQ = 1.0;
    [ObservableProperty] private double _kOpenPow = 1.0;
    [ObservableProperty] private double _kOpenCur = 1.0;
    [ObservableProperty] private double _kP2 = 1.0;
    [ObservableProperty] private double _kEta = 1.0;
    [ObservableProperty] private double _kRpm = 1.0;
    [ObservableProperty] private string _statusMessage = string.Empty;

    /// <summary>按孔板直径(mm)配置的真空度系数；空表示全部未配置（非全闭按 1.0，全闭沿用 KShutH）。</summary>
    public ObservableCollection<CalibrationHoleFactorRow> HoleFactors { get; } = new();

    public bool HasHoleFactors => HoleFactors.Count > 0;

    /// <summary>最近一次 Confirm 是否成功落库；页面据此决定弹成功还是告警提示。</summary>
    public bool LastSaveSucceeded { get; private set; }

    public CalibrationViewModel(
        OnlineTestRepository repo,
        AuditLogger? audit = null,
        AuditService? auditService = null)
    {
        _repo = repo;
        _audit = audit;
        _auditService = auditService;
    }

    /// <summary>
    /// 载入 B/A 两套箱型标定系数并刷新试算；<paramref name="selectedBox"/> 指定进入页面时选中的箱型
    /// （通常来自当前生产配方的箱型选择）。电压参数仅作无标定数据时的标准电压回退。
    /// </summary>
    public async Task LoadAsync(double currentVoltage, double ratedVoltageFallback = 220, TestBox? selectedBox = null)
    {
        _isLoading = true;
        try
        {
            (_profileB, _profileA) = await _repo.GetCalibrationProfilesAsync();
            var box = selectedBox ?? TestBox.B;
            IsBoxB = box == TestBox.B;
            IsBoxA = box == TestBox.A;

            double effectiveV = currentVoltage > 0 ? currentVoltage : (ratedVoltageFallback > 0 ? ratedVoltageFallback : 220);
            var active = box == TestBox.A ? _profileA : _profileB;
            if (active.StandardVoltage > 0)
                StandardVoltage = active.StandardVoltage;
            else
            {
                active.StandardVoltage = Math.Round(effectiveV, 0);
                StandardVoltage = active.StandardVoltage;
            }
            ApplyProfile(active);
        }
        finally
        {
            _isLoading = false;
        }
        RefreshPreview();
    }

    partial void OnIsBoxBChanged(bool value)
    {
        if (_isLoading || !value) return;
        SwitchBox(TestBox.B);
    }

    partial void OnIsBoxAChanged(bool value)
    {
        if (_isLoading || !value) return;
        SwitchBox(TestBox.A);
    }

    private void SwitchBox(TestBox box)
    {
        bool prev = _isLoading;
        _isLoading = true;
        try
        {
            IsBoxB = box == TestBox.B;
            IsBoxA = box == TestBox.A;
        }
        finally
        {
            _isLoading = prev;
        }
        ApplyProfile(box == TestBox.A ? _profileA : _profileB);
        RefreshPreview();
    }

    private void ApplyProfile(CalibrationProfile p)
    {
        if (p.StandardVoltage > 0)
            StandardVoltage = p.StandardVoltage;
        KShutH = p.KShutH;
        KOpenQ = p.KOpenQ;
        KOpenPow = p.KOpenPow;
        KOpenCur = p.KOpenCur;
        KP2 = p.KP2;
        KEta = p.KEta;
        KRpm = p.KRpm;
        LoadHoleFactors(p.HoleFactorsJson);
    }

    /// <summary>把标定档里的孔径系数表填进可编辑行（切换档位/载入/恢复时调用）。</summary>
    public void LoadHoleFactors(string? json)
    {
        foreach (var row in HoleFactors)
            row.PropertyChanged -= OnHoleFactorRowChanged;
        HoleFactors.Clear();

        foreach (var entry in CalibrationHoleFactors.ParseOrEmpty(json))
        {
            var row = new CalibrationHoleFactorRow
            {
                HoleSizeMm = entry.HoleSizeMm,
                Factor = entry.Factor
            };
            row.PropertyChanged += OnHoleFactorRowChanged;
            HoleFactors.Add(row);
        }

        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
    }

    private void OnHoleFactorRowChanged(object? sender, PropertyChangedEventArgs e) => RefreshPreview();

    private static readonly double[] StandardHoleSizesMm = { 50, 40, 30, 23, 19, 16, 13, 10, 6.5, 0 };

    [RelayCommand]
    private void AddHoleFactor()
    {
        double? unused = StandardHoleSizesMm
            .Where(size => !HoleFactors.Any(row => Math.Abs(row.HoleSizeMm - size) <= CalibrationHoleFactors.HoleToleranceMm))
            .Select(size => (double?)size)
            .FirstOrDefault();
        double holeSize = unused
            ?? (HoleFactors.Count == 0 ? 50 : Math.Round(HoleFactors.Max(row => row.HoleSizeMm) + 1, 3));
        var row = new CalibrationHoleFactorRow { HoleSizeMm = holeSize, Factor = 1.0 };
        row.PropertyChanged += OnHoleFactorRowChanged;
        HoleFactors.Add(row);
        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
    }

    [RelayCommand]
    private void RemoveHoleFactor(CalibrationHoleFactorRow? row)
    {
        if (row == null) return;
        row.PropertyChanged -= OnHoleFactorRowChanged;
        HoleFactors.Remove(row);
        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
    }

    /// <summary>当前表单行的规范 JSON（供保存与试算预览使用）。</summary>
    internal string BuildHoleFactorsJson()
        => CalibrationHoleFactors.Serialize(
            HoleFactors
                .Where(row => double.IsFinite(row.HoleSizeMm) && row.HoleSizeMm >= 0
                              && double.IsFinite(row.Factor) && row.Factor > 0)
                .Select(row => new CalibrationHoleFactor(row.HoleSizeMm, row.Factor)));

    private bool AreHoleFactorsValid(out string message)
    {
        message = string.Empty;
        foreach (var row in HoleFactors)
        {
            if (!double.IsFinite(row.HoleSizeMm) || row.HoleSizeMm < 0
                || !double.IsFinite(row.Factor) || row.Factor <= 0)
            {
                message = Loc.T("ValCalibHoleFactorRange",
                    "Hole size must be 0 or greater and the vacuum factor must be greater than 0.");
                return false;
            }
        }

        for (int i = 0; i < HoleFactors.Count; i++)
        {
            for (int j = i + 1; j < HoleFactors.Count; j++)
            {
                if (Math.Abs(HoleFactors[i].HoleSizeMm - HoleFactors[j].HoleSizeMm) <= CalibrationHoleFactors.HoleToleranceMm)
                {
                    message = Loc.F("ValCalibHoleFactorDuplicate",
                        "Hole size {0} mm is configured more than once. Merge or remove the duplicate row.",
                        HoleFactors[i].HoleSizeMm);
                    return false;
                }
            }
        }
        return true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        LastSaveSucceeded = false;
        if (!AreFactorsValid())
        {
            StatusMessage = Loc.T("ValCalibrationFactor", "All calibration factors and standard voltage must be greater than 0.");
            return;
        }
        if (!AreHoleFactorsValid(out string holeMessage))
        {
            StatusMessage = holeMessage;
            return;
        }

        TestBox box = SelectedBox;
        string key = TestBoxes.ProfileKey(box);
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
            KRpm = KRpm,
            HoleFactorsJson = BuildHoleFactorsJson()
        };

        CalibrationProfile before = box == TestBox.A ? _profileA : _profileB;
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

        if (box == TestBox.A) _profileA = profile; else _profileB = profile;
        LastSaveSucceeded = true;
        StatusMessage = Loc.F("MsgCalibrationSaved", "Saved calibration profile: {0}",
            box == TestBox.A ? Loc.T("BoxNameA", "ASTM F558 (Box A)") : Loc.T("BoxNameB", "IEC62885-2 (Box B)"));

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
