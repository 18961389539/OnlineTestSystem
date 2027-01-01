using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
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
    private CalibrationProfile _profileA = new() { ProfileKey = CalibrationProfile.BoxAProfileKey, StandardVoltage = 120 };
    private bool _isLoading;
    private TestBox _currentBox = TestBox.B;
    /// <summary>二次确认指纹：第一次点确认发现变更过大时记下表单指纹，表单不变时再点一次才保存。</summary>
    private string? _pendingLargeChangeFingerprint;

    private const double ScalarLargeChangeFraction = 0.20;
    private const double HoleLargeChangeFraction = 0.50;
    private const double FactorPlausibleMin = 0.5;
    private const double FactorPlausibleMax = 2.0;
    private const double HoleJumpRatio = 1.5;

    [ObservableProperty] private bool _isBoxB = true;
    [ObservableProperty] private bool _isBoxA;

    /// <summary>高级系数默认折叠：全闭真空度/吸入功率/吸入效率/转速只在需要时展开。</summary>
    [ObservableProperty] private bool _showAdvancedCoefficients;

    /// <summary>
    /// 折叠实现用高度 0 + 裁剪而不是 Visibility.Collapsed：
    /// 控件始终留在视觉树里，保存校验与既有绑定不因折叠而失效。
    /// </summary>
    public double AdvancedCoefficientsHeight => ShowAdvancedCoefficients ? double.NaN : 0;

    partial void OnShowAdvancedCoefficientsChanged(bool value)
        => OnPropertyChanged(nameof(AdvancedCoefficientsHeight));

    /// <summary>当前箱型对应的标准与单位提示（欧标/美标依据显性展示）。</summary>
    public string BoxStandardText => IsBoxA
        ? Loc.T("CalBoxStandardA", "ASTM F558 · CFM / inH2O")
        : Loc.T("CalBoxStandardB", "EN 60312-1 / EN IEC 62885-2 · L/s / kPa");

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
        InitializeCalcTargets();
        InitializeVerificationItems();
        InitializeSampleComparisonRows();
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
            _currentBox = box;
            SetBoxFlags(box);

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
            _pendingLargeChangeFingerprint = null;
        }
        finally
        {
            _isLoading = false;
        }
        RefreshPreview();
        await LoadVerificationHistoryAsync();
    }

    partial void OnIsBoxBChanged(bool value)
    {
        if (_isLoading || !value || _currentBox == TestBox.B) return;
        if (!ConfirmSwitchBox()) { RevertBoxSelection(); return; }
        SwitchBox(TestBox.B);
    }

    partial void OnIsBoxAChanged(bool value)
    {
        if (_isLoading || !value || _currentBox == TestBox.A) return;
        if (!ConfirmSwitchBox()) { RevertBoxSelection(); return; }
        SwitchBox(TestBox.A);
    }

    private void SetBoxFlags(TestBox box)
    {
        IsBoxB = box == TestBox.B;
        IsBoxA = box == TestBox.A;
        OnPropertyChanged(nameof(BoxStandardText));
        OnPropertyChanged(nameof(VerifyUnitText));
        UpdateSampleComparisonUnits();
        UpdateLatestVerificationDisplay();
    }

    /// <summary>切换箱型前保护未保存修改：当前表单与已保存档不一致时先问一句。</summary>
    private bool ConfirmSwitchBox()
    {
        if (!HasUnsavedFormChanges()) return true;
        return UiNotifier.ShowDialog(
            null,
            Loc.T("MsgCalibSwitchBoxUnsaved",
                "The current box has unsaved changes; switching loads the other box's saved values and discards the form edits. Continue?"),
            Loc.T("LblTestBox", "Test box"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void RevertBoxSelection()
    {
        bool prev = _isLoading;
        _isLoading = true;
        try
        {
            SetBoxFlags(_currentBox);
        }
        finally
        {
            _isLoading = prev;
        }
    }

    private bool HasUnsavedFormChanges()
    {
        var p = CurrentProfile;
        return StandardVoltage != p.StandardVoltage
               || KShutH != p.KShutH
               || KOpenQ != p.KOpenQ
               || KOpenPow != p.KOpenPow
               || KOpenCur != p.KOpenCur
               || KP2 != p.KP2
               || KEta != p.KEta
               || KRpm != p.KRpm
               || !string.Equals(BuildHoleFactorsJson(), CanonicalHoleFactorsJson(p.HoleFactorsJson), StringComparison.Ordinal);
    }

    private static string CanonicalHoleFactorsJson(string? json)
        => CalibrationHoleFactors.IsValidJson(json)
            ? CalibrationHoleFactors.Serialize(CalibrationHoleFactors.ParseOrEmpty(json))
            : (json ?? string.Empty);

    private void SwitchBox(TestBox box)
    {
        bool prev = _isLoading;
        _isLoading = true;
        try
        {
            _currentBox = box;
            SetBoxFlags(box);
        }
        finally
        {
            _isLoading = prev;
        }
        ApplyProfile(box == TestBox.A ? _profileA : _profileB);
        _pendingLargeChangeFingerprint = null;
        RefreshPreview();
    }

    /// <summary>载入当前箱型的默认标定：7 项标量系数 1.0 + 旧程序默认孔径系数表（只改表单，需确认保存）。</summary>
    [RelayCommand]
    private void LoadDefaultCalibration()
    {
        CalibrationProfile defaults = LegacyCalibrationDefaults.CreateProfile(SelectedBox);
        ApplyProfile(defaults);
        _pendingLargeChangeFingerprint = null;
        StatusMessage = Loc.T("MsgCalibDefaultsLoaded",
            "Loaded the default calibration for this box (1.0 scalars plus the default hole table). Nothing is saved until you confirm.");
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

        // 合理性软约束：大幅变更/超出经验范围/孔径系数跳变不直接拦截，
        // 而是要求同一份表单再点一次「确认」——既不误伤正常标定，也能拦住填反/差一个数量级。
        var anomalies = DetectLargeChanges(before, profile);
        if (anomalies.Count > 0)
        {
            string fingerprint = BuildFormFingerprint();
            if (!string.Equals(_pendingLargeChangeFingerprint, fingerprint, StringComparison.Ordinal))
            {
                _pendingLargeChangeFingerprint = fingerprint;
                LastSaveSucceeded = false;
                StatusMessage = Loc.F("MsgCalibLargeChangeConfirm",
                    "Large change detected: {0}. Click Confirm again to save.",
                    string.Join("; ", anomalies));
                return;
            }
        }
        _pendingLargeChangeFingerprint = null;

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
        UpdateLatestVerificationDisplay();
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

    private string BuildFormFingerprint() => string.Create(CultureInfo.InvariantCulture,
        $"{StandardVoltage:R}|{KShutH:R}|{KOpenQ:R}|{KOpenPow:R}|{KOpenCur:R}|{KP2:R}|{KEta:R}|{KRpm:R}|{BuildHoleFactorsJson()}");

    /// <summary>
    /// 标定保存前的“合理性软约束”：返回需要二次确认的异常描述。
    /// 只提示不直接拦截，避免正常标定被误挡；表单不变时再点一次确认即可保存。
    /// </summary>
    private IReadOnlyList<string> DetectLargeChanges(CalibrationProfile saved, CalibrationProfile edited)
    {
        var anomalies = new List<string>();
        void CheckScalar(string label, double oldValue, double newValue)
        {
            if (double.IsFinite(oldValue) && oldValue > 0)
            {
                double change = Math.Abs(newValue - oldValue) / oldValue;
                if (change >= ScalarLargeChangeFraction)
                    anomalies.Add(Loc.F("CalAnomalyChanged", "{0} {1:0.###} → {2:0.###} ({3:+0;-0}%)",
                        label, oldValue, newValue, change * 100));
            }
            if (newValue < FactorPlausibleMin || newValue > FactorPlausibleMax)
                anomalies.Add(Loc.F("CalAnomalyRange", "{0} = {1:0.###} is outside the usual range 0.5–2.0.",
                    label, newValue));
        }

        CheckScalar(Loc.T("LblCoeffFullOpenFlow", "Full Open Flow"), saved.KOpenQ, edited.KOpenQ);
        CheckScalar(Loc.T("LblCoeffFullOpenPower", "Full Open Power"), saved.KOpenPow, edited.KOpenPow);
        CheckScalar(Loc.T("LblCoeffFullOpenCurrent", "Full Open Current"), saved.KOpenCur, edited.KOpenCur);
        CheckScalar(Loc.T("LblVacuum", "Full Closed Vacuum"), saved.KShutH, edited.KShutH);
        CheckScalar(Loc.T("LblInletPower", "Inlet Power"), saved.KP2, edited.KP2);
        CheckScalar(Loc.T("LblCoeffEfficiency", "Efficiency"), saved.KEta, edited.KEta);
        CheckScalar(Loc.T("LblCoeffRpm", "RPM"), saved.KRpm, edited.KRpm);

        var oldHoles = CalibrationHoleFactors.ParseOrEmpty(saved.HoleFactorsJson);
        var newHoles = CalibrationHoleFactors.ParseOrEmpty(edited.HoleFactorsJson);
        foreach (var entry in newHoles)
        {
            if (entry.Factor < FactorPlausibleMin || entry.Factor > FactorPlausibleMax)
                anomalies.Add(Loc.F("CalAnomalyHoleRange",
                    "Hole {0:0.###} mm factor {1:0.###} is outside the usual range 0.5–2.0.",
                    entry.HoleSizeMm, entry.Factor));

            var previous = oldHoles.FirstOrDefault(x =>
                Math.Abs(x.HoleSizeMm - entry.HoleSizeMm) <= CalibrationHoleFactors.HoleToleranceMm);
            if (previous is not null && previous.Factor > 0)
            {
                double change = Math.Abs(entry.Factor - previous.Factor) / previous.Factor;
                if (change >= HoleLargeChangeFraction)
                    anomalies.Add(Loc.F("CalAnomalyChanged", "{0} {1:0.###} → {2:0.###} ({3:+0;-0}%)",
                        $"{Loc.T("LblCalibHoleSize", "Hole (mm)")} {entry.HoleSizeMm:0.###} mm",
                        previous.Factor, entry.Factor, change * 100));
            }
        }

        for (int i = 1; i < newHoles.Count; i++)
        {
            var lower = newHoles[i - 1];
            var upper = newHoles[i];
            if (lower.Factor <= 0 || upper.Factor <= 0) continue;
            double ratio = Math.Max(lower.Factor, upper.Factor) / Math.Min(lower.Factor, upper.Factor);
            if (ratio > HoleJumpRatio)
                anomalies.Add(Loc.F("CalAnomalyHoleJump",
                    "Hole factors jump between {0:0.###} mm ({1:0.###}) and {2:0.###} mm ({3:0.###}).",
                    lower.HoleSizeMm, lower.Factor, upper.HoleSizeMm, upper.Factor));
        }

        return anomalies.Take(6).ToList();
    }
}
