using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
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
    }

    [ObservableProperty] private string _activeModelName = string.Empty;
    partial void OnActiveModelNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        OnPropertyChanged(nameof(IsSelectedModelActive));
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
    [ObservableProperty] private bool _unitIsLiterPerSec = true;    public bool UnitIsM3PerMin
    {
        get => !UnitIsLiterPerSec;
        set
        {
            if (UnitIsLiterPerSec != !value)
            {
                UnitIsLiterPerSec = !value;
                OnPropertyChanged(nameof(UnitIsM3PerMin));
                OnPropertyChanged(nameof(FlowUnitLabel));
            }
        }
    }
    public string FlowUnitLabel => UnitIsLiterPerSec ? "L/s" : "m³/min";

    partial void OnUnitIsLiterPerSecChanged(bool value)
    {
        OnPropertyChanged(nameof(UnitIsM3PerMin));
        OnPropertyChanged(nameof(FlowUnitLabel));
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

    public sealed record CalibrationOption(string Key, string Label);

    [ObservableProperty] private bool _legacyDivideMaxHBy3 = true;

    // 报告与标签（随配方保存）
    [ObservableProperty] private double _labelWidthMm = 60;
    [ObservableProperty] private double _labelHeightMm = 40;
    [ObservableProperty] private bool _autoPrintLabel;

    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private Brush _statusNoticeBrush = Brushes.Gray;

    private bool _isLoading;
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
                nameof(ModelFilter) or nameof(SelectedModelRow) or nameof(CanEditModels) or nameof(StatusNotice) or nameof(StatusNoticeBrush) or
                nameof(ActiveModelName) or nameof(EditingModelName) or
                nameof(CanActivateSelectedModel) or nameof(IsSelectedModelActive) or
                nameof(FlowUnitLabel) or nameof(UnitIsM3PerMin) or
                nameof(EstimatedTestDurationSeconds) or nameof(EstimatedTestDurationText) or
                nameof(IsDirty)))
            {
                SetDirty(true);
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
        AddTime = DateTime.Now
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
        if (!double.IsFinite(OpenHosize) || OpenHosize <= 0
            || !double.IsFinite(PHosize) || PHosize <= 0)
        {
            error = Loc.T("ValAperture", "Open Aperture and Efficiency1 Hole must be greater than 0.");
            return false;
        }
        if (EnableEta2Test
            && (EtaTime2 < 1 || !double.IsFinite(PHosize2) || PHosize2 <= 0))
        {
            error = Loc.T("ValEta2Settings", "Efficiency 2 test time must be at least 1s and its hole must be greater than 0.");
            return false;
        }
        if (EnableEta3Test
            && (EtaTime3 < 1 || !double.IsFinite(PHosize3) || PHosize3 <= 0))
        {
            error = Loc.T("ValEta3Settings", "Efficiency 3 test time must be at least 1s and its hole must be greater than 0.");
            return false;
        }
        if (QTime < 1 || EtaTime < 1 || VacTime < 1 || NgTime < 0)
        {
            error = Loc.T("ValTestTimes", "Test times must be >= 1s and Alarm Duration >= 0s.");
            return false;
        }
        if (IsInvalidRange(OpenPowerLo, OpenPowerHi)
            || IsInvalidRange(QLo, QHi)
            || IsInvalidRange(OpenCurLo, OpenCurHi)
            || IsInvalidRange(P2Lo, P2Hi)
            || IsInvalidRange(EfficLo, EfficHi)
            || IsInvalidRange(VacuumLo, VacuumHi))
        {
            error = Loc.T("ValLimits", "Lower limit (Lo) cannot exceed upper limit (Hi).");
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
        OnPropertyChanged(nameof(EstimatedTestDurationText));
        RefreshCalibrationOptionLabels();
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
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error, isError: true); return false; }
        if (!allowOverwrite && await WouldOverwriteSavedRecipeAsync())
        {
            SetStatusNotice(
                Loc.F("MsgOverwriteModelConfirmationRequired",
                    "Recipe '{0}' already exists. Confirm overwrite before saving.",
                    ModelName.Trim()),
                isError: true);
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
            SetStatusNotice(Loc.T("MsgDeleteLastModelBlocked", "At least one test model must remain configured."), isError: true);
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Delete model {Model} failed", deletedName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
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
            SetStatusNotice(Loc.T("MsgModelSelectRequired", "Select a recipe first."), isError: true);
            return false;
        }

        if (IsDirty)
        {
            SetStatusNotice(Loc.T("MsgSaveRecipeBeforeActivate",
                "Save or discard the recipe edits before activating it."), isError: true);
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
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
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

    public void ShowValidationNotice(string message) => SetStatusNotice(message, isError: true);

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

    private static Brush OkBrush => ThemeBrush.Get("Brush.Pass", 0xFF0072B2);
    private static Brush ErrorBrush => ThemeBrush.Get("Brush.Fail", 0xFFD55E00);

    private void SetStatusNotice(string message, bool isError = false)
    {
        StatusNotice = message;
        StatusNoticeBrush = isError ? ErrorBrush : OkBrush;
    }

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
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message), isError: true);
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
    }

    public async Task<LegacyImportResult> ImportLegacyAsync(string folderPath)
    {
        var result = await _importer.ImportFromLegacyDirectoryAsync(folderPath);
        await LoadAsync();
        return result;
    }
}
