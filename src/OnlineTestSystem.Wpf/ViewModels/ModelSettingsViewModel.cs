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

    [RelayCommand]
    private void TogglePlanPreview() => ShowPlanPreview = !ShowPlanPreview;

    /// <summary>
    /// 从当前表格行重建计划，而不是从已保存的配方 —— 用户边改边能看到结果。
    /// 时长与通道走 <see cref="TestSteps"/> 的共享映射，与引擎同源。
    /// </summary>
    private void RefreshPlan()
    {
        var rows = new List<StepPlanRow>();
        var skipped = new List<string>();
        int total = 0;

        foreach (var row in StepRows)
        {
            if (!row.IsEnabled)
            {
                skipped.Add(row.Label);
                continue;
            }

            total += row.Time;
            string channels = string.Join(" ", TestSteps.Channels(row.Step).Select(c =>
                $"{c.Channel}{(c.On ? Loc.T("LblChannelOn", "On") : Loc.T("LblChannelOff", "Off"))}"));

            rows.Add(new StepPlanRow(
                rows.Count + 1,
                row.Label,
                channels,
                $"{row.Time}s",
                row.HasHole && row.Hole > 0 ? $"Ø{row.Hole:0.##}" : "—",
                Loc.F("ModelStepJudgeCount", "Judges {0}", row.JudgeCount)));
        }

        PlanSteps.Clear();
        foreach (var item in rows) PlanSteps.Add(item);
        PlanSummaryText = Loc.F("PlanSummary", "{0} steps · about {1}s", rows.Count, total);
        HasSkippedSteps = skipped.Count > 0;
        PlanSkippedText = HasSkippedSteps
            ? Loc.F("PlanSkipped", "Skipped: {0}", string.Join(" · ", skipped))
            : string.Empty;
    }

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
    }

    // ── 分步限值表（v3）────────────────────────────────────────────────

    private void BuildStepRows()
    {
        if (StepRows.Count > 0) return;
        foreach (var step in TestSteps.All)
        {
            var row = new ModelStepRow(step);
            row.PropertyChanged += OnStepRowChanged;
            StepRows.Add(row);
        }
        // 先给标签赋值再铺序号与预演计划：否则页面在 LoadAsync 之前渲染时，
        // 五行的徽标全是默认值 1，预演表里也是空名字。
        RefreshStepRowLabels();
        RefreshStepRowOrderFlags();
    }

    /// <summary>
    /// 行内任意字段变化都视为配方变更。这里把行值同步回旧的整机字段，
    /// 让周期估算、校验、配置包导出等仍按整机读的链路保持一致。
    /// </summary>
    private void OnStepRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isLoading) return;

        // 派生 / 纯显示属性不算配方内容变更：
        //   Label、SubLabel 由 Hole 与判定项推导；OrderNo、IsLastInFlow、CanMove* 由重排推导；
        //   IsRowEditable 跟着 IsEnabled 走；JudgeCount 跟着六个 Judges* 走。
        // 不排除的话，构造期刷一次标签就会把刚打开的配方标成「未保存」，
        // 每次重排还会白跑 10 次整机字段同步。
        if (e.PropertyName is nameof(ModelStepRow.Label)
            or nameof(ModelStepRow.SubLabel)
            or nameof(ModelStepRow.OrderNo)
            or nameof(ModelStepRow.IsLastInFlow)
            or nameof(ModelStepRow.CanMoveUp)
            or nameof(ModelStepRow.CanMoveDown)
            or nameof(ModelStepRow.IsRowEditable)
            or nameof(ModelStepRow.JudgeCount))
        {
            return;
        }

        SyncFlatFromRows();
        SetDirty(true);
        OnPropertyChanged(nameof(EstimatedTestDurationSeconds));
        OnPropertyChanged(nameof(EstimatedTestDurationText));
        if (e.PropertyName is nameof(ModelStepRow.Hole)
            || (e.PropertyName?.StartsWith("Judges", StringComparison.Ordinal) ?? false))
        {
            RefreshStepRowLabels();
        }
        if (e.PropertyName == nameof(ModelStepRow.IsEnabled))
        {
            // 流程条要把停用的步骤画成灰色，启用状态一变就得重绘。
            OnPropertyChanged(nameof(FlowOrderText));
        }

        // 时长、孔径、判定项、启用状态一变，预演计划立刻跟着变。
        RefreshPlan();
    }

    private void LoadStepRows(VacuumModelSetting m)
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            m.EnsureStepLimits();
            foreach (var row in StepRows)
            {                row.HasHole = row.Step != TestSteps.Vac;
                row.Load(
                    m.GetStepLimit(row.Step),
                    row.Step switch
                    {
                        TestSteps.Open => m.EnableOpenTest,
                        TestSteps.Eta1 => m.EnableEta1Test,
                        TestSteps.Eta2 => m.EnableEta2Test,
                        TestSteps.Eta3 => m.EnableEta3Test,
                        _ => m.EnableVacTest
                    },
                    row.Step switch
                    {
                        TestSteps.Open => m.QTime,
                        TestSteps.Eta1 => m.EtaTime,
                        TestSteps.Eta2 => m.EtaTime2,
                        TestSteps.Eta3 => m.EtaTime3,
                        _ => m.VacTime
                    },
                    row.Step switch
                    {
                        TestSteps.Open => m.OpenHosize,
                        TestSteps.Eta1 => m.PHosize,
                        TestSteps.Eta2 => m.PHosize2,
                        TestSteps.Eta3 => m.PHosize3,
                        _ => 0
                    });
            }
            ApplyStepOrder(m.EffectiveStepOrder);
            RefreshStepRowLabels();
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    /// <summary>按配方里的顺序重排表格行，并刷新上移/下移按钮的可用状态。</summary>
    private void ApplyStepOrder(IReadOnlyList<string> order)
    {
        for (int target = 0; target < order.Count; target++)
        {
            var row = StepRows.FirstOrDefault(r => r.Step == order[target]);
            if (row == null) continue;
            int current = StepRows.IndexOf(row);
            if (current != target) StepRows.Move(current, target);
        }
        RefreshStepRowOrderFlags();
    }

    private void RefreshStepRowOrderFlags()
    {
        for (int i = 0; i < StepRows.Count; i++)
        {
            StepRows[i].OrderNo = i + 1;
            StepRows[i].IsLastInFlow = i == StepRows.Count - 1;
            StepRows[i].CanMoveUp = i > 0;
            StepRows[i].CanMoveDown = i < StepRows.Count - 1;
        }
        OnPropertyChanged(nameof(FlowOrderText));
        OnPropertyChanged(nameof(HasCustomStepOrder));
        RefreshPlan();
    }

    /// <summary>与默认顺序一致时存空串，老库/老配置包的语义保持不变。</summary>
    private string BuildStepOrder()
    {
        var current = StepRows.Select(r => r.Step).ToList();
        bool isDefault = current.Count == TestSteps.All.Length
                         && current.SequenceEqual(TestSteps.All, StringComparer.OrdinalIgnoreCase);
        return isDefault ? string.Empty : string.Join(',', current);
    }

    [RelayCommand]
    private void MoveStepUp(ModelStepRow? row)
    {
        if (row == null) return;
        int index = StepRows.IndexOf(row);
        if (index <= 0) return;
        StepRows.Move(index, index - 1);
        RefreshStepRowOrderFlags();
        SetDirty(true);
    }

    [RelayCommand]
    private void MoveStepDown(ModelStepRow? row)
    {
        if (row == null) return;
        int index = StepRows.IndexOf(row);
        if (index < 0 || index >= StepRows.Count - 1) return;
        StepRows.Move(index, index + 1);
        RefreshStepRowOrderFlags();
        SetDirty(true);
    }

    /// <summary>一键回到内置顺序（全开 → 效率1 → 效率2 → 效率3 → 全堵）。</summary>
    [RelayCommand]
    private void ResetStepOrder()
    {
        if (!HasCustomStepOrder) return;   // 本来就是默认顺序，不必置脏
        ApplyStepOrder(TestSteps.All);
        SetDirty(true);
    }

    /// <summary>
    /// 行 → 旧整机字段。整机字段自 v3 起只是兼容层：各取「有语义的那一步」的值，
    /// 例如 VacuumLo/Hi 取全闭，P2Lo/Hi 取效率 1，避免下游读到无关步骤的数字。
    /// </summary>
    private void SyncFlatFromRows()
    {
        if (_syncingFlatFromRows) return;
        _syncingFlatFromRows = true;
        try
        {
            SyncFlatFromRowsCore();
        }
        finally
        {
            _syncingFlatFromRows = false;
        }
    }

    /// <summary>
    /// 旧整机字段 → 分步行。界面表格是主编辑入口，但代码里仍有直接给整机字段赋值的调用方
    /// （单测、复制配方、外部脚本），不双向同步会出现「界面改了、落库没改」的双真源。
    /// </summary>
    private void PushFlatToRow(string propertyName)
    {
        switch (propertyName)
        {
            case nameof(EnableOpenTest): SetRow(TestSteps.Open, r => r.IsEnabled = EnableOpenTest); break;
            case nameof(QTime): SetRow(TestSteps.Open, r => r.Time = QTime); break;
            case nameof(OpenHosize): SetRow(TestSteps.Open, r => r.Hole = OpenHosize); break;
            case nameof(OpenPowerLo): SetRow(TestSteps.Open, r => r.PowerLo = OpenPowerLo); break;
            case nameof(OpenPowerHi): SetRow(TestSteps.Open, r => r.PowerHi = OpenPowerHi); break;
            case nameof(OpenCurLo): SetRow(TestSteps.Open, r => r.CurLo = OpenCurLo); break;
            case nameof(OpenCurHi): SetRow(TestSteps.Open, r => r.CurHi = OpenCurHi); break;
            case nameof(QLo): SetRow(TestSteps.Open, r => r.QLo = QLo); break;
            case nameof(QHi): SetRow(TestSteps.Open, r => r.QHi = QHi); break;

            case nameof(EnableEta1Test): SetRow(TestSteps.Eta1, r => r.IsEnabled = EnableEta1Test); break;
            case nameof(EtaTime): SetRow(TestSteps.Eta1, r => r.Time = EtaTime); break;
            case nameof(PHosize): SetRow(TestSteps.Eta1, r => r.Hole = PHosize); break;
            case nameof(P2Lo): SetRow(TestSteps.Eta1, r => r.P2Lo = P2Lo); break;
            case nameof(P2Hi): SetRow(TestSteps.Eta1, r => r.P2Hi = P2Hi); break;
            case nameof(EfficLo): SetRow(TestSteps.Eta1, r => r.EfficLo = EfficLo); break;
            case nameof(EfficHi): SetRow(TestSteps.Eta1, r => r.EfficHi = EfficHi); break;

            case nameof(EnableEta2Test): SetRow(TestSteps.Eta2, r => r.IsEnabled = EnableEta2Test); break;
            case nameof(EtaTime2): SetRow(TestSteps.Eta2, r => r.Time = EtaTime2); break;
            case nameof(PHosize2): SetRow(TestSteps.Eta2, r => r.Hole = PHosize2); break;

            case nameof(EnableEta3Test): SetRow(TestSteps.Eta3, r => r.IsEnabled = EnableEta3Test); break;
            case nameof(EtaTime3): SetRow(TestSteps.Eta3, r => r.Time = EtaTime3); break;
            case nameof(PHosize3): SetRow(TestSteps.Eta3, r => r.Hole = PHosize3); break;

            case nameof(EnableVacTest): SetRow(TestSteps.Vac, r => r.IsEnabled = EnableVacTest); break;
            case nameof(VacTime): SetRow(TestSteps.Vac, r => r.Time = VacTime); break;
            case nameof(VacuumLo): SetRow(TestSteps.Vac, r => r.VacLo = VacuumLo); break;
            case nameof(VacuumHi): SetRow(TestSteps.Vac, r => r.VacHi = VacuumHi); break;
        }
    }

    private void SetRow(string step, Action<ModelStepRow> apply)
    {
        var row = StepRows.FirstOrDefault(r => r.Step == step);
        if (row != null) apply(row);
    }

    private void SyncFlatFromRowsCore()
    {
        var open = StepRows.FirstOrDefault(r => r.Step == TestSteps.Open);
        var eta1 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta1);
        var eta2 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta2);
        var eta3 = StepRows.FirstOrDefault(r => r.Step == TestSteps.Eta3);
        var vac = StepRows.FirstOrDefault(r => r.Step == TestSteps.Vac);

        if (open != null)
        {
            EnableOpenTest = open.IsEnabled;
            QTime = open.Time;
            OpenHosize = open.Hole;
            OpenPowerLo = open.PowerLo;
            OpenPowerHi = open.PowerHi;
            OpenCurLo = open.CurLo;
            OpenCurHi = open.CurHi;
            QLo = open.QLo;
            QHi = open.QHi;
        }
        if (eta1 != null)
        {
            EnableEta1Test = eta1.IsEnabled;
            EtaTime = eta1.Time;
            PHosize = eta1.Hole;
            P2Lo = eta1.P2Lo;
            P2Hi = eta1.P2Hi;
            EfficLo = eta1.EfficLo;
            EfficHi = eta1.EfficHi;
        }
        if (eta2 != null)
        {
            EnableEta2Test = eta2.IsEnabled;
            EtaTime2 = eta2.Time;
            PHosize2 = eta2.Hole;
        }
        if (eta3 != null)
        {
            EnableEta3Test = eta3.IsEnabled;
            EtaTime3 = eta3.Time;
            PHosize3 = eta3.Hole;
        }
        if (vac != null)
        {
            EnableVacTest = vac.IsEnabled;
            VacTime = vac.Time;
            VacuumLo = vac.VacLo;
            VacuumHi = vac.VacHi;
        }
    }

    private void RefreshStepRowLabels()
    {
        foreach (var row in StepRows)
        {
            row.Label = row.Step switch
            {
                TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
                TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
                TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
                TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
                _ => Loc.T("ChkFullClosedVac", "Full Closed Test")
            };
            string judge = Loc.F("ModelStepJudgeCount", "Judges {0}", row.JudgeCount);
            row.SubLabel = row.HasHole && row.Hole > 0
                ? $"Ø{row.Hole:0.##} · {judge}"
                : judge;
        }
    }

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

    [RelayCommand]
    public async Task QueryModelsAsync()
    {
        string? selectedName = string.IsNullOrWhiteSpace(EditingModelName)
            ? SelectedModelRow?.ModelName
            : EditingModelName;
        var list = await _repo.GetAllModelsAsync();
        Models.Clear();
        foreach (var item in list) Models.Add(item);
        SelectedModelRow = Models.FirstOrDefault(x =>
            string.Equals(x.ModelName, selectedName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> SaveModelAsync(bool allowOverwrite = false)
    {
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error); return false; }
        if (!allowOverwrite && await WouldOverwriteSavedRecipeAsync())
        {
            SetStatusNotice(
                Loc.F("MsgOverwriteModelConfirmationRequired",
                    "Recipe '{0}' already exists. Confirm overwrite before saving.",
                    ModelName.Trim()));
            return false;
        }
        if (!await PersistRecipeAsync()) return false;
        SetStatusNotice(Loc.F("MsgModelSaved", "Saved model: {0}", ModelName.Trim()));
        return true;
    }

    [RelayCommand]
    public async Task<bool> DeleteSelectedModelAsync()
    {
        if (SelectedModelRow == null) return false;
        string deletedName = SelectedModelRow.ModelName;
        int deletedId = SelectedModelRow.Id;
        var before = await _repo.GetModelByNameAsync(deletedName);
        var audit = _audit?.Create(AuditActions.DeleteModel, deletedName, before);

        try
        {
            if (!await _repo.DeleteModelWithAuditAsync(deletedId, audit))
                return false;
        }
        catch (OnlineTestSystem.Core.Services.TestConfigurationException ex)
        {
            Log.Warning(ex, "Blocked deleting last model {Model}", deletedName);
            SetStatusNotice(Loc.T("MsgDeleteLastModelBlocked", "At least one test model must remain configured."));
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Delete model {Model} failed", deletedName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        await QueryModelsAsync();
        ActiveModelName = (await _repo.GetRuntimeSettingsAsync()).ActiveModelName;
        if (string.Equals(ModelName.Trim(), deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var active = await _repo.GetActiveModelAsync();
            _isLoading = true;
            try
            {
                ApplyModelToFields(active);
                SetDirty(false);
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetStatusNotice(Loc.F("MsgModelDeleted", "Deleted model: {0}", deletedName));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    [RelayCommand]
    public async Task<bool> ActivateSelectedModelAsync()
    {
        if (SelectedModelRow == null)
        {
            SetStatusNotice(Loc.T("MsgModelSelectRequired", "Select a recipe first."));
            return false;
        }

        if (IsDirty)
        {
            SetStatusNotice(Loc.T("MsgSaveRecipeBeforeActivate",
                "Save or discard the recipe edits before activating it."));
            return false;
        }

        string modelName = SelectedModelRow.ModelName;
        if (string.Equals(modelName, ActiveModelName, StringComparison.OrdinalIgnoreCase))
        {
            SetStatusNotice(Loc.F("MsgModelAlreadyActive", "Recipe '{0}' is already active.", modelName));
            return false;
        }

        var before = await _repo.GetRuntimeSettingsAsync();
        var after = await _repo.GetRuntimeSettingsAsync();
        after.ActiveModelName = modelName;
        var audit = _audit?.Create(AuditActions.ActivateModel, modelName, before, after);

        try
        {
            await _repo.ActivateModelWithAuditAsync(modelName, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Activate model {Model} failed", modelName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        ActiveModelName = modelName;
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        SetStatusNotice(Loc.F("MsgModelSelected", "Selected active model: {0}", modelName));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    public bool LoadSelectedModelForEditing(bool discardUnsavedChanges = false)
    {
        if (SelectedModelRow == null) return false;
        if (IsDirty && !discardUnsavedChanges) return false;
        if (!IsDirty
            && string.Equals(EditingModelName, SelectedModelRow.ModelName, StringComparison.OrdinalIgnoreCase))
            return true;

        _isLoading = true;
        try
        {
            ApplyModelToFields(SelectedModelRow);
            SetDirty(false);
        }
        finally
        {
            _isLoading = false;
        }

        SetStatusNotice(Loc.F(
            "MsgModelLoadedForEditing",
            "Loaded '{0}' for editing. Active production recipe remains '{1}'.",
            EditingModelName,
            ActiveModelName));
        return true;
    }

    public void RestoreSelectionToEditingModel()
    {
        var editing = Models.FirstOrDefault(x =>
            string.Equals(x.ModelName, EditingModelName, StringComparison.OrdinalIgnoreCase));
        SelectedModelRow = editing;
    }

    public async Task DiscardChangesAsync() => await LoadAsync();

    public async Task<bool> DiscardEditingChangesAsync()
    {
        _isLoading = true;
        try
        {
            var model = await _repo.GetModelByNameAsync(EditingModelName)
                        ?? await _repo.GetActiveModelAsync();
            ApplyModelToFields(model);
            await QueryModelsAsync();
            SetDirty(false);
        }
        finally
        {
            _isLoading = false;
        }

        SetStatusNotice(Loc.F("MsgRecipeChangesDiscarded", "Discarded unsaved changes to '{0}'.", EditingModelName));
        return true;
    }

    public string CopyForNew()
    {
        string sourceName = string.IsNullOrWhiteSpace(EditingModelName)
            ? ModelName.Trim()
            : EditingModelName;
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "MODEL";

        string candidate = sourceName + "-COPY";
        int suffix = 2;
        while (Models.Any(x => string.Equals(x.ModelName, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{sourceName}-COPY-{suffix++}";

        SelectedModelRow = null;
        ModelName = candidate;
        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeCopiedForNew",
            "Copied recipe values to '{0}'. Edit the name and save to create it.",
            candidate));
        return candidate;
    }

    /// <summary>
    /// 从实体默认值起一份空白配方。
    /// 与 <see cref="CopyForNew"/> 的区别：复制会把当前配方的全部限值与口径一起带过去，
    /// 空白新建则回到默认值（默认只启用全开与全闭），适合从零配一个新机种。
    /// </summary>
    public string NewBlankRecipe()
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ApplyModelToFields(new VacuumModelSetting());
            EditingModelName = string.Empty;
        }
        finally
        {
            _isLoading = prevLoading;
        }

        SelectedModelRow = null;

        string candidate = "NEW-RECIPE";
        int suffix = 2;
        while (Models.Any(x => string.Equals(x.ModelName, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"NEW-RECIPE-{suffix++}";
        ModelName = candidate;

        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeStartedBlank",
            "Started a blank recipe '{0}'. Fill it in and save to create it.",
            candidate));
        return candidate;
    }

    // ── 限值复制 ───────────────────────────────────────────────────────
    // 效率 1/2/3 往往只有孔径不同、六组限值是同一套，逐格重填要 18 个数字。

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyLimits))]
    private ModelStepRow? _limitCopySource;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyLimits))]
    private ModelStepRow? _limitCopyTarget;

    public bool CanCopyLimits =>
        LimitCopySource != null
        && LimitCopyTarget != null
        && !ReferenceEquals(LimitCopySource, LimitCopyTarget);

    /// <summary>把源步骤的六组限值与判定开关拷到目标步骤（启用/时长/孔径不动）。</summary>
    [RelayCommand]
    public void CopyLimits()
    {
        if (!CanCopyLimits) return;

        var source = LimitCopySource!;
        var target = LimitCopyTarget!;
        target.CopyLimitsFrom(source);

        // 行属性变化不经过 VM 的 PropertyChanged，脏标记要手动置。
        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgLimitsCopied",
            "Copied limits from '{0}' to '{1}'.",
            source.Label,
            target.Label));
    }

    private void PopulateCalibrationOptions()
    {
        CalibrationOptions.Add(new CalibrationOption(AutoCalibrationKey, Loc.T("CalibAuto", "Auto (by measured voltage)")));
        CalibrationOptions.Add(new CalibrationOption("Amend3a", "Amend3a (>150 V)"));
        CalibrationOptions.Add(new CalibrationOption("Amend3b", "Amend3b (≤150 V)"));
    }

    /// <summary>
    /// 语言切换后重算下拉文案。ComboBox 用 Label 显示，文本在构造时就固化了，
    /// 不重建的话切到德文后下拉还是旧语言（要重开页面才更新）。
    /// 重建会短暂清空 ItemsSource，因此要恢复选中项，并且不能把它记成用户改动。
    /// </summary>
    public void RefreshCalibrationOptionLabels()
    {
        string selected = CalibrationProfileKey;
        bool wasDirty = IsDirty;

        CalibrationOptions.Clear();
        PopulateCalibrationOptions();

        CalibrationProfileKey = selected;
        SetDirty(wasDirty);
    }

    /// <summary>
    /// 记录最近一次操作的结果文案，供页面弹 toast 用。
    /// 状态栏已不再重复显示同一条消息（成功/失败/校验错误一律走 toast），
    /// 所以这里不需要成败画刷。
    /// </summary>
    private void SetStatusNotice(string message) => StatusNotice = message;

    private async Task<bool> PersistRecipeAsync()
    {
        var model = BuildModelFromFields();
        var beforeModel = await _repo.GetModelByNameAsync(model.ModelName);
        if (beforeModel != null)
            model.ModelName = beforeModel.ModelName;
        var audits = new List<AuditEntry>();
        if (_audit != null)
            audits.Add(_audit.Create(AuditActions.SaveModel, model.ModelName, beforeModel, model));

        try
        {
            await _repo.SaveModelConfigurationAsync(model, audits);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save recipe configuration failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        EditingModelName = model.ModelName;
        await QueryModelsAsync();
        if (SelectedModelRow != null)
        {
            _isLoading = true;
            try
            {
                ApplyModelToFields(SelectedModelRow);
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetDirty(false);

        if (_audit != null && audits.Count > 0)
            await _audit.AnchorAsync(audits[^1]);
        return true;
    }

    private async Task<bool> WouldOverwriteSavedRecipeAsync()
    {
        string targetName = ModelName.Trim();
        if (string.IsNullOrWhiteSpace(targetName)
            || string.Equals(targetName, EditingModelName, StringComparison.OrdinalIgnoreCase))
            return false;

        return await _repo.GetModelByNameAsync(targetName) != null;
    }

    private void SetDirty(bool value)
    {
        if (IsDirty == value) return;
        IsDirty = value;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
    }

    public async Task<LegacyImportResult> ImportLegacyAsync(string folderPath)
    {
        var result = await _importer.ImportFromLegacyDirectoryAsync(folderPath);
        await LoadAsync();
        return result;
    }
}
