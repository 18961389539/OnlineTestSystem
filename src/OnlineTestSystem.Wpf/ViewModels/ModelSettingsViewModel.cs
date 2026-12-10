using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class ModelSettingsViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly LegacyImporter _importer;
    private readonly AuditLogger? _audit;

    public ObservableCollection<VacuumModelSetting> Models { get; } = new();
    /// <summary>机种表为空时展示统一空状态，并提供重新查询入口。</summary>
    public bool HasModels => Models.Count > 0;

    /// <summary>机型列表的过滤视图，DataGrid 绑定它而非原始集合。</summary>
    public ICollectionView ModelView { get; }

    [ObservableProperty] private string _modelFilter = string.Empty;

    partial void OnModelFilterChanged(string value) => ModelView.Refresh();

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
    }

    [ObservableProperty] private string _editingModelName = string.Empty;
    partial void OnEditingModelNameChanged(string value)
        => OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));

    [ObservableProperty] private bool _canEditModels;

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

    // 表单编辑字段
    [ObservableProperty] private string _modelName = string.Empty;
    partial void OnModelNameChanged(string value)
        => OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));
    [ObservableProperty] private int _lineNum = 1;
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

    [ObservableProperty] private bool _useBarcode;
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
    [ObservableProperty] private bool _unitIsLiterPerSec = true;

    public bool UnitIsM3PerMin
    {
        get => !UnitIsLiterPerSec;
        set
        {
            if (UnitIsLiterPerSec != !value)
            {
                UnitIsLiterPerSec = !value;
                OnPropertyChanged(nameof(UnitIsM3PerMin));
                OnPropertyChanged(nameof(FlowUnitLabel));
                OnPropertyChanged(nameof(FlowColumnHeader));
            }
        }
    }

    public string FlowUnitLabel => UnitIsLiterPerSec ? "L/s" : "m³/min";

    /// <summary>
    /// 限值表「风量」列头：名称 + 配方当前单位。
    /// 单位随配方在 L/s 与 m³/min 之间切换，列头必须跟着变——
    /// 引擎按 <see cref="UnitIsLiterPerSec"/> 取 <c>TestQ_Ls</c> 或 <c>TestQ_M3Min</c> 去比 QLo/QHi，
    /// 列头若固定写 L/s，现场按错误量级填限值会直接误判。
    /// </summary>
    public string FlowColumnHeader => $"{Loc.T("LblFlowCol", "Air flow")} ({FlowUnitLabel})";

    partial void OnUnitIsLiterPerSecChanged(bool value)
    {
        OnPropertyChanged(nameof(UnitIsM3PerMin));
        OnPropertyChanged(nameof(FlowUnitLabel));
        OnPropertyChanged(nameof(FlowColumnHeader));
    }

    // ── 测试口径（随配方）──────────────────────────────────────────────
    // 这三项不参与判限，但直接改变算出来的 Q / 功率 / 电流 / 真空值，
    // 因此与限值一样属于「机型参数」，而不是工位设置。

    /// <summary>低于该电压视为 DC 机型，测量值需乘以串联系数。</summary>
    [ObservableProperty] private double _dcVoltageThreshold = 60;
    [ObservableProperty] private double _dcSeriesMultiplier = 2;

    /// <summary>
    /// 标定档绑定的界面值。"Auto" = 按实测电压自动选档（&gt;150V → Amend3a，≤150V → Amend3b），
    /// 与升级前行为一致；指定档名则本机型固定使用该套系数。
    /// 落库时空串表示 Auto —— 与 <see cref="VacuumModelSetting.CalibrationProfileKey"/> 的语义一致。
    /// </summary>
    [ObservableProperty] private string _calibrationProfileKey = AutoCalibrationKey;

    /// <summary>下拉里的 "Auto" 哨兵值；空串在 ComboBox 里会表现为「未选中」，故界面上不直接用空串。</summary>
    public const string AutoCalibrationKey = "Auto";

    public ObservableCollection<CalibrationOption> CalibrationOptions { get; } = new();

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
    [ObservableProperty] private string _planSummaryText = string.Empty;
    [ObservableProperty] private string _planSkippedText = string.Empty;
    [ObservableProperty] private bool _hasSkippedSteps;

    public string PlanToggleText => ShowPlanPreview
        ? Loc.T("BtnHidePlan", "Hide dry-run")
        : Loc.T("BtnPreviewPlan", "Dry-run plan");

    partial void OnShowPlanPreviewChanged(bool value) => OnPropertyChanged(nameof(PlanToggleText));

    public sealed record CalibrationOption(string Key, string Label);

    [ObservableProperty] private bool _legacyDivideMaxHBy3 = true;

    // 报告与标签（随配方保存）
    [ObservableProperty] private double _labelWidthMm = 60;
    [ObservableProperty] private double _labelHeightMm = 40;
    [ObservableProperty] private bool _autoPrintLabel;

    [ObservableProperty] private string _statusNotice = string.Empty;

    private bool _isLoading;
    private bool _syncingFlatFromRows;
    public bool IsDirty { get; private set; }

    public ModelSettingsViewModel(
        OnlineTestRepository repo,
        LegacyImporter importer,
        AuditLogger? audit = null)
    {
        _repo = repo;
        _importer = importer;
        _audit = audit;

        Models.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasModels));
            OnPropertyChanged(nameof(WillOverwriteAnotherRecipe));
        };

        PopulateCalibrationOptions();
        BuildStepRows();

        ModelView = CollectionViewSource.GetDefaultView(Models);
        ModelView.Filter = obj =>
        {
            if (obj is not VacuumModelSetting m || string.IsNullOrWhiteSpace(ModelFilter)) return true;
            return m.ModelName.Contains(ModelFilter, StringComparison.OrdinalIgnoreCase)
                || m.LineNum.ToString().Contains(ModelFilter, StringComparison.OrdinalIgnoreCase);
        };

        PropertyChanged += (_, e) =>
        {
            // 口径三项变了要重算"是否已自定义"，并决定要不要自动展开折叠区
            if (e.PropertyName is nameof(LegacyDivideMaxHBy3)
                or nameof(DcVoltageThreshold) or nameof(DcSeriesMultiplier))
            {
                RefreshCaliberState();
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
            }

            if (!_isLoading && e.PropertyName is not (
                nameof(ModelFilter) or nameof(SelectedModelRow) or nameof(CanEditModels) or nameof(StatusNotice) or
                nameof(ActiveModelName) or nameof(EditingModelName) or
                nameof(CanActivateSelectedModel) or nameof(IsSelectedModelActive) or
                nameof(ActivateBlockedReason) or nameof(ActivateToolTipDetail) or
                nameof(FlowUnitLabel) or nameof(FlowColumnHeader) or nameof(UnitIsM3PerMin) or
                nameof(EstimatedTestDurationSeconds) or nameof(EstimatedTestDurationText) or
                // 折叠区的展开/收起与"是否自定义"只是展示态：点一下折叠就标脏的话，
                // 保存按钮会凭空空亮，还会把「选用」锁住（CanActivate 要求 !IsDirty）。
                nameof(IsCaliberExpanded) or nameof(HasCustomCaliber) or
                nameof(HasCustomLegacyVacuum) or nameof(HasCustomDcSettings) or
                nameof(IsEditingActiveModel) or nameof(ShowActiveModelImpactHint) or
                nameof(IsDirty)))
            {
                SetDirty(true);
                // 整机字段被外部直接赋值时同步到分步行，避免两处真源分叉
                if (!_syncingFlatFromRows && e.PropertyName != null)
                    PushFlatToRow(e.PropertyName);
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
        EditingModelName = m.ModelName;
        ModelName = m.ModelName;
        LineNum = m.LineNum;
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
        NgTime = m.NgTime;
        QLo = m.QLo;
        QHi = m.QHi;
        EfficLo = m.EfficLo;
        EfficHi = m.EfficHi;
        RotateVol = m.RotateVol;
        VacuumLo = m.VacuumLo;
        VacuumHi = m.VacuumHi;
        QTime = m.QTime;
        EtaTime = m.EtaTime;
        EtaTime2 = m.EtaTime2;
        EtaTime3 = m.EtaTime3;
        VacTime = m.VacTime;
        UnitIsLiterPerSec = m.UnitIsLiterPerSec;

        // 随配方走的测试口径
        EnableOpenTest = m.EnableOpenTest;
        EnableEta1Test = m.EnableEta1Test;
        EnableEta2Test = m.EnableEta2Test;
        EnableEta3Test = m.EnableEta3Test;
        EnableVacTest = m.EnableVacTest;
        LegacyDivideMaxHBy3 = m.LegacyDivideMaxHBy3;
        DcVoltageThreshold = m.DcVoltageThreshold > 0 ? m.DcVoltageThreshold : 60;
        DcSeriesMultiplier = m.DcSeriesMultiplier > 0 ? m.DcSeriesMultiplier : 2;
        UseBarcode = m.UseBarcode;
        LabelWidthMm = m.LabelWidthMm > 0 ? m.LabelWidthMm : 60;
        LabelHeightMm = m.LabelHeightMm > 0 ? m.LabelHeightMm : 40;
        AutoPrintLabel = m.AutoPrintLabel;
        CalibrationProfileKey = string.IsNullOrWhiteSpace(m.CalibrationProfileKey)
            ? AutoCalibrationKey
            : m.CalibrationProfileKey;

        LoadStepRows(m);

        // 换了配方就看一眼口径：有自定义值必须展开，否则等于把改过的换算口径藏起来。
        RefreshCaliberState(forceExpand: true);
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
        NgTime = NgTime,
        QLo = QLo,
        QHi = QHi,
        EfficLo = EfficLo,
        EfficHi = EfficHi,
        RotateVol = RotateVol,
        VacuumLo = VacuumLo,
        VacuumHi = VacuumHi,
        QTime = QTime,
        EtaTime = EtaTime,
        EtaTime2 = EtaTime2,
        EtaTime3 = EtaTime3,
        VacTime = VacTime,
        UnitIsLiterPerSec = UnitIsLiterPerSec,
        EnableOpenTest = EnableOpenTest,
        EnableEta1Test = EnableEta1Test,
        EnableEta2Test = EnableEta2Test,
        EnableEta3Test = EnableEta3Test,
        EnableVacTest = EnableVacTest,
        LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3,
        DcVoltageThreshold = DcVoltageThreshold,
        DcSeriesMultiplier = DcSeriesMultiplier,
        UseBarcode = UseBarcode,
        LabelWidthMm = LabelWidthMm,
        LabelHeightMm = LabelHeightMm,
        AutoPrintLabel = AutoPrintLabel,
        CalibrationProfileKey = ToStoredCalibrationKey(CalibrationProfileKey),
        AddTime = DateTime.Now,
        // v3：六组限值随步骤独立，界面上的分步表就是唯一真源
        StepLimits = StepRows.Select(r => r.ToLimit()).ToList(),
        // v3.4：步骤执行顺序（与默认一致时存空串）
        StepOrder = BuildStepOrder()
    };

    /// <summary>界面值 → 落库值：Auto/空 都归为空串（引擎按实测电压自动选档）。</summary>
    private static string ToStoredCalibrationKey(string? uiValue)
        => string.IsNullOrWhiteSpace(uiValue)
           || string.Equals(uiValue, AutoCalibrationKey, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : uiValue.Trim();

    public bool ValidateModelFields(out string error)
    {
        if (string.IsNullOrWhiteSpace(ModelName))
        {
            error = Loc.T("ValModelNameRequired", "Model Name is required.");
            return false;
        }
        if (!EnableOpenTest && !EnableEta1Test && !EnableEta2Test && !EnableEta3Test && !EnableVacTest)
        {
            error = Loc.T("ValNoTestSteps", "Enable at least one test step.");
            return false;
        }
        if (!double.IsFinite(RotateVol) || RotateVol <= 0)
        {
            error = Loc.T("ValRatedVoltage", "Rated Voltage must be greater than 0.");
            return false;
        }
        // 时长与孔径按步骤启用状态校验：停用步骤不参与测试，
        // 旧数据 / 导入数据里留下的 0 不该拦住保存——界面上这些行是灰的，用户也改不了。
        var badTimeRow = StepRows.FirstOrDefault(r => r.IsEnabled && r.Time < 1);
        if (badTimeRow != null)
        {
            error = Loc.F("ValStepTime", "Step '{0}': test time must be at least 1s.", badTimeRow.Label);
            return false;
        }

        var badHoleRow = StepRows.FirstOrDefault(r => r.IsEnabled && r.HasHole
                                                      && (!double.IsFinite(r.Hole) || r.Hole <= 0));
        if (badHoleRow != null)
        {
            error = Loc.F("ValStepHole", "Step '{0}': hole diameter must be greater than 0.", badHoleRow.Label);
            return false;
        }

        if (NgTime < 0)
        {
            error = Loc.T("ValAlarmDuration", "Alarm Duration must be >= 0s.");
            return false;
        }
        // v3：限值逐步骤校验。只校验该步骤实际参与判定的指标，
        // 未判定的项（例如全闭的风量）不设约束，避免旧数据里的 0/0 被拦下；
        // 停用步骤整行是灰的、用户改不了，它的限值同样不该拦住保存。
        var invalidRow = StepRows.FirstOrDefault(r => r.IsEnabled && r.HasInvalidRange());
        if (invalidRow != null)
        {
            error = Loc.F("ValStepLimits",
                "Step '{0}': lower limit cannot exceed upper limit.",
                invalidRow.Label);
            return false;
        }

        // 启用了步骤却一项都不判，等于「只测不判」：数据进库但永远 OK，属于静默失效。
        var noJudgeRow = StepRows.FirstOrDefault(r => r.IsEnabled && r.JudgeCount == 0);
        if (noJudgeRow != null)
        {
            error = Loc.F("ValStepNoJudgeItems",
                "Step '{0}': tick at least one judged item, otherwise the step can never fail.",
                noJudgeRow.Label);
            return false;
        }
        if (!double.IsFinite(LabelWidthMm) || LabelWidthMm is < 20 or > 150
            || !double.IsFinite(LabelHeightMm) || LabelHeightMm is < 15 or > 150)
        {
            error = Loc.T("ValLabelSize", "Label size must be 20-150 mm wide and 15-150 mm high.");
            return false;
        }
        if (!double.IsFinite(DcVoltageThreshold) || DcVoltageThreshold <= 0
            || !double.IsFinite(DcSeriesMultiplier) || DcSeriesMultiplier < 1)
        {
            error = Loc.T("ValDcSettings", "DC threshold must be greater than 0 and series multiplier must be at least 1.");
            return false;
        }
        // 配置包导入校验会拦非法档名，前端也得拦：否则手输一个不存在的档名
        // 能存进配方，直到开测时引擎才发现（或悄悄回落到自动选档）。
        // 比较用 OrdinalIgnoreCase：引擎 ResolveCalibrationProfile 就是忽略大小写匹配，
        // 前端若按大小写敏感校验，会出现「界面拒绝保存、但引擎其实认得」的矛盾。
        if (!string.IsNullOrWhiteSpace(CalibrationProfileKey)
            && !string.Equals(CalibrationProfileKey, AutoCalibrationKey, StringComparison.OrdinalIgnoreCase)
            && CalibrationOptions.All(o => !string.Equals(o.Key, CalibrationProfileKey, StringComparison.OrdinalIgnoreCase)))
        {
            error = Loc.F("ValCalibrationKey",
                "Unknown calibration profile '{0}'. Pick Auto or one of the installed profiles.",
                CalibrationProfileKey);
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool IsInvalidRange(double lower, double upper)
        => !double.IsFinite(lower) || !double.IsFinite(upper) || lower > upper;

    /// <summary>语言切换后重算由 C# 计算的配方文案。</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(FlowUnitLabel));
        OnPropertyChanged(nameof(FlowColumnHeader));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
        OnPropertyChanged(nameof(EstimatedTestDurationText));
        RefreshCalibrationOptionLabels();
        RefreshStepRowLabels();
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
