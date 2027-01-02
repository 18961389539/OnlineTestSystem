using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class ModelSettingsViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly AuditLogger? _audit;
    private readonly AuditService? _auditService;
    private readonly ModelReferenceDataService? _referenceData;

    public ObservableCollection<VacuumModelSetting> Models { get; } = new();
    /// <summary>机种表为空时展示统一空状态，并提供重新查询入口。</summary>
    public bool HasModels => Models.Count > 0;

    /// <summary>机型列表的过滤视图，DataGrid 绑定它而非原始集合。</summary>
    public ICollectionView ModelView { get; }

    [ObservableProperty] private string _modelFilter = string.Empty;

    partial void OnModelFilterChanged(string value)
    {
        ModelView.Refresh();
        OnPropertyChanged(nameof(HasModelFilter));
        OnPropertyChanged(nameof(IsFilterEmpty));
        NotifyListCounts();
    }

    /// <summary>搜索框有内容时显示清空按钮。</summary>
    public bool HasModelFilter => !string.IsNullOrWhiteSpace(ModelFilter);

    /// <summary>至少两款配方才有对比意义。</summary>
    public bool CanCompareRecipes => Models.Count > 1;

    /// <summary>
    /// 有配方但当前关键字一个都没命中。与 <see cref="HasModels"/> 分开：
    /// 前者决定「整张表为空」的大空态，后者决定「筛选无结果」的轻提示，
    /// 两者混用会出现「有数据却显示空白列表」的无反馈状态。
    /// </summary>
    public bool IsFilterEmpty => HasModels && ModelView.IsEmpty;

    [RelayCommand]
    private void ClearModelFilter() => ModelFilter = string.Empty;

    [ObservableProperty] private VacuumModelSetting? _selectedModelRow;
    partial void OnSelectedModelRowChanged(VacuumModelSetting? value)
    {
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        OnPropertyChanged(nameof(IsSelectedModelActive));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
    }

    [ObservableProperty] private string _activeModelName = string.Empty;
    partial void OnActiveModelNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        OnPropertyChanged(nameof(IsSelectedModelActive));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
        // 「生产中置顶」排序依赖 ActiveModelName，切换生产机种后要重排。
        ApplyRecipeSort();
        NotifyListCounts();
    }

    [ObservableProperty] private string _editingModelName = string.Empty;
    partial void OnEditingModelNameChanged(string value)
    {
        OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));
        NotifyRecipeNameHints();
    }

    /// <summary>单机模式无角色权限限制，配方始终可编辑（保留属性以兼容只读态 UI 与测试）。</summary>
    [ObservableProperty] private bool _canEditModels = true;

    public bool IsSelectedModelActive =>
        SelectedModelRow != null
        && string.Equals(SelectedModelRow.ModelName, ActiveModelName, StringComparison.OrdinalIgnoreCase);

    public bool CanActivateSelectedModel =>
        SelectedModelRow != null
        && !IsDirty
        && !IsSelectedModelActive;

    /// <summary>
    /// 「选用」当前为什么不可用；可用时为空串。
    /// 按钮被禁用时 tooltip 必须说清原因，否则现场只会看到按钮灰着、不知道该先做什么。
    /// </summary>
    public string ActivateBlockedReason
    {
        get
        {
            if (SelectedModelRow == null)
                return Loc.T("TipActivateNoSelection", "Select a recipe in the list first.");
            if (IsDirty)
                return Loc.T(
                    "MsgSaveRecipeBeforeActivate",
                    "Save or discard the recipe edits before activating it.");
            if (IsSelectedModelActive)
                return Loc.T("TipActivateAlreadyActive", "This recipe is already the active production recipe.");
            return string.Empty;
        }
    }

    /// <summary>「选用」按钮的提示：可用时给常规说明，不可用时直接说原因。</summary>
    public string ActivateToolTipDetail =>
        string.IsNullOrEmpty(ActivateBlockedReason)
            ? Loc.T("TipModelSelectDetail", "Activate the selected recipe for production.")
            : ActivateBlockedReason;

    public bool WillOverwriteAnotherRecipe
    {
        get
        {
            string targetName = ModelName.Trim();
            return !string.IsNullOrWhiteSpace(targetName)
                   && Models.Any(x =>
                       string.Equals(x.ModelName, targetName, StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(x.ModelName, EditingModelName, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>当前改的是一个已存在的配方（而不是空白新建）。</summary>
    public bool IsEditingSavedRecipe => !string.IsNullOrWhiteSpace(EditingModelName);

    /// <summary>名称被改动：保存动作实际是「另存为新配方」，不是重命名。</summary>
    public bool IsRenamingWhileSaving =>
        IsEditingSavedRecipe
        && !string.IsNullOrWhiteSpace(ModelName)
        && !string.Equals(ModelName.Trim(), EditingModelName, StringComparison.OrdinalIgnoreCase);

    /// <summary>新名字不存在：保存会新建一条，原配方保持不变。</summary>
    public bool ShowSaveAsNewRecipeHint => IsRenamingWhileSaving && !WillOverwriteAnotherRecipe;

    /// <summary>新名字已存在：保存前会二次确认覆盖。</summary>
    public bool ShowOverwriteRecipeHint => IsRenamingWhileSaving && WillOverwriteAnotherRecipe;

    public string SaveAsNewRecipeHintText => Loc.F(
        "MsgSaveAsNewRecipeHint",
        "Saving will create a new recipe '{0}'; '{1}' stays unchanged.",
        ModelName.Trim(),
        EditingModelName);

    public string OverwriteRecipeHintText => Loc.F(
        "MsgSaveOverwriteExistingHint",
        "Recipe '{0}' already exists. Saving will ask before overwriting.",
        ModelName.Trim());

    private void NotifyRecipeNameHints()
    {
        OnPropertyChanged(nameof(CanViewRecipeHistory));
        OnPropertyChanged(nameof(CanUseReferenceData));
        OnPropertyChanged(nameof(IsEditingSavedRecipe));
        OnPropertyChanged(nameof(IsRenamingWhileSaving));
        OnPropertyChanged(nameof(ShowSaveAsNewRecipeHint));
        OnPropertyChanged(nameof(ShowOverwriteRecipeHint));
        OnPropertyChanged(nameof(SaveAsNewRecipeHintText));
        OnPropertyChanged(nameof(OverwriteRecipeHintText));
    }

    // 表单编辑字段
    [ObservableProperty] private string _modelName = string.Empty;
    partial void OnModelNameChanged(string value)
    {
        OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));
        NotifyRecipeNameHints();
    }
    [ObservableProperty] private int _lineNum = 1;

    // 报表参数（机型级）：随配方保存，测试时冻结到测试记录并显示在报告中。
    [ObservableProperty] private string _motorModel = string.Empty;
    [ObservableProperty] private string _productName = string.Empty;
    [ObservableProperty] private string _productModel = string.Empty;

    [ObservableProperty] private double _openPowerLo;
    [ObservableProperty] private double _openPowerHi;
    [ObservableProperty] private double _p2Lo;
    [ObservableProperty] private double _p2Hi;
    [ObservableProperty] private double _p3Lo;
    [ObservableProperty] private double _p3Hi;
    [ObservableProperty] private double _pHosize;
    [ObservableProperty] private double _pHosize2;
    [ObservableProperty] private double _pHosize3;
    [ObservableProperty] private double _openCurLo;
    [ObservableProperty] private double _openCurHi;
    [ObservableProperty] private double _openHosize;
    /// <summary>孔板厚度（mm）：国标/欧标 B 法风量系数使用，默认 2.0 mm；随配方保存。</summary>
    [ObservableProperty] private double _orificePlateThicknessMm = AirParaCalculator.DefaultOrificePlateThicknessMm;
    [ObservableProperty] private int _ngTime = 2;

    [ObservableProperty] private double _qLo;
    [ObservableProperty] private double _qHi;
    [ObservableProperty] private double _efficLo;
    [ObservableProperty] private double _efficHi;
    [ObservableProperty] private double _rotateVol;
    [ObservableProperty] private double _vacuumLo;
    [ObservableProperty] private double _vacuumHi;

    [ObservableProperty] private int _qTime;
    [ObservableProperty] private int _etaTime;
    [ObservableProperty] private int _etaTime2;
    [ObservableProperty] private int _etaTime3;
    [ObservableProperty] private int _vacTime;

    // 连续稳定采样（自适应稳定）：气缸动作后立即连续采样，稳定即停并取最后 5 拍作为正式样本；
    // 始终不稳定则采到设定上限时间后取最后 5 拍。默认关闭、按步骤勾选启用，标准要求固定时长的步骤请勿勾选。
    [ObservableProperty] private bool _adaptiveStabilityEnabled;
    [ObservableProperty] private string _adaptiveStabilitySteps = string.Empty;
    [ObservableProperty] private int _adaptiveMinWaitMs = 1000;
    [ObservableProperty] private int _adaptiveMaxWaitMs = 10000;
    [ObservableProperty] private int _adaptiveWindowSize = 10;
    [ObservableProperty] private int _adaptiveStableWindows = 3;
    [ObservableProperty] private double _adaptivePowerFluctuationPct = 1.0;
    [ObservableProperty] private double _adaptiveVacuumFluctuationPct = 0.5;
    [ObservableProperty] private int _adaptiveSamplingIntervalMs = 150;

    partial void OnAdaptiveStabilityStepsChanged(string value) => NotifyAdaptiveStepSelections();

    private void NotifyAdaptiveStepSelections()
    {
        OnPropertyChanged(nameof(IsAdaptiveStepOpen));
        OnPropertyChanged(nameof(IsAdaptiveStepEta1));
        OnPropertyChanged(nameof(IsAdaptiveStepEta2));
        OnPropertyChanged(nameof(IsAdaptiveStepEta3));
        OnPropertyChanged(nameof(IsAdaptiveStepVac));
    }

    /// <summary>允许步骤勾选：空串沿用引擎「全部允许」语义，None 表示全部不启用，其余为逗号分隔步骤。</summary>
    private bool IsAdaptiveStepSelected(string step)
    {
        if (string.IsNullOrWhiteSpace(AdaptiveStabilitySteps)) return true;
        if (TestSteps.IsNone(AdaptiveStabilitySteps)) return false;
        return TestSteps.ParseItems(AdaptiveStabilitySteps).Contains(step, StringComparer.OrdinalIgnoreCase);
    }

    private void SetAdaptiveStepSelected(string step, bool selected)
    {
        var current = TestSteps.All.Where(IsAdaptiveStepSelected).ToList();
        bool contains = current.Contains(step, StringComparer.OrdinalIgnoreCase);
        if (selected && !contains) current.Add(step);
        else if (!selected && contains) current.RemoveAll(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));
        var ordered = TestSteps.All.Where(x => current.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        // 全部取消时明确写 None，避免空串被引擎解释成「全部启用」。
        AdaptiveStabilitySteps = ordered.Count == 0 ? TestSteps.None : string.Join(',', ordered);
    }

    public bool IsAdaptiveStepOpen
    {
        get => IsAdaptiveStepSelected(TestSteps.Open);
        set => SetAdaptiveStepSelected(TestSteps.Open, value);
    }

    public bool IsAdaptiveStepEta1
    {
        get => IsAdaptiveStepSelected(TestSteps.Eta1);
        set => SetAdaptiveStepSelected(TestSteps.Eta1, value);
    }

    public bool IsAdaptiveStepEta2
    {
        get => IsAdaptiveStepSelected(TestSteps.Eta2);
        set => SetAdaptiveStepSelected(TestSteps.Eta2, value);
    }

    public bool IsAdaptiveStepEta3
    {
        get => IsAdaptiveStepSelected(TestSteps.Eta3);
        set => SetAdaptiveStepSelected(TestSteps.Eta3, value);
    }

    public bool IsAdaptiveStepVac
    {
        get => IsAdaptiveStepSelected(TestSteps.Vac);
        set => SetAdaptiveStepSelected(TestSteps.Vac, value);
    }

    [ObservableProperty] private bool _useBarcode;
    // 启动/复位判据（随机型配置，抑制短时电流尖峰并适配不同功率产品）
    [ObservableProperty] private double _powerOffResetCurrentA = 0.05;
    [ObservableProperty] private int _startCurrentHoldMs = 250;
    [ObservableProperty] private string _barcodePattern = string.Empty;
    [ObservableProperty] private bool _barcodeMatchEnabled;
    [ObservableProperty] private string _barcodeMatchText = string.Empty;
    [ObservableProperty] private bool _enableOpenTest;
    [ObservableProperty] private bool _enableEta1Test;
    [ObservableProperty] private bool _enableEta2Test;
    [ObservableProperty] private bool _enableEta3Test;
    [ObservableProperty] private bool _enableVacTest;

    public int EstimatedTestDurationSeconds =>
        (EnableOpenTest ? Math.Max(0, QTime) : 0)
        + (EnableEta1Test ? Math.Max(0, EtaTime) : 0)
        + (EnableEta2Test ? Math.Max(0, EtaTime2) : 0)
        + (EnableEta3Test ? Math.Max(0, EtaTime3) : 0)
        + (EnableVacTest ? Math.Max(0, VacTime) : 0);

    public string EstimatedTestDurationText =>
        Loc.F("ModelEstimatedDuration", "Est. cycle time: {0}s", EstimatedTestDurationSeconds);

    /// <summary>步骤卡标题旁的规模摘要：总步数 / 启用步数 / 参与判定项数。</summary>
    public string StepScaleText => Loc.F(
        "ModelStepScale",
        "{0} steps · {1} enabled · {2} judged",
        StepRows.Count,
        StepRows.Count(r => r.IsEnabled),
        StepRows.Sum(r => r.JudgeCount));

    /// <summary>
    /// 步骤卡标题旁的一行摘要：启用步数 / 判定项 / 预计节拍。
    /// 原来「规模摘要 + 预计耗时 + 预演摘要」三处重复，合并成这一处。
    /// </summary>
    public string StepSummaryText => Loc.F(
        "ModelStepSummary",
        "Enabled {0}/{1} steps · {2} judged · est. {3} s",
        StepRows.Count(r => r.IsEnabled),
        StepRows.Count,
        StepRows.Sum(r => r.JudgeCount),
        EstimatedTestDurationSeconds);

    // ── 风量单位：L/s、m³/min、CFM（美标）──────────────────────────────
    [ObservableProperty] private FlowUnit _flowUnit = FlowUnit.LiterPerSecond;

    /// <summary>L/s 单选绑定开关；CFM 通过 <see cref="UnitIsCfm"/> 或 FlowUnit 设置。</summary>
    public bool UnitIsLiterPerSec
    {
        get => FlowUnit == FlowUnit.LiterPerSecond;
        set => FlowUnit = value ? FlowUnit.LiterPerSecond : FlowUnit.CubicMeterPerMinute;
    }

    public bool UnitIsM3PerMin
    {
        get => FlowUnit == FlowUnit.CubicMeterPerMinute;
        set
        {
            if (value) FlowUnit = FlowUnit.CubicMeterPerMinute;
        }
    }

    public bool UnitIsCfm
    {
        get => FlowUnit == FlowUnit.Cfm;
        set
        {
            if (value) FlowUnit = FlowUnit.Cfm;
        }
    }

    public string FlowUnitLabel => FlowUnitConverter.Label(FlowUnit);

    /// <summary>
    /// 限值表「风量」列头：名称 + 配方当前单位。
    /// 单位随配方在 L/s、m³/min、CFM 之间切换，列头必须跟着变——
    /// 引擎按配方单位换算风量后再比 QLo/QHi，列头若固定写 L/s，现场按错误量级填限值会直接误判。
    /// </summary>
    public string FlowColumnHeader => $"{Loc.T("LblFlowCol", "Air flow")} ({FlowUnitLabel})";

    partial void OnFlowUnitChanged(FlowUnit value)
    {
        OnPropertyChanged(nameof(UnitIsLiterPerSec));
        OnPropertyChanged(nameof(UnitIsM3PerMin));
        OnPropertyChanged(nameof(UnitIsCfm));
        OnPropertyChanged(nameof(FlowUnitLabel));
        OnPropertyChanged(nameof(FlowColumnHeader));
        OnPropertyChanged(nameof(FlowUnitConversionHintText));
        OnPropertyChanged(nameof(CaliberSummaryText));
        EvaluateFlowUnitConversion();

        // 矩阵里风量行的单位要跟着配方单位走。
        BuildStepMatrix();
    }

    // ── 测试箱型（旧程序口径）：IEC62885-2（B 箱）/ ASTM F558（A 箱）──────────
    /// <summary>箱型下拉索引：0 = IEC62885-2（B 箱 / BoxB），1 = ASTM F558（A 箱 / BoxA）。</summary>
    [ObservableProperty] private int _boxTypeIndex;

    public TestBox SelectedTestBox => (TestBox)Math.Clamp(BoxTypeIndex, 0, 1);

    partial void OnBoxTypeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedTestBox));
        if (_isLoading || _applyingModel) return;
        // 旧程序按箱型切换标准口径：A 箱 = ASTM F558（CFM / inH2O / 60 Hz），B 箱 = IEC62885-2（L/s / kPa / 50 Hz）。
        // 用户之后仍可手动调整适用标准；载入/应用配方时保持已保存组合不被覆盖。
        StandardIndex = SelectedTestBox == TestBox.A ? (int)TestStandard.US : (int)TestStandard.EU;
    }

    // ── 适用标准 / 试验电源参数（v3.5）────────────────────────────────
    /// <summary>适用标准下拉索引：0 = 国标 CN，1 = 欧标 EU，2 = 美标 US。</summary>
    [ObservableProperty] private int _standardIndex;

    public TestStandard Standard => (TestStandard)Math.Clamp(StandardIndex, 0, 2);

    public string StandardMethodText => TestStandardCatalog.Get(Standard).MethodName;

    public string VacuumUnitLabel => TestStandardCatalog.VacuumUnitLabel(Standard);

    /// <summary>适用标准简称（下拉显示用；完整标准号在选中项下方由 StandardMethodText 显示）。</summary>
    public string StandardShortName => Standard switch
    {
        TestStandard.EU => Loc.T("StdShortEU", "Europe (EN)"),
        TestStandard.US => Loc.T("StdShortUS", "US (ASTM)"),
        _ => Loc.T("StdShortCN", "China (GB)")
    };

    /// <summary>口径卡头徽标：适用标准简称 + 当前风量单位，随标准/单位切换实时更新。</summary>
    public string CaliberSummaryText => $"{StandardShortName} · {FlowUnitLabel}";

    partial void OnStandardIndexChanged(int value)
    {
        OnPropertyChanged(nameof(Standard));
        OnPropertyChanged(nameof(StandardMethodText));
        OnPropertyChanged(nameof(VacuumUnitLabel));
        OnPropertyChanged(nameof(StandardShortName));
        OnPropertyChanged(nameof(CaliberSummaryText));

        // 用户切换标准时自动带出该标准的默认试验条件；载入配方时静默，避免覆盖已保存值。
        if (_isLoading || _applyingModel) return;
        var info = TestStandardCatalog.Get(Standard);
        // 切换标准即回到该标准的默认试验条件：清空额定电压范围，避免旧范围继续推导出别的试验电压
        RatedVoltageMin = 0;
        RatedVoltageMax = 0;
        RotateVol = info.DefaultVoltage;
        RatedFrequencyHz = info.DefaultFrequencyHz;
        FlowUnit = info.DefaultFlowUnit;
        BuildStepMatrix();
        RefreshSupplyPlanDisplay();
    }

    /// <summary>交流试验频率只允许 50 Hz / 60 Hz 二选一。</summary>
    public static double[] FrequencyOptions { get; } = [50, 60];

    /// <summary>把历史配方里可能出现的任意频率收敛到 50/60，否则下拉会显示空白并可能把空值写回配方。</summary>
    private static double NormalizeFrequency(double hz)
        => double.IsFinite(hz) && hz >= 55 ? 60 : 50;

    [ObservableProperty] private double _ratedFrequencyHz = 50;
    [ObservableProperty] private double _voltageTolerancePct = 1.0;

    /// <summary>配方输出电流上限（A）；默认取当前生效供电类型的设备最大电流（交流 30 A / 直流 20 A）。</summary>
    [ObservableProperty] private double _currentLimitA = SupplyTypeRules.AcCurrentLimitA;

    partial void OnRatedFrequencyHzChanged(double value)
    {
        if (_isLoading || _applyingModel) return;
        RefreshSupplyPlanDisplay();
    }

    partial void OnCurrentLimitAChanged(double value)
    {
        if (_isLoading || _applyingModel) return;
        RefreshSupplyPlanDisplay();
    }

    private PowerSupplyType _lastEffectiveSupplyType = PowerSupplyType.Ac;

    /// <summary>按当前表单字段解析生效供电类型（电池产品恒为直流）。</summary>
    private PowerSupplyType EffectiveSupplyTypeFromFields => SupplyTypeRules.EffectiveSupplyType(
        IsBatteryProduct, PowerSupplyTypeIndex == 1 ? PowerSupplyType.Dc : PowerSupplyType.Ac);

    /// <summary>生效供电类型是否为交流（电池产品恒为直流）：决定频率字段是否显示。</summary>
    public bool IsAcSupply => EffectiveSupplyTypeFromFields == PowerSupplyType.Ac;

    // ── 环境数据要求（v3.7）────────────────────────────────────────────
    /// <summary>环境要求下拉索引：0 = 允许默认值，1 = 必须实测，2 = 必须实测且在范围内。</summary>
    [ObservableProperty] private int _environmentRequirementIndex = 2;
    [ObservableProperty] private double _envTempMinC = 21;
    [ObservableProperty] private double _envTempMaxC = 25;
    [ObservableProperty] private double _envHumidityMinRh = 45;
    [ObservableProperty] private double _envHumidityMaxRh = 55;
    [ObservableProperty] private double _envPressureMinKpa = 86;
    [ObservableProperty] private double _envPressureMaxKpa = 106;

    /// <summary>仅测量模式（v3.8）：只采集数据，不判 OK/NG，终态显示“仅测量”。</summary>
    [ObservableProperty] private bool _measurementOnlyMode;

    public EnvironmentRequirement EnvironmentRequirementValue
        => (EnvironmentRequirement)Math.Clamp(EnvironmentRequirementIndex, 0, 2);

    /// <summary>温度/湿度/气压允许范围只对「必须实测且在范围内」生效；其余模式置灰并标注说明。</summary>
    public bool IsEnvRangeEnabled => EnvironmentRequirementValue == EnvironmentRequirement.RequireInRange;

    partial void OnEnvironmentRequirementIndexChanged(int value)
    {
        OnPropertyChanged(nameof(EnvironmentRequirementValue));
        OnPropertyChanged(nameof(IsEnvRangeEnabled));
        if (_isLoading || _applyingModel) return;
        // 离开「范围内」模式时范围输入会置灰；若此前填了非法范围（会阻断保存且用户改不了），
        // 自动恢复默认范围，避免出现「校验拦着但输入框不可编辑」的死角。
        if (!IsEnvRangeEnabled && !IsEnvRangeValid())
            ResetEnvRangeToDefaults();
    }

    private bool IsEnvRangeValid()
        => double.IsFinite(EnvTempMinC) && double.IsFinite(EnvTempMaxC) && EnvTempMinC < EnvTempMaxC
           && double.IsFinite(EnvHumidityMinRh) && double.IsFinite(EnvHumidityMaxRh)
           && EnvHumidityMinRh >= 0 && EnvHumidityMaxRh <= 100 && EnvHumidityMinRh < EnvHumidityMaxRh
           && double.IsFinite(EnvPressureMinKpa) && double.IsFinite(EnvPressureMaxKpa)
           && EnvPressureMinKpa > 0 && EnvPressureMaxKpa <= 200 && EnvPressureMinKpa < EnvPressureMaxKpa;

    private void ResetEnvRangeToDefaults()
    {
        var defaults = EnvironmentRange.Default;
        EnvTempMinC = defaults.TemperatureMinC;
        EnvTempMaxC = defaults.TemperatureMaxC;
        EnvHumidityMinRh = defaults.HumidityMinRh;
        EnvHumidityMaxRh = defaults.HumidityMaxRh;
        EnvPressureMinKpa = defaults.PressureMinKpa;
        EnvPressureMaxKpa = defaults.PressureMaxKpa;
    }

    // ── 电池产品 / 额定电压范围（v3.6）──────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAcSupply))]
    private bool _isBatteryProduct;
    [ObservableProperty] private double _ratedVoltageMin;
    [ObservableProperty] private double _ratedVoltageMax;

    partial void OnIsBatteryProductChanged(bool value)
    {
        if (_isLoading || _applyingModel) return;
        // 电池产品按直流/满电口径测试：勾选后供电类型切到直流
        if (value) PowerSupplyTypeIndex = 1;
        SyncCurrentLimitDefaultOnSupplyTypeChange();
        RefreshSupplyPlanDisplay();
    }

    partial void OnPowerSupplyTypeIndexChanged(int value)
    {
        if (_isLoading || _applyingModel) return;
        SyncCurrentLimitDefaultOnSupplyTypeChange();
        RefreshSupplyPlanDisplay();
    }

    /// <summary>
    /// 切换交直流时，若限流仍是上一路设备的默认最大值（或空值），自动跟随新设备最大值；
    /// 用户手工改过的限流保持不变（若超过新设备最大值由校验提示）。
    /// </summary>
    private void SyncCurrentLimitDefaultOnSupplyTypeChange()
    {
        var effective = EffectiveSupplyTypeFromFields;
        if (effective == _lastEffectiveSupplyType) return;

        double oldMax = SupplyTypeRules.DefaultCurrentLimitA(_lastEffectiveSupplyType);
        double newMax = SupplyTypeRules.DefaultCurrentLimitA(effective);
        if (!double.IsFinite(CurrentLimitA) || CurrentLimitA <= 0 || Math.Abs(CurrentLimitA - oldMax) < 1e-9)
            CurrentLimitA = newMax;
        _lastEffectiveSupplyType = effective;
    }

    /// <summary>
    /// 当前表单对应的实际输出摘要（供主界面/诊断/测试与审计同源比对）。
    /// 界面「实际输出」条改用结构化字段 <see cref="SupplyPlanDeviceText"/>/<see cref="SupplyPlanVoltageText"/>，
    /// 不再整句复述字段。电池产品即使原始字段写着交流，实际也走直流电源。
    /// </summary>
    public string SupplyPlanText { get; private set; } = string.Empty;

    /// <summary>实际使用的供电设备文案（HEC-1110（交流）/ PSU（直流）），作为「实际输出」条的设备芯片。</summary>
    public string SupplyPlanDeviceText { get; private set; } = string.Empty;

    /// <summary>实际输出主值：交流为全局试验电压；直流为 PSU 设定值（试验电压 + 直流补偿）。</summary>
    public string SupplyPlanVoltageText { get; private set; } = string.Empty;

    /// <summary>实际输出补充说明（全局共用 / 补偿拆分），拼在主值后面；空串表示无。</summary>
    public string SupplyPlanVoltageDetailText { get; private set; } = string.Empty;

    /// <summary>供电方式与电池产品标记冲突时为 true；冲突文案单独用警告条展示。</summary>
    public bool HasSupplyPlanConflict { get; private set; }

    /// <summary>冲突说明；无冲突时为空串。</summary>
    public string SupplyPlanConflictText { get; private set; } = string.Empty;

    /// <summary>当前生效供电类型对应的输出限流上限（交流 30 A / 直流 20 A）。</summary>
    public double CurrentLimitMaxA => SupplyTypeRules.DefaultCurrentLimitA(EffectiveSupplyTypeFromFields);

    /// <summary>输出限流上限提示（随供电方式联动，贴在输入框下方）。</summary>
    public string CurrentLimitMaxText => Loc.F("LblCurrentLimitMax", "Max {0:0.#} A", CurrentLimitMaxA);

    /// <summary>一键修正供电冲突：电池产品固定走直流，把配方的供电方式切到直流。</summary>
    [RelayCommand]
    private void FixSupplyConflict()
    {
        if (!HasSupplyPlanConflict) return;
        PowerSupplyTypeIndex = 1;
    }

    /// <summary>
    /// 按表单当前值解析供电方案（配方级校验用，忽略硬件在线状态）。
    /// </summary>
    public SupplyPlan CurrentSupplyPlan()
    {
        var model = BuildModelFromFields();
        return SupplyPlanResolver.Default.ResolveSupplyPlan(model, HardwareAvailability.RecipeOnly, _runtimeTestVoltage);
    }

    /// <summary>刷新「实际输出」摘要：设备 + 电压/频率/输出电流，冲突说明单独暴露。</summary>
    private void RefreshSupplyPlanDisplay()
    {
        var plan = CurrentSupplyPlan();

        string device = plan.Device switch
        {
            SupplyDeviceKind.AcPowerSource => Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)"),
            SupplyDeviceKind.DcPowerSupply => Loc.T("SupplyPlanDeviceDc", "PSU (DC)"),
            _ => string.Empty
        };

        string text;
        string voltageText;
        string voltageDetail;
        if (plan.SupplyType == PowerSupplyType.Ac)
        {
            text = Loc.F(
                "RecipeSupplyOutputAc",
                "Output: {0} · {1:0.##} V · {2:0.##} Hz · output current {3:0.##} A",
                device, plan.TestVoltage, plan.RatedFrequencyHz, plan.CurrentLimitA);
            // 交流：主值就是全局试验电压，补充说明标出「全局共用」，修改入口在右侧按钮。
            voltageText = Loc.F(
                "RecipeSupplyVoltageAc",
                "Test voltage {0:0.##} V",
                plan.TestVoltage);
            voltageDetail = " · " + Loc.T("LblGlobalShared", "Global");
        }
        else
        {
            // 与供电控制器同源：PSU 实际设定 = 试验电压 + 直流补偿，按配置小数位截断。
            double dcSetpoint = SupplyController.ComputeDcOutputVoltage(
                plan.TestVoltage,
                new AppRuntimeSettings
                {
                    DcVoltageCompensation = _runtimeDcCompensation,
                    DcVoltageDecimalPlaces = _runtimeDcDecimalPlaces
                });

            text = Math.Abs(_runtimeDcCompensation) > 1e-9
                ? Loc.F(
                    "RecipeSupplyOutputDcCompensated",
                    "Output: {0} · {1:0.###} V (test voltage {2:0.##} V + compensation {3:0.###} V) · output current {4:0.##} A",
                    device, dcSetpoint, plan.TestVoltage, _runtimeDcCompensation, plan.CurrentLimitA)
                : Loc.F(
                    "RecipeSupplyOutputDc",
                    "Output: {0} · {1:0.##} V · output current {2:0.##} A",
                    device, plan.TestVoltage, plan.CurrentLimitA);

            // 直流：主值是 PSU 派生设定值（试验电压 + 补偿），输入过的电压/补偿放到补充说明里。
            voltageText = Loc.F(
                "RecipeSupplyVoltageDcSetpoint",
                "PSU setpoint {0:0.###} V",
                dcSetpoint);
            voltageDetail = Math.Abs(_runtimeDcCompensation) > 1e-9
                ? " · " + Loc.F(
                    "RecipeSupplyVoltageDcCompDetail",
                    "Test voltage {0:0.##} V (global) + compensation {1:0.###} V",
                    plan.TestVoltage, _runtimeDcCompensation)
                : " · " + Loc.F(
                    "RecipeSupplyVoltageGlobal",
                    "Test voltage {0:0.##} V (global)",
                    plan.TestVoltage);
        }

        HasSupplyPlanConflict = plan.HasConfigurationConflict;
        SupplyPlanConflictText = HasSupplyPlanConflict
            ? Loc.F(
                "SupplyPlanConflictDetail",
                "The recipe supply mode ({0}) conflicts with the battery-product flag; testing runs on the DC supply.",
                plan.ConfiguredSupplyType == PowerSupplyType.Ac ? "AC" : "DC")
            : string.Empty;

        SupplyPlanText = text;
        SupplyPlanDeviceText = device;
        SupplyPlanVoltageText = voltageText;
        SupplyPlanVoltageDetailText = voltageDetail;
        OnPropertyChanged(nameof(SupplyPlanText));
        OnPropertyChanged(nameof(SupplyPlanDeviceText));
        OnPropertyChanged(nameof(SupplyPlanVoltageText));
        OnPropertyChanged(nameof(SupplyPlanVoltageDetailText));
        OnPropertyChanged(nameof(HasSupplyPlanConflict));
        OnPropertyChanged(nameof(SupplyPlanConflictText));
        OnPropertyChanged(nameof(CurrentLimitMaxA));
        OnPropertyChanged(nameof(CurrentLimitMaxText));
    }

    partial void OnRatedVoltageMinChanged(double value) => SyncTestVoltageFromRangeFields();

    partial void OnRatedVoltageMaxChanged(double value) => SyncTestVoltageFromRangeFields();

    private bool TryGetVoltageRange(out double min, out double max)
    {
        min = RatedVoltageMin;
        max = RatedVoltageMax;
        return double.IsFinite(min) && double.IsFinite(max) && min > 0 && max >= min;
    }

    /// <summary>额定电压范围变化时自动取中值作为试验电压（如 220–240 V → 230 V）。</summary>
    private void SyncTestVoltageFromRangeFields()
    {
        if (_isLoading || _applyingModel) return;
        if (TryGetVoltageRange(out double min, out double max))
            RotateVol = Math.Round((min + max) / 2.0, 4, MidpointRounding.AwayFromZero);
    }

    private double EffectiveTestVoltageFromFields()
        => TryGetVoltageRange(out double min, out double max)
            ? Math.Round((min + max) / 2.0, 4, MidpointRounding.AwayFromZero)
            : RotateVol;

    // ── 测试口径（随配方）──────────────────────────────────────────────
    // 不参与判限，但直接改变算出来的 Q / 功率 / 电流 / 真空值，
    // 因此与限值一样属于「机型参数」，而不是工位设置。

    /// <summary>
    /// 产品供电类型下拉索引：0 = 交流供电，1 = 直流供电。
    /// 测试时按此启动对应的程控电源（交流 PA63000 / 直流 PSU）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAcSupply))]
    private int _powerSupplyTypeIndex;

    // 旧版电压口径：标定系数统一为一套，不再提供每机型的 Amend3a/Amend3b 选档下拉。

    /// <summary>
    /// 分步限值表：一行一个测试步骤，六组上下限随行独立（v3）。
    /// 这是界面上的唯一真源，保存时由 <see cref="BuildModelFromFields"/> 落成 StepLimits，
    /// 同时把对应步骤的值回填到旧的整机字段上（供报告、旧配置包等仍按整机读的链路使用）。
    /// </summary>
    public ObservableCollection<ModelStepRow> StepRows { get; } = new();

    /// <summary>
    /// 流程条的一行文字：`1. 效率1 → 2. 全开 → …`，停用的步骤加方括号。
    /// 界面上走可视化芯片（<see cref="StepRows"/>），这个纯文本只给测试与日志用。
    /// </summary>
    public string FlowOrderText
    {
        get
        {
            var parts = StepRows.Select(r =>
            {
                var label = string.IsNullOrWhiteSpace(r.Label) ? r.Step : r.Label;
                return r.IsEnabled ? $"{r.OrderNo}. {label}" : $"{r.OrderNo}. [{label}]";
            });
            return string.Join(" -> ", parts);
        }
    }

    /// <summary>顺序被改过（与默认顺序不同）时显示「已自定义」提示与「恢复默认」。</summary>
    public bool HasCustomStepOrder => !string.IsNullOrEmpty(BuildStepOrder());

    // ── 预演执行计划（调试用，不碰硬件）───────────────────────────────

    /// <summary>真正会执行的步骤清单，按执行先后编号；停用的步骤不在这里。</summary>
    public ObservableCollection<StepPlanRow> PlanSteps { get; } = new();

    [ObservableProperty] private bool _showPlanPreview;
    [ObservableProperty] private string _activeSectionKey = SectionKeys.ModelBasic;
    [ObservableProperty] private bool _showScrollToTop;
    [ObservableProperty] private bool _isBasicAdvancedExpanded;
    [ObservableProperty] private string _planSummaryText = string.Empty;

    [RelayCommand]
    private void ToggleBasicAdvanced() => IsBasicAdvancedExpanded = !IsBasicAdvancedExpanded;

    public string BasicAdvancedToggleText => IsBasicAdvancedExpanded
        ? Loc.T("BtnCollapseBasicAdvanced", "Collapse advanced")
        : Loc.T("BtnExpandBasicAdvanced", "Advanced");

    partial void OnIsBasicAdvancedExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(BasicAdvancedToggleText));
        OnPropertyChanged(nameof(ShowBasicAdvancedSummary));
    }

    /// <summary>高级参数里是否有非默认项（电池产品 / 仅测量 / 环境要求 / 启动判据 / 条码正则）。</summary>
    public bool HasBasicAdvancedCustom => BuildBasicAdvancedSummaryItems().Count > 0;

    /// <summary>折叠态才显示摘要条：展开后各字段已直接可见，不再重复占一行。</summary>
    public bool ShowBasicAdvancedSummary => HasBasicAdvancedCustom && !IsBasicAdvancedExpanded;

    /// <summary>折叠态摘要条文案：「高级参数已设 N 项：…」，避免非默认项被折叠藏起来。</summary>
    public string BasicAdvancedSummaryText
    {
        get
        {
            var items = BuildBasicAdvancedSummaryItems();
            return items.Count == 0
                ? string.Empty
                : Loc.F("BasicAdvancedSummary", "Advanced set ({0}): {1}", items.Count, string.Join(" · ", items));
        }
    }

    private List<string> BuildBasicAdvancedSummaryItems()
    {
        var items = new List<string>();
        if (IsBatteryProduct)
            items.Add(Loc.T("LblBatteryProduct", "Battery product"));
        if (MeasurementOnlyMode)
            items.Add(Loc.T("BasicAdvancedItemMeasurementOnly", "Measurement only"));
        if (EnvironmentRequirementValue == EnvironmentRequirement.RequireMeasured)
            items.Add(Loc.T("BasicAdvancedItemEnvMeasured", "Environment: measured"));
        else if (EnvironmentRequirementValue == EnvironmentRequirement.RequireInRange)
            items.Add(Loc.T("BasicAdvancedItemEnvInRange", "Environment: within range"));
        if (Math.Abs(PowerOffResetCurrentA - 0.05) > 1e-9 || StartCurrentHoldMs != 250)
            items.Add(Loc.T("BasicAdvancedItemStartGuard", "Start guard changed"));
        if (!string.IsNullOrWhiteSpace(BarcodePattern))
            items.Add(Loc.T("BasicAdvancedItemBarcodePattern", "Barcode regex"));
        if (AdaptiveStabilityEnabled)
            items.Add(Loc.T("BasicAdvancedItemAdaptive", "Continuous stable sampling"));
        return items;
    }

    private void NotifyBasicAdvancedSummary()
    {
        OnPropertyChanged(nameof(HasBasicAdvancedCustom));
        OnPropertyChanged(nameof(BasicAdvancedSummaryText));
        OnPropertyChanged(nameof(ShowBasicAdvancedSummary));
    }
    [ObservableProperty] private string _planSkippedText = string.Empty;
    [ObservableProperty] private bool _hasSkippedSteps;

    public string PlanToggleText => ShowPlanPreview
        ? Loc.T("BtnHidePlan", "Hide dry-run")
        : Loc.T("BtnPreviewPlan", "Dry-run plan");

    partial void OnShowPlanPreviewChanged(bool value) => OnPropertyChanged(nameof(PlanToggleText));

    [ObservableProperty] private bool _legacyDivideMaxHBy3 = true;
    /// <summary>多孔全曲线最大值取实测最大记录（老程序 UseMaxRecord）。</summary>
    [ObservableProperty] private bool _useMaxRecord;

    // 报告与标签（随配方保存）
    [ObservableProperty] private double _labelWidthMm = 60;
    [ObservableProperty] private double _labelHeightMm = 40;
    [ObservableProperty] private bool _autoPrintLabel;

    [ObservableProperty] private string _statusNotice = string.Empty;

    private bool _isLoading;
    private bool _applyingModel;
    private bool _syncingFlatFromRows;

    /// <summary>运行设置里的全局试验电压（旧版 RATEVOLTAGE）；配方页只读展示，实际试验用它。</summary>
    private double _runtimeTestVoltage = 220;

    /// <summary>全局直流补偿与小数位：配方页「实际输出」摘要按与供电控制器相同的规则显示 PSU 设定值。</summary>
    private double _runtimeDcCompensation;
    private int _runtimeDcDecimalPlaces = 3;

    /// <summary>配方页只读展示的全局试验电压（在系统设置 → 电压设置里修改）。</summary>
    [ObservableProperty] private double _globalTestVoltage = 220;

    public bool IsDirty { get; private set; }

    public ModelSettingsViewModel(
        OnlineTestRepository repo,
        AuditLogger? audit = null,
        AuditService? auditService = null,
        ModelReferenceDataService? referenceData = null)
    {
        _repo = repo;
        _audit = audit;
        _auditService = auditService;
        _referenceData = referenceData;

        Models.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasModels));
            OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));
            OnPropertyChanged(nameof(IsFilterEmpty));
            OnPropertyChanged(nameof(CanCompareRecipes));
            NotifyRecipeNameHints();
            NotifyListCounts();
        };

        PopulateRecipeListOptions();
        PopulateRecipeTemplates();
        BuildStepRows();

        ModelView = CollectionViewSource.GetDefaultView(Models);
        ModelView.Filter = obj =>
        {
            if (obj is not VacuumModelSetting m) return false;
            if (!MatchesRecipeListFilter(m)) return false;
            if (string.IsNullOrWhiteSpace(ModelFilter)) return true;

            // 现场定位配方时记得住的信息不止名称：产线号与历史电压字段也可能是线索。
            // 条码是布尔开关，不参与文本匹配，由筛选下拉单独处理。
            return m.ModelName.Contains(ModelFilter, StringComparison.OrdinalIgnoreCase)
                || m.LineNum.ToString().Contains(ModelFilter, StringComparison.OrdinalIgnoreCase)
                || m.RotateVol.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture)
                    .Contains(ModelFilter, StringComparison.OrdinalIgnoreCase);
        };
        InitializeRecipeList();

        PropertyChanged += (_, e) =>
        {
            // 口径变化要重算"是否已自定义"，并决定要不要自动展开折叠区
            if (e.PropertyName is nameof(LegacyDivideMaxHBy3))
            {
                RefreshCaliberState();
            }

            // 高级参数折叠态摘要随这些字段实时变化（收起也要能看出里面设了什么）
            if (e.PropertyName is nameof(IsBatteryProduct) or nameof(MeasurementOnlyMode)
                or nameof(EnvironmentRequirementIndex) or nameof(PowerOffResetCurrentA)
                or nameof(StartCurrentHoldMs) or nameof(BarcodePattern)
                or nameof(AdaptiveStabilityEnabled))
            {
                NotifyBasicAdvancedSummary();
            }

            // 编辑中的机种是否就是生产中机种，决定编辑区顶部的影响提示是否显示
            if (e.PropertyName is nameof(ActiveModelName) or nameof(EditingModelName))
            {
                OnPropertyChanged(nameof(IsEditingActiveModel));
                OnPropertyChanged(nameof(ShowActiveModelImpactHint));
            }

            if (e.PropertyName is nameof(EnableOpenTest) or nameof(EnableEta1Test)
                or nameof(EnableEta2Test) or nameof(EnableEta3Test) or nameof(EnableVacTest)
                or nameof(QTime) or nameof(EtaTime) or nameof(EtaTime2)
                or nameof(EtaTime3) or nameof(VacTime))
            {
                OnPropertyChanged(nameof(EstimatedTestDurationSeconds));
                OnPropertyChanged(nameof(EstimatedTestDurationText));
                OnPropertyChanged(nameof(StepSummaryText));
            }

            if (!_isLoading && e.PropertyName is not (
                nameof(ModelFilter) or nameof(SelectedModelRow) or nameof(CanEditModels) or nameof(StatusNotice) or
                nameof(ActiveModelName) or nameof(EditingModelName) or
                nameof(CanActivateSelectedModel) or nameof(IsSelectedModelActive) or
                nameof(ActivateBlockedReason) or nameof(ActivateToolTipDetail) or
                nameof(FlowUnitLabel) or nameof(FlowColumnHeader) or nameof(UnitIsM3PerMin) or
                nameof(UnitIsLiterPerSec) or nameof(UnitIsCfm) or
                nameof(Standard) or nameof(StandardMethodText) or nameof(VacuumUnitLabel) or
                nameof(StandardShortName) or nameof(CaliberSummaryText) or
                nameof(EstimatedTestDurationSeconds) or nameof(EstimatedTestDurationText) or
                nameof(StepScaleText) or nameof(StepSummaryText) or
                // 折叠区的展开/收起与"是否自定义"只是展示态：点一下折叠就标脏的话，
                // 保存按钮会凭空空亮，还会把「选用」锁住（CanActivate 要求 !IsDirty）。
                nameof(IsCaliberExpanded) or nameof(HasCustomCaliber) or
                nameof(HasCustomLegacyVacuum) or
                nameof(IsEditingActiveModel) or nameof(ShowActiveModelImpactHint) or
                // 列表壳层、空态提示、单位换算提示、改名提示同样只是展示态：
                // 排序/筛选/收起/提示条亮起都不该把配方标脏。
                nameof(HasModelFilter) or nameof(IsFilterEmpty) or nameof(CanCompareRecipes) or
                nameof(FilteredModelCount) or nameof(ModelCountText) or
                nameof(RecipeSortMode) or nameof(RecipeListFilter) or nameof(IsRecipeListCollapsed) or
                nameof(ShowFlowUnitConversionHint) or nameof(FlowUnitConversionHintText) or
                nameof(HasFlowLimitsToConvert) or
                nameof(IsEditingSavedRecipe) or nameof(IsRenamingWhileSaving) or
                nameof(ShowSaveAsNewRecipeHint) or nameof(ShowOverwriteRecipeHint) or
                nameof(SaveAsNewRecipeHintText) or nameof(OverwriteRecipeHintText) or
                nameof(ShowPostSaveActivateHint) or nameof(PostSaveRecipeName) or
                nameof(PostSaveActivateHintText) or
                nameof(HasValidationIssues) or nameof(ValidationIssuesSummary) or
                nameof(IsComfortableDensity) or nameof(StepRowHeight) or
                nameof(TableInputHeight) or nameof(RangeInputHeight) or
                nameof(IsMatrixView) or nameof(IsTableView) or nameof(StepGridHintText) or
                nameof(ShowStepTools) or nameof(StepToolsToggleText) or
                // 预演流程只是查看计划，不切气缸不采样；打开/收起不能把配方标成「未保存」。
                nameof(ShowPlanPreview) or nameof(PlanToggleText) or nameof(PlanSummaryText) or
                nameof(PlanSkippedText) or nameof(HasSkippedSteps) or
                nameof(ActiveSectionKey) or nameof(ShowScrollToTop) or
                nameof(IsBasicAdvancedExpanded) or nameof(BasicAdvancedToggleText) or
                nameof(HasBasicAdvancedCustom) or nameof(BasicAdvancedSummaryText) or nameof(ShowBasicAdvancedSummary) or
                nameof(EnvironmentRequirementValue) or nameof(IsEnvRangeEnabled) or
                nameof(SupplyPlanText) or nameof(HasSupplyPlanConflict) or nameof(SupplyPlanConflictText) or
                nameof(SupplyPlanDeviceText) or nameof(SupplyPlanVoltageText) or nameof(SupplyPlanVoltageDetailText) or
                nameof(CurrentLimitMaxA) or nameof(CurrentLimitMaxText) or
                nameof(IsDirty)))
            {
                SetDirty(true);
                // 整机字段被外部直接赋值时同步到分步行，避免两处真源分叉
                if (!_syncingFlatFromRows && e.PropertyName != null)
                    PushFlatToRow(e.PropertyName);
                RefreshValidationIssues();
            }
        };
    }

    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            var active = await _repo.GetActiveModelAsync();
            var runtime = await _repo.GetRuntimeSettingsAsync();
            ActiveModelName = runtime.ActiveModelName;
            _runtimeTestVoltage = runtime.TestVoltage;
            _runtimeDcCompensation = runtime.DcVoltageCompensation;
            _runtimeDcDecimalPlaces = runtime.DcVoltageDecimalPlaces;
            GlobalTestVoltage = runtime.TestVoltage;
            _ioMap = IoChannelMapping.FromJson(runtime.IoChannelMapJson);

            // 测试项开关 / 真空口径 / DC 缩放 / 条码 / 标签尺寸 / 标定档绑定
            // 自 v2 起全部随配方走，因此统一由 ApplyModelToFields 填表。
            ApplyModelToFields(active);

            await QueryModelsAsync();
            SetDirty(false);
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void ApplyModelToFields(VacuumModelSetting m)
    {
        _applyingModel = true;
        try
        {
            ApplyModelToFieldsCore(m);
        }
        finally
        {
            _applyingModel = false;
        }
    }

    private void ApplyModelToFieldsCore(VacuumModelSetting m)
    {
        EditingModelName = m.ModelName;
        ModelName = m.ModelName;
        LineNum = m.LineNum;
        MotorModel = m.MotorModel?.Trim() ?? string.Empty;
        ProductName = m.ProductName?.Trim() ?? string.Empty;
        ProductModel = m.ProductModel?.Trim() ?? string.Empty;
        OpenPowerLo = m.OpenPowerLo;
        OpenPowerHi = m.OpenPowerHi;
        P2Lo = m.P2Lo;
        P2Hi = m.P2Hi;
        P3Lo = m.P3Lo;
        P3Hi = m.P3Hi;
        PHosize = m.PHosize;
        PHosize2 = m.PHosize2;
        PHosize3 = m.PHosize3;
        OpenCurLo = m.OpenCurLo;
        OpenCurHi = m.OpenCurHi;
        OpenHosize = m.OpenHosize;
        OrificePlateThicknessMm = double.IsFinite(m.OrificePlateThicknessMm) && m.OrificePlateThicknessMm > 0
            ? m.OrificePlateThicknessMm
            : AirParaCalculator.DefaultOrificePlateThicknessMm;
        NgTime = m.NgTime;
        QLo = m.QLo;
        QHi = m.QHi;
        EfficLo = m.EfficLo;
        EfficHi = m.EfficHi;
        RotateVol = m.HasRatedVoltageRange ? m.EffectiveTestVoltage : m.RotateVol;
        VacuumLo = m.VacuumLo;
        VacuumHi = m.VacuumHi;
        QTime = m.QTime;
        EtaTime = m.EtaTime;
        EtaTime2 = m.EtaTime2;
        EtaTime3 = m.EtaTime3;
        VacTime = m.VacTime;
        AdaptiveStabilityEnabled = m.AdaptiveStabilityEnabled;
        AdaptiveStabilitySteps = m.AdaptiveStabilitySteps?.Trim() ?? string.Empty;
        AdaptiveMinWaitMs = m.AdaptiveMinWaitMs;
        AdaptiveMaxWaitMs = m.AdaptiveMaxWaitMs;
        AdaptiveWindowSize = m.AdaptiveWindowSize;
        AdaptiveStableWindows = m.AdaptiveStableWindows;
        AdaptivePowerFluctuationPct = m.AdaptivePowerFluctuationPct;
        AdaptiveVacuumFluctuationPct = m.AdaptiveVacuumFluctuationPct;
        AdaptiveSamplingIntervalMs = m.AdaptiveSamplingIntervalMs;
        NotifyAdaptiveStepSelections();
        _previousFlowUnit = m.FlowUnit;
        FlowUnit = m.FlowUnit;
        ShowFlowUnitConversionHint = false;

        // 测试箱型（旧程序口径）：空串/历史 Amend 键按标准与旧档映射回 B/A 箱
        BoxTypeIndex = TestBoxes.ResolveBox(m) == TestBox.A ? 1 : 0;

        // 适用标准与试验电源参数（v3.5）
        StandardIndex = (int)m.Standard;
        RatedFrequencyHz = NormalizeFrequency(
            m.RatedFrequencyHz > 0 ? m.RatedFrequencyHz : TestStandardCatalog.Get(m.Standard).DefaultFrequencyHz);
        VoltageTolerancePct = m.VoltageTolerancePct >= 0 ? m.VoltageTolerancePct : 1.0;
        IsBatteryProduct = m.IsBatteryProduct;
        RatedVoltageMin = m.RatedVoltageMin;
        RatedVoltageMax = m.RatedVoltageMax;

        // 环境数据要求（v3.7）：老配方零值/非法范围回退到历史默认范围。
        EnvironmentRequirementIndex = (int)m.EnvironmentRequirementMode;
        MeasurementOnlyMode = m.MeasurementOnlyMode;
        var envRange = m.EnvironmentRange.IsValid ? m.EnvironmentRange : EnvironmentRange.Default;
        EnvTempMinC = envRange.TemperatureMinC;
        EnvTempMaxC = envRange.TemperatureMaxC;
        EnvHumidityMinRh = envRange.HumidityMinRh;
        EnvHumidityMaxRh = envRange.HumidityMaxRh;
        EnvPressureMinKpa = envRange.PressureMinKpa;
        EnvPressureMaxKpa = envRange.PressureMaxKpa;

        // 随配方走的测试口径
        EnableOpenTest = m.EnableOpenTest;
        EnableEta1Test = m.EnableEta1Test;
        EnableEta2Test = m.EnableEta2Test;
        EnableEta3Test = m.EnableEta3Test;
        EnableVacTest = m.EnableVacTest;
        LegacyDivideMaxHBy3 = m.LegacyDivideMaxHBy3;
        UseMaxRecord = m.UseMaxRecord;
        // 下拉显示配方里**真正写的**供电类型，而不是生效类型：
        // 电池产品若配成交流，生效类型是直流，但冲突必须让配方页也看得见，
        // 否则配方页说「直流、无冲突」，主界面/引擎/报告说「直流、有冲突」，同一个配方两种说法。
        // 实际会用哪一路由供电方案解析服务给出（配方页下方直接显示 PSU/PA63000）。
        PowerSupplyTypeIndex = m.PowerSupplyType == PowerSupplyType.Dc ? 1 : 0;
        // 旧配方/未配置限流（0）默认按生效供电类型的设备最大电流展示。
        CurrentLimitA = double.IsFinite(m.CurrentLimitA) && m.CurrentLimitA > 0
            ? m.CurrentLimitA
            : SupplyTypeRules.DefaultCurrentLimitA(m.EffectivePowerSupplyType);
        _lastEffectiveSupplyType = m.EffectivePowerSupplyType;
        UseBarcode = m.UseBarcode;
        PowerOffResetCurrentA = double.IsFinite(m.PowerOffResetCurrentA) && m.PowerOffResetCurrentA > 0
            ? m.PowerOffResetCurrentA : 0.05;
        StartCurrentHoldMs = m.StartCurrentHoldMs >= 0 ? m.StartCurrentHoldMs : 250;
        BarcodePattern = m.BarcodePattern?.Trim() ?? string.Empty;
        BarcodeMatchEnabled = m.BarcodeMatchEnabled;
        BarcodeMatchText = m.BarcodeMatchText?.Trim() ?? string.Empty;
        LabelWidthMm = m.LabelWidthMm > 0 ? m.LabelWidthMm : 60;
        LabelHeightMm = m.LabelHeightMm > 0 ? m.LabelHeightMm : 40;
        AutoPrintLabel = m.AutoPrintLabel;

        LoadStepRows(m);

        // 换了配方就看一眼口径：有自定义值必须展开，否则等于把改过的换算口径藏起来。
        RefreshCaliberState(forceExpand: true);

        // 载入完成才拍基线：之后所有改动都以「刚载入的样子」为比较对象。
        CaptureBaseline(m);

        // 换配方/重新载入后，上一条「保存后立即启用」提示已经失去上下文。
        ShowPostSaveActivateHint = false;

        RefreshValidationIssues();
        RefreshSupplyPlanDisplay();
    }

    // ── 分步限值表（v3）────────────────────────────────────────────────

    /// <summary>
    /// 表单 → 配方实体。公开是为了让单测能直接验证「界面值到落库值的映射」
    /// （尤其是标定档的 Auto↔空串 转换），而不必走带副作用的整条保存链。
    /// </summary>
    public VacuumModelSetting BuildModelFromFields() => new()
    {
        ModelName = ModelName.Trim(),
        LineNum = LineNum,
        MotorModel = MotorModel?.Trim() ?? string.Empty,
        ProductName = ProductName?.Trim() ?? string.Empty,
        ProductModel = ProductModel?.Trim() ?? string.Empty,
        OpenPowerLo = OpenPowerLo,
        OpenPowerHi = OpenPowerHi,
        P2Lo = P2Lo,
        P2Hi = P2Hi,
        P3Lo = P3Lo,
        P3Hi = P3Hi,
        PHosize = PHosize,
        PHosize2 = PHosize2,
        PHosize3 = PHosize3,
        OpenCurLo = OpenCurLo,
        OpenCurHi = OpenCurHi,
        OpenHosize = OpenHosize,
        OrificePlateThicknessMm = OrificePlateThicknessMm,
        NgTime = NgTime,
        QLo = QLo,
        QHi = QHi,
        EfficLo = EfficLo,
        EfficHi = EfficHi,
        RotateVol = EffectiveTestVoltageFromFields(),
        VacuumLo = VacuumLo,
        VacuumHi = VacuumHi,
        QTime = QTime,
        EtaTime = EtaTime,
        EtaTime2 = EtaTime2,
        EtaTime3 = EtaTime3,
        VacTime = VacTime,
        AdaptiveStabilityEnabled = AdaptiveStabilityEnabled,
        AdaptiveStabilitySteps = AdaptiveStabilitySteps?.Trim() ?? string.Empty,
        AdaptiveMinWaitMs = AdaptiveMinWaitMs,
        AdaptiveMaxWaitMs = AdaptiveMaxWaitMs,
        AdaptiveWindowSize = AdaptiveWindowSize,
        AdaptiveStableWindows = AdaptiveStableWindows,
        AdaptivePowerFluctuationPct = AdaptivePowerFluctuationPct,
        AdaptiveVacuumFluctuationPct = AdaptiveVacuumFluctuationPct,
        AdaptiveSamplingIntervalMs = AdaptiveSamplingIntervalMs,
        FlowUnit = FlowUnit,
        Standard = Standard,
        RatedFrequencyHz = RatedFrequencyHz,
        VoltageTolerancePct = VoltageTolerancePct,
        CurrentLimitA = CurrentLimitA,
        IsBatteryProduct = IsBatteryProduct,
        RatedVoltageMin = RatedVoltageMin,
        RatedVoltageMax = RatedVoltageMax,
        EnvironmentRequirementMode = EnvironmentRequirementValue,
        MeasurementOnlyMode = MeasurementOnlyMode,
        EnvTempMinC = EnvTempMinC,
        EnvTempMaxC = EnvTempMaxC,
        EnvHumidityMinRh = EnvHumidityMinRh,
        EnvHumidityMaxRh = EnvHumidityMaxRh,
        EnvPressureMinKpa = EnvPressureMinKpa,
        EnvPressureMaxKpa = EnvPressureMaxKpa,
        EnableOpenTest = EnableOpenTest,
        EnableEta1Test = EnableEta1Test,
        EnableEta2Test = EnableEta2Test,
        EnableEta3Test = EnableEta3Test,
        EnableVacTest = EnableVacTest,
        LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3,
        UseMaxRecord = UseMaxRecord,
        PowerSupplyType = PowerSupplyTypeIndex == 1 ? PowerSupplyType.Dc : PowerSupplyType.Ac,
        UseBarcode = UseBarcode,
        PowerOffResetCurrentA = PowerOffResetCurrentA,
        StartCurrentHoldMs = StartCurrentHoldMs,
        BarcodePattern = BarcodePattern?.Trim() ?? string.Empty,
        BarcodeMatchEnabled = UseBarcode && BarcodeMatchEnabled,
        BarcodeMatchText = BarcodeMatchText?.Trim() ?? string.Empty,
        LabelWidthMm = LabelWidthMm,
        LabelHeightMm = LabelHeightMm,
        AutoPrintLabel = AutoPrintLabel,
        // 配方选择的测试箱型标定档：BoxB = IEC62885-2（B 箱）/ BoxA = ASTM F558（A 箱）。
        CalibrationProfileKey = TestBoxes.ProfileKey(SelectedTestBox),
        AddTime = DateTime.Now,
        // v3：六组限值随步骤独立，界面上的分步表就是唯一真源
        StepLimits = StepRows.Select(r => r.ToLimit()).ToList(),
        // v3.4：步骤执行顺序（与默认一致时存空串）
        StepOrder = BuildStepOrder()
    };

    public bool ValidateModelFields(out string error)
    {
        // 0/0 等待确认项不阻断保存；只取第一条真正阻断的。
        var issue = CollectValidationIssues().FirstOrDefault(i => i.IsBlocking);
        error = issue?.Message ?? string.Empty;
        return issue == null;
    }

    /// <summary>语言切换后重算由 C# 计算的配方文案。</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(FlowUnitLabel));
        OnPropertyChanged(nameof(FlowColumnHeader));
        OnPropertyChanged(nameof(FlowUnitConversionHintText));
        OnPropertyChanged(nameof(StandardMethodText));
        OnPropertyChanged(nameof(VacuumUnitLabel));
        OnPropertyChanged(nameof(StandardShortName));
        OnPropertyChanged(nameof(CaliberSummaryText));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
        OnPropertyChanged(nameof(EstimatedTestDurationText));
        OnPropertyChanged(nameof(StepScaleText));
        OnPropertyChanged(nameof(StepSummaryText));
        OnPropertyChanged(nameof(PostSaveActivateHintText));
        OnPropertyChanged(nameof(StepGridHintText));
        OnPropertyChanged(nameof(StepToolsToggleText));
        OnPropertyChanged(nameof(BasicAdvancedToggleText));
        OnPropertyChanged(nameof(HasBasicAdvancedCustom));
        OnPropertyChanged(nameof(BasicAdvancedSummaryText));
        OnPropertyChanged(nameof(ShowBasicAdvancedSummary));
        // 实际输出条用三语文案拼装，语言切换后要重算；不涉及任何配方字段变更。
        RefreshSupplyPlanDisplay();
        PopulateRecipeListOptions();
        PopulateRecipeTemplates();
        RefreshStepRowLabels();
        BuildStepMatrix();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyLimits))]
    private ModelStepRow? _limitCopySource;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyLimits))]
    private ModelStepRow? _limitCopyTarget;

    /// <summary>
    /// 记录最近一次操作的结果文案，供页面弹 toast 用。
    /// 状态栏已不再重复显示同一条消息（成功/失败/校验错误一律走 toast），
    /// 所以这里不需要成败画刷。
    /// </summary>
    private void SetStatusNotice(string message) => StatusNotice = message;

}
