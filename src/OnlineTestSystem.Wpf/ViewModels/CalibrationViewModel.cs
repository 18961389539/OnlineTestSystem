using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 页面操作结果的语义级别：决定状态文字的颜色与轻提示类型。
/// 失败/超差必须是 Error/Warning，不能再和成功共用“成功绿”。
/// </summary>
public enum OperationStatusKind
{
    None,
    Info,
    Success,
    Warning,
    Error
}

/// <summary>校准页签索引，与 CalibrationPageView 的 TabControl.SelectedIndex 对应。</summary>
public enum CalibrationPageSectionIndex
{
    Coefficients = 0,
    Verification = 1,
    Transfer = 2
}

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
    private DateTime? _lastSavedAtBoxA;
    private DateTime? _lastSavedAtBoxB;
    /// <summary>最近一次被移除的孔径行（孔径、系数、原位置），供“撤销删除”恢复。</summary>
    private (double HoleSizeMm, double Factor, int Index)? _lastRemovedHoleFactor;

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
    /// 表单相对当前箱型已保存标定是否有未保存修改。
    /// 界面据此在核查/比对区提示；核查与比对也只针对已保存并生效的系数。
    /// </summary>
    [ObservableProperty] private bool _hasUnsavedChanges;

    /// <summary>最近一次操作的语义级别；界面按它给状态文字着色，不再一律显示成功绿。</summary>
    [ObservableProperty] private OperationStatusKind _statusKind = OperationStatusKind.None;

    /// <summary>当前页签：0=标定系数，1=核查与比对，2=设备间传递。</summary>
    [ObservableProperty] private int _selectedSectionIndex;

    /// <summary>当前箱型最近一次保存标定的时间（来自审计日志；无记录时为 null）。</summary>
    [ObservableProperty] private DateTime? _lastSavedAt;

    /// <summary>与已保存版本相比的差异摘要（未保存修改时才非空）。</summary>
    [ObservableProperty] private string _unsavedChangeSummary = string.Empty;

    /// <summary>孔径表“撤销删除”是否可用（刚移除过一行且尚未恢复）。</summary>
    [ObservableProperty] private bool _canUndoRemoveHoleFactor;

    /// <summary>输入层即时“经验范围”软提示：系数/孔径系数超出 0.5~2.0 或标准电压超出 50~300 V 时显示。</summary>
    [ObservableProperty] private string _plausibilityHintText = string.Empty;
    [ObservableProperty] private bool _hasPlausibilityHint;

    /// <summary>保存栏左侧状态文案：已保存 / 有未保存修改 · 上次保存时间。</summary>
    public string SaveStateText
    {
        get
        {
            if (HasUnsavedChanges)
            {
                return LastSavedAt is DateTime dirtySavedAt
                    ? Loc.F("CalSaveStateUnsaved", "Unsaved changes · Last saved {0:yyyy-MM-dd HH:mm}", dirtySavedAt)
                    : Loc.T("CalSaveStateUnsavedNoTime", "Unsaved changes");
            }
            return LastSavedAt is DateTime savedAt
                ? Loc.F("CalSaveStateSaved", "Saved · {0:yyyy-MM-dd HH:mm}", savedAt)
                : Loc.T("CalSaveStateClean", "No unsaved changes");
        }
    }

    partial void OnHasUnsavedChangesChanged(bool value) => OnPropertyChanged(nameof(SaveStateText));

    partial void OnLastSavedAtChanged(DateTime? value) => OnPropertyChanged(nameof(SaveStateText));

    /// <summary>仅供测试替换确认框；为 null 时走 <see cref="UiNotifier.ShowDialog"/>。</summary>
    internal Func<string, string, bool>? ConfirmHandler { get; set; }

    private bool Confirm(string message, string title)
        => ConfirmHandler?.Invoke(message, title)
           ?? UiNotifier.ShowDialog(
               null, message, title,
               MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>统一写状态并同步一条轻提示：失败/告警不再只出现在页面最底部。</summary>
    private void SetStatus(OperationStatusKind kind, string message)
    {
        StatusKind = kind;
        StatusMessage = message;
        switch (kind)
        {
            case OperationStatusKind.Success:
                UiNotifier.Success(message);
                break;
            case OperationStatusKind.Warning:
                UiNotifier.Warning(message);
                break;
            case OperationStatusKind.Error:
                UiNotifier.Error(message);
                break;
            case OperationStatusKind.Info:
                UiNotifier.Info(message);
                break;
        }
    }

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

    /// <summary>最近一次 Confirm 是否成功落库。</summary>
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
            ResetBoxSpecificInputs();
        }
        finally
        {
            _isLoading = false;
        }
        RefreshPreview();
        RefreshUnsavedChanges();
        await LoadVerificationHistoryAsync();
        await LoadSaveTimestampsAsync();
    }

    /// <summary>从审计日志读取两箱各自最近一次保存标定的时间，供保存栏显示“上次保存”。</summary>
    private async Task LoadSaveTimestampsAsync()
    {
        if (_auditService is null)
        {
            // 没有审计服务时保留本会话内已记录的保存时间（例如刚保存后又重新载入）。
            UpdateLastSavedAt();
            return;
        }

        try
        {
            var entries = await _auditService.QueryAsync(new AuditQuery(
                Action: AuditActions.SaveCalibration, MaxRows: 200));
            DateTime? boxA = null;
            DateTime? boxB = null;
            foreach (var entry in entries) // 最新在前
            {
                string target = entry.Target?.Trim() ?? string.Empty;
                if (target.Length == 0) continue;
                if (boxB is null && IsBoxBProfileKey(target)) boxB = entry.Timestamp;
                else if (boxA is null && IsBoxAProfileKey(target)) boxA = entry.Timestamp;
            }
            _lastSavedAtBoxA = boxA;
            _lastSavedAtBoxB = boxB;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Loading calibration save timestamps failed");
        }
        UpdateLastSavedAt();
    }

    private static bool IsBoxBProfileKey(string key)
        => key.Equals(CalibrationProfile.BoxBProfileKey, StringComparison.OrdinalIgnoreCase)
           || key.Equals(CalibrationProfile.DefaultProfileKey, StringComparison.OrdinalIgnoreCase)
           || key.Equals("Amend3a", StringComparison.OrdinalIgnoreCase);

    private static bool IsBoxAProfileKey(string key)
        => key.Equals(CalibrationProfile.BoxAProfileKey, StringComparison.OrdinalIgnoreCase)
           || key.Equals(CalibrationProfile.DefaultProfileKey, StringComparison.OrdinalIgnoreCase)
           || key.Equals("Amend3b", StringComparison.OrdinalIgnoreCase);

    private void UpdateLastSavedAt() => LastSavedAt = SelectedBox == TestBox.A ? _lastSavedAtBoxA : _lastSavedAtBoxB;

    partial void OnStandardVoltageChanged(double value) => RefreshUnsavedChanges();

    partial void OnKShutHChanged(double value) => RefreshUnsavedChanges();

    partial void OnKRpmChanged(double value) => RefreshUnsavedChanges();

    /// <summary>刷新“未保存修改”指示、差异摘要与输入层经验范围提示；所有会改变表单的路径都要调用。</summary>
    private void RefreshUnsavedChanges()
    {
        HasUnsavedChanges = HasUnsavedFormChanges();
        UnsavedChangeSummary = BuildChangeSummary();
        RefreshPlausibilityHints();
    }

    /// <summary>
    /// 失焦即提示的“经验范围”软约束：不拦保存，只在输入区常显提醒，
    /// 让填反/差一个数量级在点保存之前就被看见（保存时的大变更确认框仍会再确认一次）。
    /// </summary>
    private void RefreshPlausibilityHints()
    {
        var hints = new List<string>();
        if (StandardVoltage < 50 || StandardVoltage > 300)
            hints.Add(Loc.F("CalAnomalyVoltageRange",
                "Standard voltage {0:0.#} V is outside the usual range 50–300 V.", StandardVoltage));

        void CheckFactor(string label, double value)
        {
            if (value < FactorPlausibleMin || value > FactorPlausibleMax)
                hints.Add(Loc.F("CalAnomalyRange",
                    "{0} = {1:0.###} is outside the usual range 0.5–2.0.", label, value));
        }

        CheckFactor(Loc.T("LblCoeffFullOpenFlow", "Full Open Flow"), KOpenQ);
        CheckFactor(Loc.T("LblCoeffFullOpenPower", "Full Open Power"), KOpenPow);
        CheckFactor(Loc.T("LblCoeffFullOpenCurrent", "Full Open Current"), KOpenCur);
        CheckFactor(Loc.T("LblVacuum", "Full Closed Vacuum"), KShutH);
        CheckFactor(Loc.T("LblInletPower", "Inlet Power"), KP2);
        CheckFactor(Loc.T("LblCoeffEfficiency", "Efficiency"), KEta);
        CheckFactor(Loc.T("LblCoeffRpm", "RPM"), KRpm);

        foreach (var row in HoleFactors)
        {
            if (!double.IsFinite(row.HoleSizeMm) || row.HoleSizeMm < 0
                || !double.IsFinite(row.Factor) || row.Factor <= 0)
                continue; // 非法值由输入校验/保存校验负责
            if (row.Factor < FactorPlausibleMin || row.Factor > FactorPlausibleMax)
            {
                hints.Add(Loc.F("CalAnomalyHoleRange",
                    "Hole {0:0.###} mm factor {1:0.###} is outside the usual range 0.5–2.0.",
                    row.HoleSizeMm, row.Factor));
            }
        }

        PlausibilityHintText = hints.Count == 0
            ? string.Empty
            : Loc.F("CalRangeHint", "Outside the usual range: {0}", string.Join("; ", hints));
        HasPlausibilityHint = hints.Count > 0;
    }

    /// <summary>对比已保存标定与当前表单，生成保存栏旁的差异摘要。</summary>
    private string BuildChangeSummary()
    {
        var saved = CurrentProfile;
        var parts = new List<string>();
        void Add(string label, double oldValue, double newValue)
        {
            if (Math.Abs(oldValue - newValue) > 1e-12)
                parts.Add(Loc.F("CalChangeItem", "{0}: {1:0.####} → {2:0.####}", label, oldValue, newValue));
        }

        Add(Loc.T("LblStandardVoltage", "Standard Voltage"), saved.StandardVoltage, StandardVoltage);
        Add(Loc.T("LblCoeffFullOpenFlow", "Full Open Flow"), saved.KOpenQ, KOpenQ);
        Add(Loc.T("LblCoeffFullOpenPower", "Full Open Power"), saved.KOpenPow, KOpenPow);
        Add(Loc.T("LblCoeffFullOpenCurrent", "Full Open Current"), saved.KOpenCur, KOpenCur);
        Add(Loc.T("LblVacuum", "Full Closed Vacuum"), saved.KShutH, KShutH);
        Add(Loc.T("LblInletPower", "Inlet Power"), saved.KP2, KP2);
        Add(Loc.T("LblCoeffEfficiency", "Efficiency"), saved.KEta, KEta);
        Add(Loc.T("LblCoeffRpm", "RPM"), saved.KRpm, KRpm);

        var oldHoles = CalibrationHoleFactors.ParseOrEmpty(saved.HoleFactorsJson);
        var newHoles = CalibrationHoleFactors.ParseOrEmpty(BuildHoleFactorsJson());
        foreach (var entry in newHoles)
        {
            var previous = oldHoles.FirstOrDefault(x =>
                Math.Abs(x.HoleSizeMm - entry.HoleSizeMm) <= CalibrationHoleFactors.HoleToleranceMm);
            if (previous is null)
            {
                parts.Add(Loc.F("CalChangeHoleItem", "Hole {0:0.###} mm: {1} → {2:0.####}",
                    entry.HoleSizeMm, Loc.T("CalChangeHoleAdded", "not set"), entry.Factor));
            }
            else if (Math.Abs(previous.Factor - entry.Factor) > 1e-12)
            {
                parts.Add(Loc.F("CalChangeHoleItem", "Hole {0:0.###} mm: {1} → {2:0.####}",
                    entry.HoleSizeMm, previous.Factor, entry.Factor));
            }
        }
        foreach (var old in oldHoles)
        {
            if (!newHoles.Any(x => Math.Abs(x.HoleSizeMm - old.HoleSizeMm) <= CalibrationHoleFactors.HoleToleranceMm))
            {
                parts.Add(Loc.F("CalChangeHoleItem", "Hole {0:0.###} mm: {1} → {2:0.####}",
                    old.HoleSizeMm, old.Factor, Loc.T("CalChangeHoleRemoved", "removed")));
            }
        }

        if (parts.Count == 0) return string.Empty;
        const int maxListed = 8;
        string body = string.Join("; ", parts.Take(maxListed));
        if (parts.Count > maxListed)
            body += "; " + Loc.F("CalChangeMore", "… and {0} more", parts.Count - maxListed);
        return Loc.F("CalChangeSummary", "Compared with saved: {0}", body);
    }

    /// <summary>
    /// 切换箱型 / 重新载入 / 导入传递包后，清掉带单位的临时输入与结果：
    /// 单位已随箱型切换（L/s↔CFM、kPa↔inH2O），旧数值不能原样保留。
    /// </summary>
    private void ResetBoxSpecificInputs()
    {
        VerifyReferenceText = string.Empty;
        VerifyMeasuredText = string.Empty;
        VerifyStandardDeviceText = string.Empty;
        ResetSampleComparison(keepIdentity: true);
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
        UpdateLastSavedAt();
    }

    /// <summary>切换箱型前保护未保存修改：当前表单与已保存档不一致时先问一句。</summary>
    private bool ConfirmSwitchBox()
    {
        if (!HasUnsavedFormChanges()) return true;
        return Confirm(
            Loc.T("MsgCalibSwitchBoxUnsaved",
                "The current box has unsaved changes; switching loads the other box's saved values and discards the form edits. Continue?"),
            Loc.T("LblTestBox", "Test box"));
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

    public bool HasUnsavedFormChanges()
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
        ResetBoxSpecificInputs();
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    /// <summary>载入当前箱型的默认标定：7 项标量系数 1.0 + 旧程序默认孔径系数表（只改表单，需确认保存）。</summary>
    [RelayCommand]
    private void LoadDefaultCalibration()
    {
        if (!Confirm(
                Loc.T("MsgCalibDefaultsConfirm",
                    "Reset the form to the default calibration for this box (all 7 scalar factors to 1.0 plus the default hole table)? Unsaved edits will be overwritten; nothing is saved until you click Confirm."),
                Loc.T("BtnLoadDefaultCalibration", "Load box defaults")))
            return;

        CalibrationProfile defaults = LegacyCalibrationDefaults.CreateProfile(SelectedBox);
        ApplyProfile(defaults);
        RefreshPreview();
        RefreshUnsavedChanges();
        SetStatus(OperationStatusKind.Info, Loc.T("MsgCalibDefaultsLoaded",
            "Loaded the default calibration for this box (1.0 scalars plus the default hole table). Nothing is saved until you confirm."));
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
        _lastRemovedHoleFactor = null;
        CanUndoRemoveHoleFactor = false;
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
        RefreshUnsavedChanges();
    }

    private void OnHoleFactorRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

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
        RefreshUnsavedChanges();
    }

    [RelayCommand]
    private void RemoveHoleFactor(CalibrationHoleFactorRow? row)
    {
        if (row == null) return;
        int index = HoleFactors.IndexOf(row);
        row.PropertyChanged -= OnHoleFactorRowChanged;
        HoleFactors.Remove(row);
        _lastRemovedHoleFactor = (row.HoleSizeMm, row.Factor, index);
        CanUndoRemoveHoleFactor = true;
        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    /// <summary>撤销最近一次孔径行移除：按原位置与原系数恢复（只改表单，不落库）。</summary>
    [RelayCommand]
    private void UndoRemoveHoleFactor()
    {
        if (_lastRemovedHoleFactor is not { } removed) return;
        _lastRemovedHoleFactor = null;
        CanUndoRemoveHoleFactor = false;

        if (HoleFactors.Any(r => Math.Abs(r.HoleSizeMm - removed.HoleSizeMm) <= CalibrationHoleFactors.HoleToleranceMm))
        {
            SetStatus(OperationStatusKind.Warning, Loc.F("MsgCalibHoleFactorUndoConflict",
                "Hole {0:0.###} mm is already configured; the removed row was not restored.",
                removed.HoleSizeMm));
            return;
        }

        var row = new CalibrationHoleFactorRow { HoleSizeMm = removed.HoleSizeMm, Factor = removed.Factor };
        row.PropertyChanged += OnHoleFactorRowChanged;
        HoleFactors.Insert(Math.Clamp(removed.Index, 0, HoleFactors.Count), row);
        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
        RefreshUnsavedChanges();
        SetStatus(OperationStatusKind.Info, Loc.T("MsgCalibHoleFactorRestored",
            "Restored the removed hole factor row (unsaved; click Save calibration to apply)."));
    }

    /// <summary>按孔径升序整理孔径表行顺序（只影响显示顺序，不影响保存内容与版本指纹）。</summary>
    [RelayCommand]
    private void SortHoleFactors()
    {
        if (HoleFactors.Count < 2) return;
        var sorted = HoleFactors.OrderBy(r => r.HoleSizeMm).ToList();
        for (int target = 0; target < sorted.Count; target++)
        {
            int current = HoleFactors.IndexOf(sorted[target]);
            if (current != target) HoleFactors.Move(current, target);
        }
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    /// <summary>一键补全未配置的标准孔径（系数 1.0 = 不修正）；已有孔径保持不变。</summary>
    [RelayCommand]
    private void FillStandardHoleFactors()
    {
        int added = 0;
        foreach (double size in StandardHoleSizesMm.OrderBy(s => s))
        {
            if (HoleFactors.Any(r => Math.Abs(r.HoleSizeMm - size) <= CalibrationHoleFactors.HoleToleranceMm))
                continue;
            var row = new CalibrationHoleFactorRow { HoleSizeMm = size, Factor = 1.0 };
            row.PropertyChanged += OnHoleFactorRowChanged;
            HoleFactors.Add(row);
            added++;
        }

        if (added == 0)
        {
            SetStatus(OperationStatusKind.Info, Loc.T("MsgCalibHoleFactorsAllPresent",
                "All standard hole sizes are already configured."));
            return;
        }

        _lastRemovedHoleFactor = null;
        CanUndoRemoveHoleFactor = false;
        OnPropertyChanged(nameof(HasHoleFactors));
        RefreshPreview();
        RefreshUnsavedChanges();
        SetStatus(OperationStatusKind.Info, Loc.F("MsgCalibHoleFactorsFilled",
            "Added {0} standard hole size(s) with factor 1.0 (unsaved; click Save calibration to apply).", added));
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
            SetStatus(OperationStatusKind.Warning,
                Loc.T("ValCalibrationFactor", "All calibration factors and standard voltage must be greater than 0."));
            return;
        }
        if (!AreHoleFactorsValid(out string holeMessage))
        {
            SetStatus(OperationStatusKind.Warning, holeMessage);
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
        // 而是弹带差异明细的确认框——既不误伤正常标定，也能拦住填反/差一个数量级。
        var anomalies = DetectLargeChanges(before, profile);
        if (anomalies.Count > 0)
        {
            bool confirmed = Confirm(
                Loc.F("MsgCalibLargeChangeConfirmDialog",
                    "Large changes detected:\n{0}\n\nSave this calibration anyway?",
                    string.Join(Environment.NewLine, anomalies.Select(a => "  · " + a))),
                Loc.T("BtnSaveCalibration", "Save calibration"));
            if (!confirmed)
            {
                LastSaveSucceeded = false;
                SetStatus(OperationStatusKind.Warning, Loc.T("MsgCalibLargeChangeCancelled",
                    "Save cancelled: large changes were not confirmed."));
                return;
            }
        }

        var audit = _audit?.Create(AuditActions.SaveCalibration, key, before, profile);

        try
        {
            // 校准系数与审计共用一次 SaveChanges：审计失败则校准不生效。
            await _repo.SaveCalibrationWithAuditAsync(profile, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save calibration profile {Key} failed", key);
            SetStatus(OperationStatusKind.Error,
                Loc.F("MsgSaveCalibrationFailed", "Save failed: {0}", ex.Message));
            return;
        }

        if (box == TestBox.A) _profileA = profile; else _profileB = profile;
        _lastRemovedHoleFactor = null;
        CanUndoRemoveHoleFactor = false;
        if (box == TestBox.A) _lastSavedAtBoxA = DateTime.Now; else _lastSavedAtBoxB = DateTime.Now;
        UpdateLastSavedAt();
        UpdateLatestVerificationDisplay();
        RefreshUnsavedChanges();
        LastSaveSucceeded = true;
        SetStatus(OperationStatusKind.Success, Loc.F("MsgCalibrationSaved", "Saved calibration profile: {0}",
            box == TestBox.A ? Loc.T("BoxNameA", "ASTM F558 (Box A)") : Loc.T("BoxNameB", "IEC62885-2 (Box B)")));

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

    /// <summary>
    /// 标定保存前的“合理性软约束”：返回需要确认框确认的异常描述。
    /// 只提示不直接拦截，避免正常标定被误挡。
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
