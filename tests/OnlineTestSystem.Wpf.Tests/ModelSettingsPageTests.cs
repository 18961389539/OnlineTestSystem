using System.Globalization;
using System.IO;
using System.Windows;
using ClosedXML.Excel;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Converters;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 配方页回归：v2 把「测试项开关 / 真空口径 / DC 缩放 / 条形码 / 标签尺寸 / 标定档绑定」
/// 从全局设置搬到配方后，页面必须真的能把它们实例化出来。
/// 这类资源键或绑定写错时不会编译报错（DynamicResource 缺失只是空白），只能靠加载页面发现。
/// </summary>
[Collection(WpfCollection.Name)]
public class ModelSettingsPageTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public ModelSettingsPageTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_model_page_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "model.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    [Fact]
    public Task Page_LoadsRecipeScopedTestCaliberAndLabelControls()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);

            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            // 工作台式布局所有字段一屏可见，不再需要切换页签才能实例化控件
            Assert.Empty(Descendants(page).OfType<TabControl>());

            // v3：步骤行由 ItemsControl 生成，没有 x:Name，断言走行模型
            var eta2Row = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            var eta3Row = vm.StepRows.Single(r => r.Step == TestSteps.Eta3);
            Assert.False(eta2Row.IsEnabled);
            Assert.False(eta3Row.IsEnabled);
            Assert.False(eta2Row.IsRowEditable);
            Assert.False(eta3Row.IsRowEditable);

            // 六组限值随步骤独立：每行都必须带一整套
            Assert.Equal(TestSteps.All.Length, vm.StepRows.Count);
            Assert.All(vm.StepRows, r => Assert.NotNull(r.ToLimit()));

            // 旧版电压口径：页面不再提供 Amend3a/Amend3b 标定档下拉，统一使用标定页的一套系数。
            Assert.DoesNotContain(Descendants(page).OfType<RadioButton>(),
                r => r.Content?.ToString()?.Contains("Amend3", StringComparison.OrdinalIgnoreCase) == true);

            // 种子机型默认启用全开与真空、口径为 ÷3、标签 60×40
            Assert.True(vm.EnableOpenTest);
            Assert.True(vm.EnableVacTest);
            Assert.True(vm.LegacyDivideMaxHBy3);
            Assert.Equal(60, vm.LabelWidthMm);
            Assert.Equal(40, vm.LabelHeightMm);
        });

    [Fact]
    public Task Validate_StepRequirements_NoCalibrationProfileSelectionNeeded()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await Task.CompletedTask;

            // 只填校验必需的最小字段，不落库：这条用例验证的是前端校验本身
            vm.ModelName = "CAL-VALIDATION";
            vm.RotateVol = 220;
            vm.OpenHosize = 50;
            vm.PHosize = 19;
            vm.QTime = 1;
            vm.EtaTime = 1;
            vm.VacTime = 1;
            vm.NgTime = 0;
            vm.EnableOpenTest = true;

            Assert.True(vm.ValidateModelFields(out _));

            vm.EnableEta2Test = true;
            vm.EtaTime2 = 0;
            vm.PHosize2 = 0;
            Assert.False(vm.ValidateModelFields(out _));
            vm.EtaTime2 = 1;
            vm.PHosize2 = 16;
            Assert.True(vm.ValidateModelFields(out _));

            vm.EnableEta3Test = true;
            vm.EtaTime3 = 0;
            vm.PHosize3 = 0;
            Assert.False(vm.ValidateModelFields(out _));
            vm.EtaTime3 = 1;
            vm.PHosize3 = 23;
            Assert.True(vm.ValidateModelFields(out _));
        });

    [Fact]
    public Task OrificePlateThickness_LoadsBuildsValidatesAndMarksDirty()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            // 默认 2.0 mm；修改后进入配方并标脏
            Assert.Equal(2.0, vm.OrificePlateThicknessMm);
            Assert.False(vm.IsDirty);
            vm.OrificePlateThicknessMm = 3.5;
            Assert.True(vm.IsDirty);
            Assert.Equal(3.5, vm.BuildModelFromFields().OrificePlateThicknessMm);

            // 必须大于 0
            vm.OrificePlateThicknessMm = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.OrificePlateThicknessMm));
            Assert.False(vm.ValidateModelFields(out _));
            vm.OrificePlateThicknessMm = -1;
            Assert.False(vm.ValidateModelFields(out _));
            vm.OrificePlateThicknessMm = 3.5;
            Assert.True(vm.ValidateModelFields(out _));

            // 载入已有配方时回填
            var loaded = new VacuumModelSetting { ModelName = "THICK", OrificePlateThicknessMm = 4.25 };
            vm.ApplyModelToFields(loaded);
            Assert.Equal(4.25, vm.OrificePlateThicknessMm);
            Assert.Equal(4.25, vm.BuildModelFromFields().OrificePlateThicknessMm);
        });

    [Fact]
    public Task RefreshLocalizedText_DoesNotDirtyRecipe_WithUnifiedCalibration()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            bool dirtyBefore = vm.IsDirty;

            vm.RefreshLocalizedText();

            Assert.Equal(dirtyBefore, vm.IsDirty);
            Assert.Equal(CalibrationProfile.BoxBProfileKey, vm.BuildModelFromFields().CalibrationProfileKey);
        });

    [Fact]
    public Task BoxSelection_BindsRecipeToIecBoxBOrAstmBoxA()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.True(vm.SelectedTestBox == TestBox.B);
            Assert.Equal(CalibrationProfile.BoxBProfileKey, vm.BuildModelFromFields().CalibrationProfileKey);

            vm.BoxTypeIndex = 1;
            Assert.Equal(TestBox.A, vm.SelectedTestBox);
            Assert.Equal(CalibrationProfile.BoxAProfileKey, vm.BuildModelFromFields().CalibrationProfileKey);

            // 加载旧配方：空键 + 美标应回退显示 A 箱；保存后写成规范键 BoxA。
            var oldUs = new VacuumModelSetting
            {
                ModelName = "OLD-US",
                Standard = TestStandard.US,
                CalibrationProfileKey = string.Empty,
                EnableOpenTest = true,
                OpenHosize = 50,
                QTime = 5
            };
            await repo.SaveOrUpdateModelAsync(oldUs);
            await vm.LoadAsync();
            vm.ApplyModelToFields(vm.Models.Single(m => m.ModelName == "OLD-US"));
            Assert.Equal(TestBox.A, vm.SelectedTestBox);
            Assert.Equal(CalibrationProfile.BoxAProfileKey, vm.BuildModelFromFields().CalibrationProfileKey);
        });

    [Fact]
    public Task BuildModelFromFields_KeepsTestCaliberOnTheRecipe()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.EnableEta1Test = true;
            vm.LegacyDivideMaxHBy3 = false;
            vm.LabelWidthMm = 80;
            vm.LabelHeightMm = 50;
            vm.AutoPrintLabel = true;
            vm.UseBarcode = true;
            vm.EnableEta2Test = true;
            vm.EtaTime2 = 8;
            vm.PHosize2 = 16;
            vm.EnableEta3Test = true;
            vm.EtaTime3 = 9;
            vm.PHosize3 = 23;
            vm.P3Lo = 50;
            vm.P3Hi = 750;

            var model = vm.BuildModelFromFields();
            Assert.True(model.EnableEta1Test);
            Assert.False(model.LegacyDivideMaxHBy3);
            Assert.Equal(80, model.LabelWidthMm);
            Assert.Equal(50, model.LabelHeightMm);
            Assert.True(model.AutoPrintLabel);
            Assert.True(model.UseBarcode);
            // 旧程序口径：配方按箱型绑定标定档（默认 CN 标准 → B 箱 / IEC62885-2）。
            Assert.Equal(CalibrationProfile.BoxBProfileKey, model.CalibrationProfileKey);
            Assert.True(model.EnableEta2Test);
            Assert.Equal(8, model.EtaTime2);
            Assert.Equal(16, model.PHosize2);
            Assert.True(model.EnableEta3Test);
            Assert.Equal(9, model.EtaTime3);
            Assert.Equal(23, model.PHosize3);
            Assert.Equal(50, model.P3Lo);
            Assert.Equal(750, model.P3Hi);

            await repo.SaveOrUpdateModelAsync(model);
            await using (var db = await _factory.CreateDbContextAsync())
            {
                var saved = await db.VacuumSettings.AsNoTracking()
                    .FirstAsync(x => x.ModelName == model.ModelName);
                Assert.Equal(CalibrationProfile.BoxBProfileKey, saved.CalibrationProfileKey);
                Assert.Equal(80, saved.LabelWidthMm);
            }
        });

    /// <summary>电池产品自动切直流；额定电压范围自动取中值作为试验电压；字段随配方落库。</summary>
    [Fact]
    public Task ModelSettings_BatteryVoltageRange()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(vm.IsBatteryProduct);
            Assert.Equal(0, vm.PowerSupplyTypeIndex);

            vm.IsBatteryProduct = true;
            Assert.Equal(1, vm.PowerSupplyTypeIndex);
            Assert.True(vm.ValidateModelFields(out _));

            // 旧版电压口径下配方级电压范围仅作历史字段保留，不再拦截保存；
            // 上下限都填后仍自动取中值回填 RotateVol（兼容历史快照/工艺卡）。
            vm.RatedVoltageMin = 220;
            Assert.True(vm.ValidateModelFields(out _));
            vm.RatedVoltageMax = 240;
            Assert.True(vm.ValidateModelFields(out _));
            Assert.Equal(230, vm.RotateVol);

            var model = vm.BuildModelFromFields();
            Assert.True(model.IsBatteryProduct);
            Assert.Equal(220, model.RatedVoltageMin);
            Assert.Equal(240, model.RatedVoltageMax);
            Assert.Equal(230, model.RotateVol);
            Assert.Equal(PowerSupplyType.Dc, model.PowerSupplyType);

            await repo.SaveOrUpdateModelAsync(model);
            var saved = await repo.GetModelByNameAsync(model.ModelName);
            Assert.NotNull(saved);
            Assert.True(saved!.IsBatteryProduct);
            Assert.Equal(230, saved.RotateVol);
            Assert.Equal(220, saved.RatedVoltageMin);
            Assert.Equal(240, saved.RatedVoltageMax);
        });

    [Fact]
    public Task ModelAndSystemSettings_SaveAndDirtyStateAreIndependent()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var modelVm = new ModelSettingsViewModel(repo);
            var systemVm = new SystemSettingsViewModel(repo);
            await modelVm.LoadAsync();
            await systemVm.LoadAsync();

            double savedQHi = modelVm.QHi;
            modelVm.QHi = savedQHi + 1;
            systemVm.Com4I4D = "COM9";

            Assert.True(modelVm.IsDirty);
            Assert.True(systemVm.IsDirty);
            Assert.True(await modelVm.SaveModelAsync());

            var runtimeAfterRecipeSave = await repo.GetRuntimeSettingsAsync();
            Assert.False(modelVm.IsDirty);
            Assert.True(systemVm.IsDirty);
            Assert.Equal("COM1", runtimeAfterRecipeSave.Com4I4D);
            Assert.False(runtimeAfterRecipeSave.UseMockHardware);
            Assert.Equal(savedQHi + 1,
                (await repo.GetModelByNameAsync(modelVm.ModelName))!.QHi);

            modelVm.QHi = savedQHi + 2;
            Assert.True(modelVm.IsDirty);
            Assert.True(await systemVm.SaveAsync());

            var runtimeAfterSystemSave = await repo.GetRuntimeSettingsAsync();
            Assert.False(systemVm.IsDirty);
            Assert.True(modelVm.IsDirty);
            Assert.Equal("COM9", runtimeAfterSystemSave.Com4I4D);
            Assert.False(runtimeAfterSystemSave.UseMockHardware);
            Assert.Equal(savedQHi + 1,
                (await repo.GetModelByNameAsync(modelVm.ModelName))!.QHi);

            await modelVm.DiscardChangesAsync();
            Assert.Equal(savedQHi + 1, modelVm.QHi);
            Assert.False(modelVm.IsDirty);

            systemVm.LabelPrinterName = "Temporary printer";
            await systemVm.DiscardChangesAsync();
            Assert.Equal(string.Empty, systemVm.LabelPrinterName);
            Assert.False(systemVm.IsDirty);
        });

    [Fact]
    public Task Page_SingleClickLoadsRecipeWithoutActivatingIt()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            string activeName = vm.ActiveModelName;
            var other = vm.Models.First(x =>
                !string.Equals(x.ModelName, activeName, StringComparison.OrdinalIgnoreCase));
            var list = Descendants(page).OfType<ListBox>().Single(x => x.Name == "RecipeList");

            Assert.False(vm.CanActivateSelectedModel);
            list.SelectedItem = other;

            Assert.Equal(other.ModelName, vm.ModelName);
            Assert.Equal(activeName, vm.ActiveModelName);
            Assert.Equal(activeName, (await repo.GetRuntimeSettingsAsync()).ActiveModelName);
            Assert.False(vm.IsDirty);
            Assert.True(vm.CanActivateSelectedModel);
        });

    [Fact]
    public Task SaveAndActivate_RequireExplicitProductionSwitch()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            string originalActive = vm.ActiveModelName;
            var other = vm.Models.First(x =>
                !string.Equals(x.ModelName, originalActive, StringComparison.OrdinalIgnoreCase));
            vm.SelectedModelRow = other;
            Assert.True(vm.LoadSelectedModelForEditing());
            Assert.Equal(originalActive, vm.ActiveModelName);

            double savedQHi = vm.QHi;
            vm.QHi = savedQHi + 7;
            Assert.True(vm.IsDirty);
            Assert.False(vm.CanActivateSelectedModel);
            Assert.False(await vm.ActivateSelectedModelAsync());
            Assert.Equal(originalActive, (await repo.GetRuntimeSettingsAsync()).ActiveModelName);

            Assert.True(await vm.SaveModelAsync());
            Assert.Equal(originalActive, vm.ActiveModelName);
            Assert.Equal(originalActive, (await repo.GetRuntimeSettingsAsync()).ActiveModelName);
            Assert.Equal(savedQHi + 7, (await repo.GetModelByNameAsync(other.ModelName))!.QHi);
            Assert.True(vm.CanActivateSelectedModel);

            Assert.True(await vm.ActivateSelectedModelAsync());
            Assert.Equal(other.ModelName, vm.ActiveModelName);
            Assert.Equal(other.ModelName, (await repo.GetRuntimeSettingsAsync()).ActiveModelName);
            Assert.False(vm.CanActivateSelectedModel);
        });

    [Fact]
    public Task CopyAndDiscard_RestoreSavedRecipeWithoutActivating()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            string sourceName = vm.ModelName;
            double sourceQHi = vm.QHi;
            string activeName = vm.ActiveModelName;
            string copyName = vm.CopyForNew();

            Assert.NotEqual(sourceName, copyName);
            Assert.Equal(copyName, vm.ModelName);
            Assert.Equal(sourceName, vm.EditingModelName);
            Assert.True(vm.IsDirty);
            Assert.Null(vm.SelectedModelRow);
            Assert.Null(await repo.GetModelByNameAsync(copyName));
            Assert.Equal(activeName, vm.ActiveModelName);

            vm.QHi = sourceQHi + 11;
            Assert.True(await vm.DiscardEditingChangesAsync());

            Assert.Equal(sourceName, vm.ModelName);
            Assert.Equal(sourceName, vm.EditingModelName);
            Assert.Equal(sourceQHi, vm.QHi);
            Assert.False(vm.IsDirty);
            Assert.Equal(sourceName, vm.SelectedModelRow?.ModelName);
            Assert.Equal(activeName, (await repo.GetRuntimeSettingsAsync()).ActiveModelName);
        });

    [Fact]
    public Task SavingUnderAnotherExistingName_RequiresOverwriteApproval()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var target = vm.Models.First(x =>
                !string.Equals(x.ModelName, vm.EditingModelName, StringComparison.OrdinalIgnoreCase));
            double targetQHi = target.QHi;
            vm.ModelName = target.ModelName.ToLowerInvariant();
            vm.QHi = targetQHi + 13;

            Assert.True(vm.WillOverwriteAnotherRecipe);
            Assert.False(await vm.SaveModelAsync());
            Assert.Equal(targetQHi, (await repo.GetModelByNameAsync(target.ModelName))!.QHi);

            Assert.True(await vm.SaveModelAsync(allowOverwrite: true));
            Assert.Equal(targetQHi + 13, (await repo.GetModelByNameAsync(target.ModelName))!.QHi);
            Assert.Equal(target.ModelName, vm.ModelName);
            Assert.Equal(2, vm.Models.Count);
            Assert.False(vm.WillOverwriteAnotherRecipe);
        });

    [Fact]
    public Task Page_ValidatesNumericInputsBeforeTheyReachTheViewModel()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            // 旧版电压口径：配方级电压输入框已隐藏（试验电压在系统设置统一配置），
            // 这里用仍可见的整数输入框验证 NumericValidationRule 仍把非法文本拦在 ViewModel 之外。
            var lineBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "LineNum");
            int savedLine = vm.LineNum;

            lineBox.Text = "not-a-number";
            Assert.True(Validation.GetHasError(lineBox));
            Assert.True(page.HasInvalidInputs());
            Assert.Equal(savedLine, vm.LineNum);

            lineBox.Text = "0";
            Assert.True(Validation.GetHasError(lineBox));
            Assert.Equal(savedLine, vm.LineNum);

            lineBox.Text = "2";
            Assert.False(Validation.GetHasError(lineBox));
            Assert.False(page.HasInvalidInputs());
            Assert.Equal(2, vm.LineNum);

            // v3：限值输入框在 RangeCell 里（绑定的是 LowerText/UpperText），
            // 非数字必须被单元格自带的校验规则拦在 ViewModel 之外。
            var rangeCell = VisualDescendants(page).OfType<RangeCell>().First();
            var innerBox = VisualDescendants(rangeCell).OfType<TextBox>().First();
            innerBox.Text = "abc";
            Assert.True(Validation.GetHasError(innerBox));
            Assert.True(page.HasInvalidInputs());

            // 跨字段的大小关系（下限 > 上限）由 ViewModel 在保存前统一校验
            var openRow = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            openRow.PowerLo = 900;
            openRow.PowerHi = 100;
            Assert.False(vm.ValidateModelFields(out string rangeError));
            Assert.Contains(openRow.Label, rangeError);
            openRow.PowerLo = 0;
            openRow.PowerHi = 800;
            Assert.True(vm.ValidateModelFields(out _));
        });

    /// <summary>
    /// 合法输入框的常态描边必须是普通 Outline，不能是错误红；只有 Validation.HasError 时才转红。
    /// 回归背景：基础信息区曾把所有 TextBox 的默认 BorderBrush 无条件设为 Danger，
    /// 7 个合法字段整张表单常亮红框，真正的校验错误反而失去警示意义。
    /// </summary>
    [Fact]
    public Task Page_ValidInputsUseNormalOutline_OnlyInvalidInputTurnsDanger()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var outline = (Brush)Application.Current.FindResource("Brush.Outline");
            var danger = (Brush)Application.Current.FindResource("Brush.Danger");

            var modelNameBox = VisualDescendants(page).OfType<TextBox>()
                .Single(box => box.Name == "ModelNameBox");
            Assert.False(Validation.GetHasError(modelNameBox));
            Assert.Equal(outline, modelNameBox.BorderBrush);

            var rotateBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "RotateVol");
            Assert.False(Validation.GetHasError(rotateBox));
            Assert.Equal(outline, rotateBox.BorderBrush);

            rotateBox.Text = "not-a-number";
            page.UpdateLayout();
            Assert.True(Validation.GetHasError(rotateBox));
            Assert.Equal(danger, rotateBox.BorderBrush);

            rotateBox.Text = 225.5.ToString(CultureInfo.InvariantCulture);
            page.UpdateLayout();
            Assert.False(Validation.GetHasError(rotateBox));
            Assert.Equal(outline, rotateBox.BorderBrush);
        });

    /// <summary>
    /// 判定项开关：取消勾选后必须写进配方的 JudgedItems，并且能原样读回；
    /// 默认值（与步骤能力一致）存空串，避免升级后所有配方都被写上一串冗余配置。
    /// </summary>
    [Fact]
    public Task StepJudgedItems_TogglePersistsAndRoundTrips()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var eta2 = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            Assert.Equal(TestSteps.JudgeCount(TestSteps.Eta2), eta2.JudgeCount);
            // 默认集存空串
            Assert.Equal(string.Empty,
                vm.BuildModelFromFields().StepLimits.Single(x => x.Step == TestSteps.Eta2).JudgedItems);

            eta2.JudgesVacuum = false;
            eta2.JudgesFlow = false;
            Assert.Equal(4, eta2.JudgeCount);

            var model = vm.BuildModelFromFields();
            var limit = model.StepLimits.Single(x => x.Step == TestSteps.Eta2);
            Assert.DoesNotContain(JudgeItemKeys.Vacuum, TestSteps.ParseItems(limit.JudgedItems));
            Assert.DoesNotContain(JudgeItemKeys.Flow, TestSteps.ParseItems(limit.JudgedItems));

            await repo.SaveOrUpdateModelAsync(model);
            var saved = await repo.GetModelByNameAsync(model.ModelName);
            Assert.NotNull(saved);
            var savedEta2 = saved!.GetStepLimit(TestSteps.Eta2);
            Assert.False(savedEta2.IsJudged(JudgeItemKeys.Vacuum));
            Assert.False(savedEta2.IsJudged(JudgeItemKeys.Flow));
            Assert.True(savedEta2.IsJudged(JudgeItemKeys.InletPower));
        });

    /// <summary>
    /// 步骤顺序：上移/下移要真的改表格顺序、写进配方，并且能原样读回。
    /// 默认顺序存空串，避免升级后每个配方都被写上一串冗余顺序。
    /// </summary>
    [Fact]
    public Task StepOrder_MoveDownPersistsAndRoundTrips()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.Equal(TestSteps.All, vm.StepRows.Select(r => r.Step).ToArray());
            Assert.Equal(string.Empty, vm.BuildModelFromFields().StepOrder);

            var open = vm.StepRows[0];
            Assert.False(open.CanMoveUp);
            Assert.True(open.CanMoveDown);

            vm.MoveStepDownCommand.Execute(open);
            Assert.Equal(TestSteps.Eta1, vm.StepRows[0].Step);
            Assert.Equal(TestSteps.Open, vm.StepRows[1].Step);
            Assert.True(vm.IsDirty);
            // 换到第一行的是效率1，它不能再上移；被下移的全开现在可以上移
            Assert.False(vm.StepRows[0].CanMoveUp);
            Assert.True(vm.StepRows[1].CanMoveUp);
            Assert.False(vm.StepRows[^1].CanMoveDown);

            var model = vm.BuildModelFromFields();
            Assert.Equal(
                $"{TestSteps.Eta1},{TestSteps.Open},{TestSteps.Eta2},{TestSteps.Eta3},{TestSteps.Vac}",
                model.StepOrder);

            await repo.SaveOrUpdateModelAsync(model);
            var saved = await repo.GetModelByNameAsync(model.ModelName);
            Assert.NotNull(saved);
            Assert.Equal(model.StepOrder, saved!.StepOrder);
            Assert.Equal(TestSteps.Eta1, saved.EffectiveStepOrder[0]);
        });

    [Fact]
    public Task StepOrder_BadgesAndFlowStripFollowReorderAndReset()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);

            // 构造期会刷一遍标签与序号，这些是派生值，不能把刚打开的配方标成「未保存」
            Assert.False(vm.IsDirty);
            await vm.LoadAsync();
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, vm.StepRows.Select(r => r.OrderNo).ToArray());
            Assert.True(vm.StepRows[^1].IsLastInFlow);
            Assert.False(vm.StepRows[0].IsLastInFlow);
            Assert.False(vm.HasCustomStepOrder);

            // 下移全开：序号重排、流程文本同步、标记为已自定义
            var open = vm.StepRows[0];
            vm.MoveStepDownCommand.Execute(open);
            Assert.Equal(TestSteps.Eta1, vm.StepRows[0].Step);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, vm.StepRows.Select(r => r.OrderNo).ToArray());
            Assert.Equal(1, vm.StepRows[0].OrderNo);
            Assert.Equal(2, vm.StepRows[1].OrderNo);
            Assert.True(vm.HasCustomStepOrder);

            // 流程文本按「序号. 名称」拼，停用的步骤用方括号包住（夹具里效率档默认停用）
            Assert.Equal(
                string.Join(" -> ", vm.StepRows.Select(r =>
                    r.IsEnabled ? $"{r.OrderNo}. {r.Label}" : $"{r.OrderNo}. [{r.Label}]")),
                vm.FlowOrderText);

            // 切换启用状态，流程文本立刻跟着变
            var flipped = vm.StepRows[1];
            flipped.IsEnabled = false;
            Assert.Contains($"{flipped.OrderNo}. [{flipped.Label}]", vm.FlowOrderText);
            flipped.IsEnabled = true;
            Assert.Contains($"{flipped.OrderNo}. {flipped.Label}", vm.FlowOrderText);
            Assert.DoesNotContain($"{flipped.OrderNo}. [{flipped.Label}]", vm.FlowOrderText);

            // 恢复默认顺序：行序、序号、自定义标记全部回退
            vm.ResetStepOrderCommand.Execute(null);
            Assert.Equal(TestSteps.All, vm.StepRows.Select(r => r.Step).ToArray());
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, vm.StepRows.Select(r => r.OrderNo).ToArray());
            Assert.False(vm.HasCustomStepOrder);
            Assert.Equal(string.Empty, vm.BuildModelFromFields().StepOrder);
        });

    [Fact]
    public Task DryRunPlan_TracksCurrentTableAndToggles()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var enabled = vm.StepRows.Where(r => r.IsEnabled).ToList();
            Assert.Equal(enabled.Count, vm.PlanSteps.Count);
            // 预演只列会跑的步骤，并按执行先后重新编号
            Assert.Equal(enabled.Select(r => r.Label), vm.PlanSteps.Select(p => p.Label));
            Assert.Equal(Enumerable.Range(1, enabled.Count), vm.PlanSteps.Select(p => p.Order));
            Assert.True(vm.HasSkippedSteps);

            // 勾上一个原本停用的步骤，预演立刻多一步；关掉一个启用的立刻少一步
            var wasDisabled = vm.StepRows.First(r => !r.IsEnabled);
            wasDisabled.IsEnabled = true;
            Assert.Equal(enabled.Count + 1, vm.PlanSteps.Count);
            Assert.Contains(wasDisabled.Label, vm.PlanSteps.Select(p => p.Label));

            vm.StepRows.First(r => r.IsEnabled).IsEnabled = false;
            Assert.Equal(enabled.Count, vm.PlanSteps.Count);

            // 面板默认收起，点一下展开
            Assert.False(vm.ShowPlanPreview);
            vm.TogglePlanPreviewCommand.Execute(null);
            Assert.True(vm.ShowPlanPreview);
            vm.TogglePlanPreviewCommand.Execute(null);
            Assert.False(vm.ShowPlanPreview);
        });

    [Fact]
    public Task Page_ReadOnlyMode_HidesEditActionsAndDisablesForm()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var rotateBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "RotateVol");
            Assert.False(rotateBox.IsEnabled);

            var filterBox = Descendants(page).OfType<TextBox>().Single(box => box.Name == "ModelFilterBox");
            var recipeList = Descendants(page).OfType<ListBox>().Single(box => box.Name == "RecipeList");
            Assert.True(filterBox.IsEnabled);
            Assert.True(recipeList.IsEnabled);

            string[] visibleKeys = ["BtnQuery", "BtnSelect"];
            string[] hiddenKeys = ["BtnCopyRecipe", "BtnDiscardRecipe", "BtnSaveRecipe", "BtnNewRecipe"];

            foreach (var key in visibleKeys)
            {
                var label = (string)Application.Current.FindResource(key);
                var btn = Assert.Single(VisualDescendants(page).OfType<Button>().Where(b =>
                    Equals(b.Content, label) || VisualDescendants(b).OfType<TextBlock>().Any(t => t.Text == label)));
                Assert.Equal(Visibility.Visible, btn.Visibility);
            }

            foreach (var key in hiddenKeys)
            {
                var label = (string)Application.Current.FindResource(key);
                var btn = Assert.Single(VisualDescendants(page).OfType<Button>().Where(b =>
                    Equals(b.Content, label) || VisualDescendants(b).OfType<TextBlock>().Any(t => t.Text == label)));
                Assert.Equal(Visibility.Collapsed, btn.Visibility);
            }

            // 删除等编辑类动作收进「···」：只读用户打开菜单时不应出现。
            var more = Assert.Single(VisualDescendants(page).OfType<Button>().Where(b => Equals(b.Tag, "MoreActions")));
            Assert.Equal(Visibility.Visible, more.Visibility);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(more.ContextMenu);

            var headers = more.ContextMenu!.Items.OfType<MenuItem>()
                .Select(item => item.Header?.ToString() ?? string.Empty)
                .ToList();
            Assert.DoesNotContain((string)Application.Current.FindResource("BtnDelete"), headers);
            Assert.Contains((string)Application.Current.FindResource("BtnExportRecipe"), headers);
        });

    [Fact]
    public Task Page_IgnoresDisabledStepPlaceholdersButValidatesThemWhenEnabled()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;
            vm.EnableEta2Test = false;
            vm.EtaTime2 = 0;
            vm.PHosize2 = 0;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var eta2Row = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            Assert.False(eta2Row.IsRowEditable);
            Assert.False(page.HasInvalidInputs());

            vm.EnableEta2Test = true;
            page.UpdateLayout();
            Assert.True(eta2Row.IsRowEditable);
            // 整机字段与分步行双向同步：置 0 后校验必须拦住
            Assert.Equal(0, eta2Row.Time);
            Assert.False(vm.ValidateModelFields(out _));
            Assert.True(page.HasInvalidInputs());

            vm.EtaTime2 = 1;
            vm.PHosize2 = 16;
            page.UpdateLayout();
            Assert.True(vm.ValidateModelFields(out _));
            Assert.False(page.HasInvalidInputs());
        });

    [Fact]
    public Task Page_RecipeListShowsActiveRecipeAndConfigurationSummary()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var list = Descendants(page).OfType<ListBox>().Single(x => x.Name == "RecipeList");
            var summaryParameters = VisualDescendants(list)
                .OfType<TextBlock>()
                .SelectMany(block => new[] { BindingOperations.GetBinding(block, TextBlock.TextProperty) }
                    .Concat(BindingOperations.GetMultiBinding(block, TextBlock.TextProperty)?.Bindings
                            .OfType<Binding>() ?? Enumerable.Empty<Binding>()))
                .Where(binding => binding?.Converter is RecipeTableSummaryConverter)
                .Select(binding => binding!.ConverterParameter?.ToString())
                .ToHashSet();
            Assert.True(new[] { "Steps", "FlowUnit" }.All(summaryParameters.Contains));

            var sample = vm.Models.First();
            sample.EnableOpenTest = true;
            sample.EnableEta1Test = true;
            sample.EnableEta2Test = true;
            sample.EnableEta3Test = true;
            sample.EnableVacTest = true;
            sample.FlowUnit = FlowUnit.CubicMeterPerMinute;
            sample.UseBarcode = true;
            sample.CalibrationProfileKey = string.Empty;
            var summary = new RecipeTableSummaryConverter();
            Assert.Equal(5, summary.Convert(sample, typeof(string), "Steps", CultureInfo.InvariantCulture)!
                .ToString()!.Split(" / ").Length);
            Assert.Equal("m³/min", summary.Convert(
                sample, typeof(string), "FlowUnit", CultureInfo.InvariantCulture));
            Assert.NotEmpty(summary.Convert(
                sample, typeof(string), "Barcode", CultureInfo.InvariantCulture)!.ToString()!);
            Assert.NotEmpty(summary.Convert(
                sample, typeof(string), "Calibration", CultureInfo.InvariantCulture)!.ToString()!);

            var active = vm.Models.Single(model =>
                string.Equals(model.ModelName, vm.ActiveModelName, StringComparison.OrdinalIgnoreCase));
            var other = vm.Models.First(model =>
                !string.Equals(model.ModelName, vm.ActiveModelName, StringComparison.OrdinalIgnoreCase));
            list.SelectedItem = other;
            list.UpdateLayout();

            var activeItem = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(active));
            var activeBorder = VisualDescendants(activeItem).OfType<Border>().First();
            Assert.Equal(
                (Brush)Application.Current.FindResource("Brush.PassSurface"),
                activeBorder.Background);
            Assert.True((bool)new StringEqualsConverter().Convert(
                new object[] { active.ModelName, vm.ActiveModelName },
                typeof(bool),
                null!,
                CultureInfo.InvariantCulture));
        });

    [Fact]
    public Task Page_UsesTwoPaneWorkbenchLayout()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            Assert.Empty(Descendants(page).OfType<TabControl>());
            Assert.Empty(Descendants(page).OfType<DataGrid>());
            Assert.Empty(Descendants(page).OfType<GridSplitter>());

            var list = Descendants(page).OfType<ListBox>().Single(x => x.Name == "RecipeList");
            var editor = Descendants(page).OfType<ScrollViewer>().Single(x => x.Name == "EditorScroll");
            Assert.True(list.ActualWidth > 200 && list.ActualWidth < 400);
            Assert.True(editor.ActualHeight > 400);

            var listBounds = list.TransformToAncestor(page).TransformBounds(new Rect(list.RenderSize));
            var editorBounds = editor.TransformToAncestor(page).TransformBounds(new Rect(editor.RenderSize));
            Assert.True(editorBounds.Left >= listBounds.Right - 0.1);
        });

    [Fact]
    public Task Page_DisablesUncheckedStepInputs_TracksEstimatedDuration_AndFocusesFirstInvalidInput()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;

            vm.EnableOpenTest = true;
            vm.EnableEta1Test = true;
            vm.EnableEta2Test = false;
            vm.EnableEta3Test = false;
            vm.EnableVacTest = true;
            vm.QTime = 4;
            vm.EtaTime = 5;
            vm.VacTime = 6;
            Assert.Equal(15, vm.EstimatedTestDurationSeconds);
            Assert.Contains("15", vm.EstimatedTestDurationText);

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            Assert.Equal(15, vm.EstimatedTestDurationSeconds);

            // v3：启用/时长与分步行双向同步，行上禁用时输入框不接收编辑
            var openRow = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            var eta1Row = vm.StepRows.Single(r => r.Step == TestSteps.Eta1);
            var vacRow = vm.StepRows.Single(r => r.Step == TestSteps.Vac);
            Assert.Equal(4, openRow.Time);
            Assert.Equal(5, eta1Row.Time);
            Assert.Equal(6, vacRow.Time);
            Assert.True(openRow.IsRowEditable);

            vm.EnableOpenTest = false;
            vm.EnableEta1Test = false;
            vm.EnableVacTest = false;
            page.UpdateLayout();

            Assert.False(openRow.IsRowEditable);
            Assert.False(eta1Row.IsRowEditable);
            Assert.False(vacRow.IsRowEditable);
            Assert.Equal(0, vm.EstimatedTestDurationSeconds);

            // 下限 > 上限：限值格自己会检测（RangeCell.HasRangeError），页面必须当场拦下并
            // 定位到具体那一格——不再等到保存时才由 ViewModel 报一个只有步骤名的笼统错误。
            vm.EnableOpenTest = true;
            openRow.PowerLo = 900;
            openRow.PowerHi = 100;
            Assert.False(page.EnsureInputsValidForSave(out string uiMessage));
            Assert.Contains(openRow.Label, uiMessage);
            Assert.False(vm.ValidateModelFields(out string message));
            Assert.Contains(openRow.Label, message);
        });

    /// <summary>
    /// 配方页两条容易静默失效的绑定：
    /// 风量列头单位必须跟随配方的 L/s ↔ m³/min 开关（引擎按它选 TestQ_Ls / TestQ_M3Min 去比限值），
    /// 报警时长必须有可编辑入口（引擎用它决定不合格红灯亮多久）。
    /// 两者写错或漏绑时都不报错，只是列头写死 / 字段消失，只能靠断言发现。
    /// </summary>
    [Fact]
    public Task Page_ExposesFlowUnitHeaderAndAlarmDuration()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.UnitIsLiterPerSec = true;
            Assert.Contains("L/s", vm.FlowColumnHeader);

            vm.UnitIsM3PerMin = true;
            Assert.Contains("m³/min", vm.FlowColumnHeader);
            Assert.DoesNotContain("L/s", vm.FlowColumnHeader);

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var ngBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "NgTime");
            ngBox.Text = "5";
            Assert.Equal(5, vm.NgTime);

            await Task.CompletedTask;
        });

    /// <summary>
    /// 限值格的输入框只绑本地编辑态（LowerEdit/UpperEdit），不直接绑 double 的 VM 属性。
    /// 逐字符输入时的中间态（"2." / "2.50"）必须留在输入框里，
    /// 否则 VM 把 double 重新格式化后回写，用户就永远输不出带小数的限值。
    /// </summary>
    [Fact]
    public Task RangeCell_KeepsUserIntermediateTextWhileTypingDecimals()
        => _ui.RunAsync(async () =>
        {
            var row = new ModelStepRow(TestSteps.Open);
            var cell = new RangeCell();
            cell.SetBinding(
                RangeCell.LowerTextProperty,
                new Binding(nameof(ModelStepRow.PowerLo)) { Source = row, Mode = BindingMode.TwoWay });

            cell.Measure(new Size(200, 60));
            cell.Arrange(new Rect(0, 0, 200, 60));
            cell.UpdateLayout();

            var lowerBox = VisualDescendants(cell).OfType<TextBox>().First();

            lowerBox.Text = "2";
            Assert.Equal(2d, row.PowerLo);

            // 关键：输入小数点后，VM 侧 double 仍是 2，回写不能把 "2." 抹成 "2"
            lowerBox.Text = "2.";
            Assert.Equal("2.", lowerBox.Text);
            Assert.Equal(2d, row.PowerLo);

            // 数值语义相同（2.50 == 2.5）时保留用户原文，不做规范化覆盖
            lowerBox.Text = "2.50";
            Assert.Equal("2.50", lowerBox.Text);
            Assert.Equal(2.5d, row.PowerLo);

            // 外部（换配方 / 载入）改了值，数值语义不同，必须覆盖输入框
            row.PowerLo = 7;
            Assert.Equal("7", lowerBox.Text);

            await Task.CompletedTask;
        });

    /// <summary>
    /// 时长与孔径校验必须跟随步骤启用状态：停用步骤不参与测试，
    /// 旧数据 / 导入数据里留下的 0 不该拦住保存——界面上这些行是灰的，用户也改不了。
    /// 启用步骤的 0 仍然要拦，且错误信息必须带步骤名。
    /// </summary>
    [Fact]
    public Task ValidateModelFields_ChecksTimeAndHoleOnlyForEnabledSteps()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.ModelName = "TIME-HOLE-CHECK";

            var openRow = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            var vacRow = vm.StepRows.Single(r => r.Step == TestSteps.Vac);

            openRow.IsEnabled = false;
            openRow.Time = 0;
            openRow.Hole = 0;
            Assert.True(vm.ValidateModelFields(out _), "停用步骤的 0 时长/孔径不该拦住保存");

            openRow.IsEnabled = true;
            openRow.Time = 0;
            Assert.False(vm.ValidateModelFields(out string timeError));
            Assert.Contains(openRow.Label, timeError);

            openRow.Time = 3;
            openRow.Hole = 0;
            Assert.False(vm.ValidateModelFields(out string holeError));
            Assert.Contains(openRow.Label, holeError);

            openRow.Hole = 20;

            // 全闭没有孔板（Hole 恒为 0），不能因为孔径校验拦住
            vacRow.IsEnabled = true;
            vacRow.Time = 2;
            vacRow.Hole = 0;
            Assert.True(vm.ValidateModelFields(out _), "全闭没有孔板，Hole=0 不该被拦");

            // 停用步骤的限值倒挂同样不参与判定，不该拦住保存
            var eta2Row = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            eta2Row.IsEnabled = false;
            eta2Row.PowerLo = 900;
            eta2Row.PowerHi = 100;
            Assert.True(vm.ValidateModelFields(out _), "停用步骤的限值倒挂不该拦住保存");

            // 页面放行的组合必须同样能通过运行期校验，否则保存成功后会立刻被暂停生产
            var built = vm.BuildModelFromFields();
            built.EnsureStepLimits();
            TestConfigurationValidator.Validate(
                built,
                new AppRuntimeSettings { UseMockHardware = true },
                new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
                new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

            await Task.CompletedTask;
        });

    /// <summary>
    /// 页面校验与运行期校验口径对齐：直流不要求频率、电压容差不再 20% 封顶、
    /// 气压上限 200 kPa、复位电流 &gt;0/保持时间允许 0；
    /// 旧版电压口径下配方级电压/范围字段已隐藏且不再校验。
    /// </summary>
    [Fact]
    public Task ValidateModelFields_AlignsBoundariesWithRuntimeValidator()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            // 直流/电池配方不要求频率 > 0；交流仍要求
            vm.PowerSupplyTypeIndex = 1;
            vm.RatedFrequencyHz = 0;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedFrequencyHz));
            vm.PowerSupplyTypeIndex = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedFrequencyHz));
            vm.RatedFrequencyHz = 50;

            // 电压容差没有 20% 上限
            vm.VoltageTolerancePct = 25;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.VoltageTolerancePct));
            vm.VoltageTolerancePct = 1;

            // 环境气压上限 200 kPa 与引擎一致
            vm.EnvPressureMinKpa = 95;
            vm.EnvPressureMaxKpa = 201;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.EnvTempMinC) && i.Message.Contains("200"));
            vm.EnvPressureMaxKpa = 200;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.EnvTempMinC));
            vm.EnvPressureMaxKpa = 107;

            // 复位电流必须 > 0；连续有效时间允许 0（引擎按立即确认处理）
            vm.PowerOffResetCurrentA = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.PowerOffResetCurrentA));
            vm.PowerOffResetCurrentA = 0.05;

            vm.StartCurrentHoldMs = 0;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.StartCurrentHoldMs));
            vm.StartCurrentHoldMs = 60_001;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.StartCurrentHoldMs));
            vm.StartCurrentHoldMs = 250;

            // 旧版电压口径：配方级电压字段不再拦截保存（试验电压在系统设置统一配置）。
            vm.RotateVol = 0;
            vm.RatedVoltageMin = 200;
            vm.RatedVoltageMax = 400;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RotateVol));
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedVoltageMax));
            vm.RotateVol = 220;
            vm.RatedVoltageMin = 0;
            vm.RatedVoltageMax = 0;

            await Task.CompletedTask;
        });

    [Fact]
    public Task AdaptiveStabilitySettings_LoadSaveStepCheckboxesAndValidation()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var source = vm.BuildModelFromFields();
            source.AdaptiveStabilityEnabled = true;
            source.AdaptiveStabilitySteps = "Open,Eta2";
            source.AdaptiveMinWaitMs = 1200;
            source.AdaptiveMaxWaitMs = 8000;
            source.AdaptiveWindowSize = 12;
            source.AdaptiveStableWindows = 4;
            source.AdaptivePowerFluctuationPct = 0.8;
            source.AdaptiveVacuumFluctuationPct = 0.4;
            source.AdaptiveSamplingIntervalMs = 200;

            vm.ApplyModelToFields(source);
            Assert.True(vm.AdaptiveStabilityEnabled);
            Assert.True(vm.IsAdaptiveStepOpen);
            Assert.False(vm.IsAdaptiveStepEta1);
            Assert.True(vm.IsAdaptiveStepEta2);
            Assert.False(vm.IsAdaptiveStepEta3);
            Assert.False(vm.IsAdaptiveStepVac);

            var built = vm.BuildModelFromFields();
            Assert.True(built.AdaptiveStabilityEnabled);
            Assert.Equal("Open,Eta2", built.AdaptiveStabilitySteps);
            Assert.Equal(1200, built.AdaptiveMinWaitMs);
            Assert.Equal(8000, built.AdaptiveMaxWaitMs);
            Assert.Equal(12, built.AdaptiveWindowSize);
            Assert.Equal(4, built.AdaptiveStableWindows);
            Assert.Equal(0.8, built.AdaptivePowerFluctuationPct);
            Assert.Equal(0.4, built.AdaptiveVacuumFluctuationPct);
            Assert.Equal(200, built.AdaptiveSamplingIntervalMs);

            // 全部取消勾选必须写 None，引擎不能把空串当作「全部启用」。
            vm.IsAdaptiveStepOpen = false;
            vm.IsAdaptiveStepEta2 = false;
            Assert.Equal(TestSteps.None, vm.BuildModelFromFields().AdaptiveStabilitySteps);
            Assert.False(vm.IsAdaptiveStepOpen);
            Assert.True(vm.IsAdaptiveStepVac == false);

            vm.IsAdaptiveStepVac = true;
            Assert.Equal(TestSteps.Vac, vm.BuildModelFromFields().AdaptiveStabilitySteps);

            // 空白步骤列表沿用引擎语义表示全部步骤，加载时所有勾选框都应是选中态。
            source.AdaptiveStabilitySteps = string.Empty;
            vm.ApplyModelToFields(source);
            Assert.True(vm.IsAdaptiveStepOpen);
            Assert.True(vm.IsAdaptiveStepEta1);
            Assert.True(vm.IsAdaptiveStepEta2);
            Assert.True(vm.IsAdaptiveStepEta3);
            Assert.True(vm.IsAdaptiveStepVac);

            // 参数范围校验与引擎一致：最大等待 < 最小等待、窗口/波动阈值/采样间隔非法都必须拦截。
            vm.AdaptiveMinWaitMs = 9000;
            vm.AdaptiveMaxWaitMs = 8000;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptiveMaxWaitMs));
            vm.AdaptiveMaxWaitMs = 9000;

            vm.AdaptiveWindowSize = 1;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptiveWindowSize));
            vm.AdaptiveWindowSize = 10;

            vm.AdaptiveStableWindows = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptiveStableWindows));
            vm.AdaptiveStableWindows = 3;

            vm.AdaptivePowerFluctuationPct = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptivePowerFluctuationPct));
            vm.AdaptivePowerFluctuationPct = 1.0;

            vm.AdaptiveVacuumFluctuationPct = 101;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptiveVacuumFluctuationPct));
            vm.AdaptiveVacuumFluctuationPct = 0.5;

            vm.AdaptiveSamplingIntervalMs = 0;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.AdaptiveSamplingIntervalMs));
            vm.AdaptiveSamplingIntervalMs = 150;

            Assert.DoesNotContain(vm.CollectValidationIssues(), i =>
                i.Field is nameof(vm.AdaptiveMaxWaitMs) or nameof(vm.AdaptiveWindowSize)
                    or nameof(vm.AdaptiveStableWindows) or nameof(vm.AdaptivePowerFluctuationPct)
                    or nameof(vm.AdaptiveVacuumFluctuationPct) or nameof(vm.AdaptiveSamplingIntervalMs));
        });

    /// <summary>
    /// 限值表在默认 1360 窗口的内容区宽度（1360 − 82 导航栏 − 28 页边距 = 1250）下必须一屏可见，
    /// 不能出现横向滚动——否则吸入效率列默认被裁掉，现场要拖动才看得到。
    /// </summary>
    [Fact]
    public Task LimitTable_FitsWithoutHorizontalScrollAtDefaultWindowWidth()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1250, 900));
            page.Arrange(new Rect(0, 0, 1250, 900));
            page.UpdateLayout();

            var tableScroll = VisualDescendants(page).OfType<ScrollViewer>()
                .First(s => s.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto
                            && s.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled);

            Assert.True(
                tableScroll.ScrollableWidth < 1,
                $"限值表横向溢出 {tableScroll.ScrollableWidth:F1}px，最右侧的吸入效率列会被裁掉");

            await Task.CompletedTask;
        });

    /// <summary>
    /// P2 三个新入口：空白新建、限值复制、「选用」禁用原因。
    /// 这几样写错都不会报错——按钮在、命令在，行为不对只有跑起来才知道。
    /// </summary>
    [Fact]
    public Task BlankRecipe_LimitCopy_AndActivateBlockedReason()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            // ── 「选用」的三种禁用原因 ─────────────────────────────────
            vm.SelectedModelRow = null;
            Assert.False(vm.CanActivateSelectedModel);
            Assert.NotEmpty(vm.ActivateBlockedReason);

            var first = vm.Models.First();
            vm.SelectedModelRow = first;
            vm.ActiveModelName = "SOME-OTHER-RECIPE";
            Assert.False(vm.IsDirty);
            Assert.True(vm.CanActivateSelectedModel);
            Assert.Empty(vm.ActivateBlockedReason);
            Assert.Equal(
                Loc.T("TipModelSelectDetail", "Activate the selected recipe for production."),
                vm.ActivateToolTipDetail);

            vm.ActiveModelName = first.ModelName;
            Assert.False(vm.CanActivateSelectedModel);
            Assert.NotEmpty(vm.ActivateBlockedReason);

            vm.ModelName = "DIRTY-NOW";
            Assert.True(vm.IsDirty);
            Assert.False(vm.CanActivateSelectedModel);
            Assert.NotEmpty(vm.ActivateBlockedReason);

            // ── 空白新建 ───────────────────────────────────────────────
            string blank = vm.NewBlankRecipe();
            Assert.StartsWith("NEW-RECIPE", blank);
            Assert.Null(vm.SelectedModelRow);
            Assert.Empty(vm.EditingModelName);
            Assert.True(vm.IsDirty);
            // 回到实体默认值，而不是沿用上一份配方
            Assert.Equal(220, vm.RotateVol);
            Assert.True(vm.EnableOpenTest);
            Assert.False(vm.EnableEta2Test);

            // ── 限值复制 ───────────────────────────────────────────────
            var eta1 = vm.StepRows.Single(r => r.Step == TestSteps.Eta1);
            var eta2 = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);

            eta1.PowerLo = 11;
            eta1.PowerHi = 222;
            eta1.JudgesVacuum = true;
            double eta2HoleBefore = eta2.Hole;
            double eta2TimeBefore = eta2.Time;

            vm.LimitCopySource = eta1;
            vm.LimitCopyTarget = eta2;
            Assert.True(vm.CanCopyLimits);
            vm.CopyLimits();

            Assert.Equal(11, eta2.PowerLo);
            Assert.Equal(222, eta2.PowerHi);
            Assert.True(eta2.JudgesVacuum);
            // 孔径、时长、启用状态属于步骤自身，不能被带走
            Assert.Equal(eta2HoleBefore, eta2.Hole);
            Assert.Equal(eta2TimeBefore, eta2.Time);

            // 同一行互拷没有意义
            vm.LimitCopyTarget = eta1;
            Assert.False(vm.CanCopyLimits);

            await Task.CompletedTask;
        });

    /// <summary>
    /// 只读模式不能把整块编辑区禁死：预演执行计划、高级口径折叠是纯查看交互，
    /// 操作员/质检也必须能展开。可编辑控件仍须禁用。
    /// </summary>
    [Fact]
    public Task Page_ReadOnlyMode_AllowsPlanPreviewAndCaliberToggle()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var planButton = VisualDescendants(page).OfType<Button>()
                .Single(b => ReferenceEquals(b.Command, vm.TogglePlanPreviewCommand));
            var caliberButton = VisualDescendants(page).OfType<Button>()
                .Single(b => ReferenceEquals(b.Command, vm.ToggleCaliberCommand));

            Assert.True(planButton.IsEnabled, "只读模式下「预演执行计划」必须仍可点");
            Assert.True(caliberButton.IsEnabled, "只读模式下「高级口径」折叠必须仍可点");

            bool planBefore = vm.ShowPlanPreview;
            planButton.Command.Execute(planButton.CommandParameter);
            Assert.NotEqual(planBefore, vm.ShowPlanPreview);

            bool caliberBefore = vm.IsCaliberExpanded;
            caliberButton.Command.Execute(caliberButton.CommandParameter);
            Assert.NotEqual(caliberBefore, vm.IsCaliberExpanded);

            // 编辑控件仍然禁用：只读不是「能点开就能改」
            var rotateBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "RotateVol");
            Assert.False(rotateBox.IsEnabled);
        });

    /// <summary>
    /// 停用步骤整行置灰，6 个判定复选框必须一起禁用；
    /// 否则用户误点灰行里的复选框仍会改状态、把配方标脏并锁住「选用」。
    /// </summary>
    [Fact]
    public Task Page_DisabledStep_JudgeCheckboxesAreDisabled()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var eta2 = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            Assert.False(eta2.IsEnabled);

            var judgeBoxes = VisualDescendants(page).OfType<CheckBox>()
                .Where(c => ReferenceEquals(c.DataContext, eta2))
                .Where(c => (BindingOperations.GetBinding(c, CheckBox.IsCheckedProperty)?.Path.Path ?? string.Empty)
                    .StartsWith("Judges", StringComparison.Ordinal))
                .ToList();

            Assert.Equal(6, judgeBoxes.Count);
            Assert.All(judgeBoxes, box => Assert.False(box.IsEnabled));
            Assert.All(judgeBoxes, box => Assert.Equal(
                "IsRowEditable",
                BindingOperations.GetBinding(box, UIElement.IsEnabledProperty)?.Path.Path));
        });

    /// <summary>
    /// 未勾选判定项的限值格即使下限大于上限，也不能阻断保存——
    /// 与 ValidateModelFields 的「未判定项不设约束」保持单一真相。
    /// </summary>
    [Fact]
    public Task Page_MutedRangeCell_DoesNotBlockSaveUntilJudgeIsTicked()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            open.JudgesPower = false;
            open.PowerLo = 900;
            open.PowerHi = 100;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var powerCell = VisualDescendants(page).OfType<RangeCell>()
                .First(c => ReferenceEquals(c.DataContext, open));
            Assert.True(powerCell.IsMuted);
            Assert.False(powerCell.HasRangeError);
            Assert.True(page.EnsureInputsValidForSave(out _));
            Assert.True(vm.ValidateModelFields(out _));

            // 勾上判定项：同一格立刻变红并阻断保存
            open.JudgesPower = true;
            page.UpdateLayout();
            Assert.True(powerCell.HasRangeError);
            Assert.False(page.EnsureInputsValidForSave(out string uiMessage));
            Assert.Contains(open.Label, uiMessage);
            Assert.False(vm.ValidateModelFields(out string modelMessage));
            Assert.Contains(open.Label, modelMessage);
        });

    /// <summary>搜索无命中时不能只剩空白列表：要有空态提示和清空入口。</summary>
    [Fact]
    public Task Page_SearchNoMatch_ShowsFilterEmptyStateAndClearRestores()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.ModelFilter = "NO-SUCH-RECIPE-XYZ";
            Assert.True(vm.HasModelFilter);
            Assert.True(vm.IsFilterEmpty);

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var empty = Descendants(page).OfType<EmptyStateView>()
                .Single(x => x.IsCompact && Equals(x.Title, Application.Current.FindResource("MsNoMatchingRecipes")));
            Assert.Equal(Visibility.Visible, empty.Visibility);

            vm.ClearModelFilterCommand.Execute(null);
            page.UpdateLayout();

            Assert.False(vm.HasModelFilter);
            Assert.False(vm.IsFilterEmpty);
            Assert.Equal(Visibility.Collapsed, empty.Visibility);
        });

    /// <summary>
    /// 风量单位切换必须显式处理已有数值：换算要保留 2 位小数并标脏，
    /// 载入配方时则必须静默（不能一打开页面就弹换算提示）。
    /// </summary>
    [Fact]
    public Task FlowUnitSwitch_ConvertsLimitsMarksDirtyAndStaysSilentOnLoad()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);

            // 先落一份 L/s + 非零风量的配方，保证载入后 IsDirty=false
            var seed = await repo.GetActiveModelAsync();
            seed.FlowUnit = FlowUnit.LiterPerSecond;
            seed.EnsureStepLimits();
            var seedOpen = seed.GetStepLimit(TestSteps.Open);
            seedOpen.QLo = 10;
            seedOpen.QHi = 20;
            await repo.SaveOrUpdateModelAsync(seed);

            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            Assert.False(vm.IsDirty);

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            Assert.Equal(10, open.QLo);
            Assert.Equal(20, open.QHi);

            vm.UnitIsM3PerMin = true;
            Assert.True(vm.ShowFlowUnitConversionHint);

            vm.ConvertFlowLimitsCommand.Execute(null);
            Assert.False(vm.ShowFlowUnitConversionHint);
            Assert.Equal(0.6, open.QLo);
            Assert.Equal(1.2, open.QHi);
            Assert.True(vm.IsDirty);

            vm.UnitIsLiterPerSec = true;
            Assert.True(vm.ShowFlowUnitConversionHint);
            vm.ConvertFlowLimitsCommand.Execute(null);
            Assert.Equal(10, open.QLo);
            Assert.Equal(20, open.QHi);

            // 载入：保存一份 m³/min + 非零风量的配方，重新 LoadAsync 不应弹提示
            var saved = await repo.GetActiveModelAsync();
            saved.FlowUnit = FlowUnit.CubicMeterPerMinute;
            saved.EnsureStepLimits();
            var savedOpen = saved.GetStepLimit(TestSteps.Open);
            savedOpen.QLo = 0.6;
            savedOpen.QHi = 1.2;
            await repo.SaveOrUpdateModelAsync(saved);

            var reloaded = new ModelSettingsViewModel(repo);
            await reloaded.LoadAsync();
            Assert.False(reloaded.ShowFlowUnitConversionHint);
            Assert.False(reloaded.IsDirty);
        });

    /// <summary>
    /// 改名保存实际是「另存为新配方」，界面必须当场说明，
    /// 并在目标名已存在时提前给出覆盖提示。
    /// </summary>
    [Fact]
    public Task RecipeNameHints_DistinguishSaveAsNewFromOverwrite()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.True(vm.IsEditingSavedRecipe);
            Assert.False(vm.ShowSaveAsNewRecipeHint);
            Assert.False(vm.ShowOverwriteRecipeHint);

            vm.ModelName = "BRAND-NEW-RECIPE-NAME";
            Assert.True(vm.ShowSaveAsNewRecipeHint);
            Assert.False(vm.ShowOverwriteRecipeHint);
            Assert.Contains("BRAND-NEW-RECIPE-NAME", vm.SaveAsNewRecipeHintText);
            Assert.Contains(vm.EditingModelName, vm.SaveAsNewRecipeHintText);

            var other = vm.Models.First(x =>
                !string.Equals(x.ModelName, vm.EditingModelName, StringComparison.OrdinalIgnoreCase));
            vm.ModelName = other.ModelName;
            Assert.False(vm.ShowSaveAsNewRecipeHint);
            Assert.True(vm.ShowOverwriteRecipeHint);
            Assert.Contains(other.ModelName, vm.OverwriteRecipeHintText);

            vm.ModelName = vm.EditingModelName;
            Assert.False(vm.ShowSaveAsNewRecipeHint);
            Assert.False(vm.ShowOverwriteRecipeHint);
        });

    /// <summary>
    /// 列表壳层：生产中置顶排序、条码/自定义口径筛选、命中计数与收起宽度。
    /// 这些属性写错不会报编译错，只会让现场在几十款机种里找不到配方。
    /// </summary>
    [Fact]
    public Task RecipeList_SortsFiltersCountsAndCollapses()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.Equal(vm.Models.Count, vm.FilteredModelCount);
            Assert.Equal($"{vm.Models.Count} / {vm.Models.Count}", vm.ModelCountText);

            // 生产中置顶：无论按名称还是产线号排序，active 必须在第一行
            foreach (var mode in new[]
                     {
                         RecipeSortMode.NameAsc, RecipeSortMode.LineNum, RecipeSortMode.RecentlyModified
                     })
            {
                vm.RecipeSortMode = mode;
                var ordered = vm.ModelView.Cast<VacuumModelSetting>().ToList();
                Assert.Equal(vm.ActiveModelName, ordered[0].ModelName);
            }

            // 条码筛选
            foreach (var m in vm.Models) m.UseBarcode = false;
            vm.Models[0].UseBarcode = true;
            vm.ModelView.Refresh();
            vm.RecipeListFilter = RecipeListFilterMode.BarcodeOnly;
            var barcodeOnly = vm.ModelView.Cast<VacuumModelSetting>().ToList();
            Assert.Single(barcodeOnly);
            Assert.True(barcodeOnly[0].UseBarcode);
            Assert.Equal(1, vm.FilteredModelCount);

            // 自定义口径筛选
            vm.RecipeListFilter = RecipeListFilterMode.All;
            vm.Models[1].LegacyDivideMaxHBy3 = false;
            vm.ModelView.Refresh();
            vm.RecipeListFilter = RecipeListFilterMode.CustomCaliber;
            var custom = vm.ModelView.Cast<VacuumModelSetting>().ToList();
            Assert.Single(custom);
            Assert.False(custom[0].LegacyDivideMaxHBy3);

            // 收起列表：列宽从 300 缩到 40
            vm.RecipeListFilter = RecipeListFilterMode.All;
            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1250, 900));
            page.Arrange(new Rect(0, 0, 1250, 900));
            page.UpdateLayout();

            var workbench = VisualDescendants(page).OfType<Grid>().First(g =>
                g.ColumnDefinitions.Count == 3
                && Math.Abs(g.ColumnDefinitions[1].Width.Value - 12) < 0.1
                && g.ColumnDefinitions[2].Width.IsStar);
            Assert.Equal(300, workbench.ColumnDefinitions[0].Width.Value);

            vm.IsRecipeListCollapsed = true;
            page.UpdateLayout();
            Assert.Equal(40, workbench.ColumnDefinitions[0].Width.Value);
        });

    /// <summary>
    /// Excel 粘贴：从当前格起按行列填充，只写启用行，非法文本与无孔板的孔径列跳过。
    /// 这是工艺员最容易出错、也最能省时间的入口，必须锁住边界行为。
    /// </summary>
    [Fact]
    public Task PasteMatrix_FillsOnlyEnabledRowsAndSkipsInvalidCells()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            var eta1 = vm.StepRows.Single(r => r.Step == TestSteps.Eta1);
            Assert.True(open.IsRowEditable);
            Assert.False(eta1.IsRowEditable);

            double eta1PowerLo = eta1.PowerLo;

            // 从全开的功率下限列（索引 2）起贴 4 列 × 2 行：
            // 第一行 3 格有效 + 1 格非法；第二行整行停用，全部跳过。
            var matrix = new List<IReadOnlyList<string>>
            {
                new[] { "11", "22", "not-a-number", "44" },
                new[] { "1", "2", "3", "4" }
            };

            var result = vm.ApplyLimitMatrix(open, 2, matrix);
            Assert.Equal(3, result.Filled);
            Assert.Equal(5, result.Skipped);
            Assert.Equal(11, open.PowerLo);
            Assert.Equal(22, open.PowerHi);
            Assert.Equal(44, open.CurHi);
            Assert.Equal(eta1PowerLo, eta1.PowerLo);
            Assert.True(vm.IsDirty);

            // 全闭没有孔板：孔径列必须跳过
            var vac = vm.StepRows.Single(r => r.Step == TestSteps.Vac);
            Assert.False(vac.HasHole);
            var holeResult = vm.ApplyLimitMatrix(vac, 1, new List<IReadOnlyList<string>> { new[] { "9" } });
            Assert.Equal(0, holeResult.Filled);
            Assert.Equal(1, holeResult.Skipped);

            // 超出 14 列的部分跳过，不越界
            var overflow = vm.ApplyLimitMatrix(open, 13,
                new List<IReadOnlyList<string>> { new[] { "1", "2" } });
            Assert.Equal(1, overflow.Filled);
            Assert.Equal(1, overflow.Skipped);

            // 解析器：Excel 的 CRLF、末尾空行都要正确处理
            var parsed = RecipeGridPasteParser.Parse("1\t2\r\n3\t4\r\n");
            Assert.Equal(2, parsed.Count);
            Assert.Equal(2, parsed[0].Count);
            Assert.Equal("4", parsed[1][1]);
            Assert.Empty(RecipeGridPasteParser.Parse("   "));
        });

    /// <summary>
    /// 变更摘要必须只报真实变化：AddTime 每次 Build 都会变成 Now，
    /// 不排除它会导致「什么都没改也弹一堆变更」。行级高亮同理。
    /// </summary>
    [Fact]
    public Task RecipeDiff_OnlyReportsRealChangesAndTracksRowFlags()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.Empty(vm.GetPendingChanges());
            Assert.All(vm.StepRows, row => Assert.False(row.HasChanges));

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            double beforeLo = open.PowerLo;
            open.PowerLo = beforeLo + 123;

            var change = Assert.Single(vm.GetPendingChanges());
            Assert.Contains(open.Label, change.Target);
            Assert.Contains("123", change.After ?? string.Empty);
            Assert.Contains("0 ~", change.Before ?? string.Empty);
            Assert.True(open.HasChanges);
            Assert.False(vm.StepRows.Single(r => r.Step == TestSteps.Vac).HasChanges);

            // 改回去：差异与行标记都消失（基线不是「保存后」才刷新）
            open.PowerLo = beforeLo;
            Assert.Empty(vm.GetPendingChanges());
            Assert.False(open.HasChanges);
        });

    /// <summary>
    /// 历史版本：保存审计里的 AfterJson 必须能反序列化回配方，
    /// 载入只标脏、不写库，用户确认后再走正常保存。
    /// </summary>
    [Fact]
    public Task RecipeHistory_ReturnsSnapshotsAndLoadsWithoutSaving()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var audit = new AuditService(_factory);

            var current = await repo.GetActiveModelAsync();
            var after = await repo.GetActiveModelAsync();
            after.EnsureStepLimits();
            after.GetStepLimit(TestSteps.Open).QHi = 777;

            await audit.LogAsync(
                "tester",
                "Admin",
                AuditActions.SaveModel,
                current.ModelName,
                current,
                after);

            var vm = new ModelSettingsViewModel(repo, null, audit);
            await vm.LoadAsync();

            var history = await vm.GetRecipeHistoryAsync();
            var entry = Assert.Single(history);
            Assert.Equal("tester", entry.UserName);
            Assert.Equal(777d, entry.Snapshot.GetStepLimit(TestSteps.Open).QHi);

            double savedQHi = (await repo.GetModelByNameAsync(vm.ModelName))!
                .GetStepLimit(TestSteps.Open).QHi;
            Assert.NotEqual(777d, savedQHi);

            vm.LoadRecipeSnapshot(entry.Snapshot);
            Assert.True(vm.IsDirty);
            Assert.Equal(777d, vm.StepRows.Single(r => r.Step == TestSteps.Open).QHi);

            // 只改编辑区，数据库必须保持原值
            Assert.Equal(savedQHi,
                (await repo.GetModelByNameAsync(vm.ModelName))!.GetStepLimit(TestSteps.Open).QHi);
        });

    /// <summary>
    /// 模板只预填结构、不猜测限值；保存非生产机种后应给出「立即启用」入口，
    /// 且关闭/切换后不残留。
    /// </summary>
    [Fact]
    public Task RecipeTemplates_StartFromStructureAndOfferPostSaveActivation()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            // 国标/欧标/美标模板 + 低压直流 + 空白配方
            Assert.Equal(5, vm.RecipeTemplates.Count);
            Assert.Contains(vm.RecipeTemplates, t => t.Key == "NEW-EU-230");
            Assert.Contains(vm.RecipeTemplates, t => t.Key == "NEW-US-120");
            var ac220 = vm.RecipeTemplates.Single(t => t.Key == "NEW-AC-220");
            string name = vm.ApplyRecipeTemplate(ac220);

            Assert.StartsWith("NEW-AC-220", name);
            Assert.Empty(vm.EditingModelName);
            Assert.Null(vm.SelectedModelRow);
            Assert.True(vm.EnableOpenTest);
            Assert.True(vm.EnableEta1Test);
            Assert.False(vm.EnableEta2Test);
            Assert.True(vm.EnableVacTest);
            Assert.Equal(220, vm.RotateVol);
            Assert.True(vm.IsDirty);

            vm.CanEditModels = true;
            Assert.True(await vm.SaveModelAsync());
            Assert.False(vm.ShowPostSaveActivateHint);

            vm.NotifySavedForActivation();
            Assert.True(vm.ShowPostSaveActivateHint);
            Assert.Equal(name, vm.PostSaveRecipeName);
            Assert.Contains(name, vm.PostSaveActivateHintText);

            vm.DismissPostSaveActivateHintCommand.Execute(null);
            Assert.False(vm.ShowPostSaveActivateHint);
        });

    /// <summary>切换适用标准自动带出默认试验条件，新字段能完整落库/回填。</summary>
    [Fact]
    public Task StandardSwitch_AppliesDefaultsAndRoundTrips()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.StandardIndex = 2; // US
            Assert.Equal(120, vm.RotateVol);
            Assert.Equal(60, vm.RatedFrequencyHz);
            Assert.Equal(FlowUnit.Cfm, vm.FlowUnit);
            Assert.Equal("CFM", vm.FlowUnitLabel);
            Assert.Contains("CFM", vm.FlowColumnHeader);
            Assert.Equal("ASTM F558-21", vm.StandardMethodText);

            vm.StandardIndex = 1; // EU
            Assert.Equal(230, vm.RotateVol);
            Assert.Equal(50, vm.RatedFrequencyHz);
            Assert.Equal(FlowUnit.LiterPerSecond, vm.FlowUnit);

            vm.StandardIndex = 0; // CN
            Assert.Equal(220, vm.RotateVol);
            Assert.Equal(50, vm.RatedFrequencyHz);
            Assert.Equal(FlowUnit.LiterPerSecond, vm.FlowUnit);

            vm.StandardIndex = 2;
            vm.VoltageTolerancePct = 0.5;
            var built = vm.BuildModelFromFields();
            Assert.Equal(TestStandard.US, built.Standard);
            Assert.Equal(FlowUnit.Cfm, built.FlowUnit);
            Assert.Equal(60, built.RatedFrequencyHz);
            Assert.Equal(0.5, built.VoltageTolerancePct);

            var vm2 = new ModelSettingsViewModel(repo);
            vm2.ApplyModelToFields(built);
            Assert.Equal(2, vm2.StandardIndex);
            Assert.Equal(FlowUnit.Cfm, vm2.FlowUnit);
            Assert.Equal(60, vm2.RatedFrequencyHz);
        });

    /// <summary>配方供电参数：交流 50/60 二选一且限流固定交流最大值；直流隐藏频率且限流固定直流最大值。</summary>
    [Fact]
    public Task SupplyFields_AcFrequencyOptionsAndDcHidesFrequency()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.Equal([50d, 60d], ModelSettingsViewModel.FrequencyOptions);
            Assert.Equal(30, SupplyController.AcSafeCurrentLimitA);
            Assert.Equal(20, SupplyController.DcSafeCurrentLimitA);

            vm.PowerSupplyTypeIndex = 0;
            Assert.True(vm.IsAcSupply);
            // 限流默认取设备最大值：交流 30 A，切直流自动跟随 20 A。
            vm.CurrentLimitA = 30;
            vm.RatedFrequencyHz = 60;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedFrequencyHz));
            vm.RatedFrequencyHz = 55;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedFrequencyHz));
            vm.RatedFrequencyHz = 50;

            vm.PowerSupplyTypeIndex = 1;
            Assert.False(vm.IsAcSupply);
            Assert.Equal(20, vm.CurrentLimitA);
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.RatedFrequencyHz));
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.CurrentLimitA));

            // 自定义限流：直流最多 20 A，超过要拦截；切回交流后 25 A 合法。
            vm.CurrentLimitA = 25;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.CurrentLimitA));
            vm.CurrentLimitA = 12;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.CurrentLimitA));
            var dcBuilt = vm.BuildModelFromFields();
            Assert.Equal(12, dcBuilt.CurrentLimitA);
            vm.ApplyModelToFields(dcBuilt);
            Assert.Equal(12, vm.CurrentLimitA);
            vm.PowerSupplyTypeIndex = 0;
            Assert.Equal(12, vm.CurrentLimitA);
            vm.CurrentLimitA = 31;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.CurrentLimitA));
            vm.CurrentLimitA = 30;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.CurrentLimitA));

            // 电池产品强制直流：即使下拉写着交流，频率也必须隐藏，限流默认切到直流最大值。
            vm.IsBatteryProduct = true;
            Assert.False(vm.IsAcSupply);
            Assert.Equal(20, vm.CurrentLimitA);

            // 历史配方中的非 50/60 频率在载入时收敛到下拉可选项；未配置限流（0）默认设备最大值。
            var legacy = vm.BuildModelFromFields();
            legacy.RatedFrequencyHz = 400;
            legacy.CurrentLimitA = 0;
            legacy.IsBatteryProduct = false;
            legacy.PowerSupplyType = PowerSupplyType.Dc;
            vm.ApplyModelToFields(legacy);
            Assert.Equal(60, vm.RatedFrequencyHz);
            Assert.Equal(20, vm.CurrentLimitA);
            Assert.Equal(20, vm.BuildModelFromFields().CurrentLimitA);
        });

    /// <summary>
    /// 配方页供电区按国标口径命名：试验电压 / 供电方式（交流电源、直流电源）/ 额定频率 / 输出电流；
    /// 电压容差不再出现在页面上；实际输出摘要随供电方式、频率和输出电流实时变化。
    /// </summary>
    [Fact]
    public Task RecipePowerSection_UsesGbTerms_RemovesVoltageTolerance_AndShowsOutputSummary()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.DcVoltageCompensation = 0.55;
            await repo.SaveRuntimeSettingsAsync(settings);

            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            Assert.Equal("供电方式", Application.Current.FindResource("LblPowerSupplyType"));
            Assert.Equal("交流电源", Application.Current.FindResource("LblSupplyAc"));
            Assert.Equal("直流电源", Application.Current.FindResource("LblSupplyDc"));
            Assert.Equal("试验电压", Application.Current.FindResource("LblTestVoltageGlobal"));
            Assert.Equal("输出限流", Application.Current.FindResource("LblCurrentLimit"));
            Assert.Equal("线别", Application.Current.FindResource("LblLineLabel"));

            var boxes = Descendants(page).OfType<TextBox>().ToList();
            Assert.DoesNotContain(boxes, box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "VoltageTolerancePct");
            Assert.Contains(boxes, box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "CurrentLimitA");

            // 交流：实际输出条用结构化字段——设备芯片 + 全局试验电压 + 「全局共用」，不再整句复述频率/限流。
            Assert.Equal("HEC-1110（交流）", vm.SupplyPlanDeviceText);
            Assert.Equal("试验电压 220 V", vm.SupplyPlanVoltageText);
            Assert.Contains("全局共用", vm.SupplyPlanVoltageDetailText);
            Assert.DoesNotContain("50 Hz", vm.SupplyPlanVoltageText + vm.SupplyPlanVoltageDetailText);
            Assert.Equal(30, vm.CurrentLimitMaxA);
            Assert.Contains("30", vm.CurrentLimitMaxText);
            Assert.Contains("实际输出", vm.SupplyPlanText);
            Assert.Contains("HEC-1110", vm.SupplyPlanText);
            Assert.Contains("220 V", vm.SupplyPlanText);
            Assert.Contains("50 Hz", vm.SupplyPlanText);
            vm.CurrentLimitA = 12;
            Assert.Contains("输出电流 12 A", vm.SupplyPlanText);

            // 直流：频率控件保留但置灰隐藏，由占位说明替代；摘要显示 PSU 与 试验电压 + 补偿 后的设定值。
            vm.PowerSupplyTypeIndex = 1;
            page.UpdateLayout();
            var frequencyCombo = Descendants(page).OfType<ComboBox>().Single(box =>
                BindingOperations.GetBinding(box, System.Windows.Controls.Primitives.Selector.SelectedItemProperty)?.Path.Path == "RatedFrequencyHz");
            Assert.False(frequencyCombo.IsEnabled);
            Assert.Equal(Visibility.Collapsed, frequencyCombo.Visibility);
            Assert.Equal("PSU（直流）", vm.SupplyPlanDeviceText);
            Assert.Equal("PSU 设定 220.55 V", vm.SupplyPlanVoltageText);
            Assert.Contains("补偿 0.55 V", vm.SupplyPlanVoltageDetailText);
            Assert.Contains("全局共用", vm.SupplyPlanVoltageDetailText);
            Assert.DoesNotContain(" Hz", vm.SupplyPlanVoltageText + vm.SupplyPlanVoltageDetailText);
            Assert.Equal(20, vm.CurrentLimitMaxA);
            Assert.Contains("20", vm.CurrentLimitMaxText);
            Assert.Contains("PSU", vm.SupplyPlanText);
            Assert.Contains("220.55 V", vm.SupplyPlanText);
            Assert.Contains("补偿 0.55 V", vm.SupplyPlanText);
            Assert.DoesNotContain(" Hz", vm.SupplyPlanText);

            // 输出限流行内校验上限随供电方式联动：直流 20 A，不再硬编码 30。
            var limitBox = VisualDescendants(page).OfType<TextBox>().Single(b => b.Name == "CurrentLimitBox");
            var limitRule = BindingOperations.GetBinding(limitBox, TextBox.TextProperty)!
                .ValidationRules.OfType<NumericValidationRule>().Single();
            Assert.Equal(20, limitRule.Maximum);
            vm.PowerSupplyTypeIndex = 0;
            Assert.Equal(30, limitRule.Maximum);
        });

    /// <summary>
    /// 基本信息卡：高级参数折叠摘要、环境范围仅「范围内」模式可用、改名保存后果写在输入框下方、
    /// 「去修改」跳系统设置电压、供电冲突一键改为直流。
    /// </summary>
    [Fact]
    public Task BasicInfo_AdvancedSummary_EnvRangeGate_SaveHints_And_VoltageLink()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            bool requestVoltageSettings = false;
            page.OnOpenVoltageSettingsRequested = () => requestVoltageSettings = true;
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            // 高级参数折叠摘要：默认无自定义项不显示；设了非默认项后折叠态显示摘要。
            Assert.False(vm.HasBasicAdvancedCustom);
            Assert.False(vm.ShowBasicAdvancedSummary);
            vm.MeasurementOnlyMode = true;
            Assert.True(vm.HasBasicAdvancedCustom);
            Assert.True(vm.ShowBasicAdvancedSummary);
            Assert.Contains("仅测量模式", vm.BasicAdvancedSummaryText);
            var summaryBlock = VisualDescendants(page).OfType<TextBlock>()
                .Single(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "BasicAdvancedSummaryText");
            var summaryBorder = (Border)VisualTreeHelper.GetParent(summaryBlock);
            Assert.Equal(Visibility.Visible, summaryBorder.Visibility);
            Assert.Contains("仅测量模式", summaryBlock.Text);

            // 展开高级参数后摘要条收起，分组标题全部出现。
            vm.ToggleBasicAdvancedCommand.Execute(null);
            page.UpdateLayout();
            Assert.False(vm.ShowBasicAdvancedSummary);
            Assert.Equal(Visibility.Collapsed, summaryBorder.Visibility);
            var texts = VisualDescendants(page).OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains((string)Application.Current.FindResource("GrpBatteryProduct"), texts);
            Assert.Contains((string)Application.Current.FindResource("GrpEnvRequirement"), texts);
            Assert.Contains((string)Application.Current.FindResource("GrpJudgeAndStart"), texts);

            // 环境范围只在「必须实测且在范围内」可用；离开该模式时非法范围自动回默认，避免禁用后被校验卡死。
            vm.EnvironmentRequirementIndex = 0;
            Assert.False(vm.IsEnvRangeEnabled);
            var envCombo = Descendants(page).OfType<ComboBox>().Single(b =>
                BindingOperations.GetBinding(b, System.Windows.Controls.Primitives.Selector.SelectedIndexProperty)?.Path.Path == "EnvironmentRequirementIndex");
            Assert.True(envCombo.IsEnabled);
            vm.EnvironmentRequirementIndex = 2;
            Assert.True(vm.IsEnvRangeEnabled);
            vm.EnvTempMinC = 30;
            vm.EnvTempMaxC = 20;
            Assert.Contains(vm.CollectValidationIssues(), i => i.Field == nameof(vm.EnvTempMinC));
            vm.EnvironmentRequirementIndex = 1;
            Assert.False(vm.IsEnvRangeEnabled);
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.EnvTempMinC));
            Assert.Equal(5, vm.EnvTempMinC);

            // 改名后果写在输入框下方；另存新名/覆盖已有名分别显示对应说明。
            vm.ModelName = "BASIC-INFO-NEW-NAME-X";
            page.UpdateLayout();
            var saveHint = VisualDescendants(page).OfType<TextBlock>()
                .Single(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "SaveAsNewRecipeHintText");
            Assert.Equal(Visibility.Visible, saveHint.Visibility);
            Assert.Contains("BASIC-INFO-NEW-NAME-X", saveHint.Text);

            // 「去修改」把全局试验电压入口交给主窗口导航。
            var goButton = VisualDescendants(page).OfType<Button>().Single(b => b.Name == "GoVoltageSettingsButton");
            goButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(requestVoltageSettings);

            // 供电冲突（电池产品 + 配方仍写交流）一键改为直流。
            vm.IsBatteryProduct = true;
            vm.PowerSupplyTypeIndex = 0;
            Assert.True(vm.HasSupplyPlanConflict);
            vm.FixSupplyConflictCommand.Execute(null);
            Assert.False(vm.HasSupplyPlanConflict);
            Assert.Equal(1, vm.PowerSupplyTypeIndex);
        });

    /// <summary>L/s → CFM 切换必须提示并可按标准换算系数 2.11888 换算限值。</summary>
    [Fact]
    public Task FlowUnitSwitch_ToCfm_ConvertsLimitsByStandardFactor()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            vm.ApplyModelToFields(new VacuumModelSetting
            {
                ModelName = "CFM-CONV",
                FlowUnit = FlowUnit.LiterPerSecond
            });

            var row = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            row.QLo = 10;
            row.QHi = 100;

            vm.UnitIsCfm = true;

            Assert.Equal(FlowUnit.Cfm, vm.FlowUnit);
            Assert.Equal("CFM", vm.FlowUnitLabel);
            Assert.True(vm.ShowFlowUnitConversionHint);

            vm.ConvertFlowLimitsCommand.Execute(null);

            Assert.False(vm.ShowFlowUnitConversionHint);
            Assert.Equal(Math.Round(10 * FlowUnitConverter.LiterPerSecondToCfm, 2), row.QLo, 2);
            Assert.Equal(Math.Round(100 * FlowUnitConverter.LiterPerSecondToCfm, 2), row.QHi, 2);
        });

    /// <summary>欧标/美标模板预填对应电压、频率与风量单位。</summary>
    [Fact]
    public Task MarketTemplates_PrefillStandardVoltageFrequencyAndUnit()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.ApplyRecipeTemplate(vm.RecipeTemplates.Single(t => t.Key == "NEW-EU-230"));
            Assert.Equal(TestStandard.EU, vm.Standard);
            Assert.Equal(230, vm.RotateVol);
            Assert.Equal(50, vm.RatedFrequencyHz);
            Assert.Equal(FlowUnit.LiterPerSecond, vm.FlowUnit);

            vm.ApplyRecipeTemplate(vm.RecipeTemplates.Single(t => t.Key == "NEW-US-120"));
            Assert.Equal(TestStandard.US, vm.Standard);
            Assert.Equal(120, vm.RotateVol);
            Assert.Equal(60, vm.RatedFrequencyHz);
            Assert.Equal(FlowUnit.Cfm, vm.FlowUnit);
        });

    /// <summary>业务校验要一次列全，不能改一条才发现下一条。</summary>
    [Fact]
    public Task ValidationIssues_CollectAllAtOnceAndClearAfterFix()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            string modelName = vm.ModelName;
            int ngTime = vm.NgTime;
            vm.ModelName = string.Empty;
            vm.NgTime = -1;

            var issues = vm.CollectValidationIssues();
            Assert.Contains(issues, i => i.SectionKey == SectionKeys.ModelBasic);
            Assert.Contains(issues, i => i.SectionKey == SectionKeys.ModelOutput);
            Assert.True(vm.HasValidationIssues);
            Assert.Equal(issues.Count, vm.ValidationIssues.Count);
            Assert.NotEmpty(vm.ValidationIssuesSummary);

            vm.ModelName = modelName;
            vm.NgTime = ngTime;
            Assert.False(vm.HasValidationIssues);
            Assert.Empty(vm.ValidationIssues);
            Assert.True(vm.ValidateModelFields(out _));
        });

    /// <summary>历史实测参考：统计要跳过 0 值，填入只改限值、标脏但不自动保存。</summary>
    [Fact]
    public Task ReferenceData_AggregatesRecentRecordsAndFillsLimits()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var model = await repo.GetActiveModelAsync();

            await using (var db = await _factory.CreateDbContextAsync())
            {
                for (int i = 1; i <= 3; i++)
                {
                    db.TestRecords.Add(new TestRecord
                    {
                        RecId = $"REF{i:000}",
                        Sn = $"REF{i:000}",
                        ModelName = model.ModelName,
                        LineNum = model.LineNum,
                        TestOpenPower = 100 + i,
                        TestOpenCurrent = 2 + i,
                        TestQ = 10 + i,
                        TestOpenVac = 20 + i,
                        TestOpenP2 = 30 + i,
                        TestOpenEta = 40 + i,
                        TestValue = "OK",
                        AddTime = DateTime.Now.AddMinutes(-i),
                        SpecSnapshotJson = SpecSnapshot.From(model, new CalibrationProfile()).ToJson()
                    });
                }
                await db.SaveChangesAsync();
            }

            var reference = new ModelReferenceDataService(_factory);
            var report = await reference.BuildAsync(model.ModelName, 10);
            Assert.Equal(3, report.SampleCount);

            var power = report.Stats.Single(s =>
                s.Step == TestSteps.Open && s.Item == JudgeItemKeys.Power);
            Assert.Equal(3, power.Count);
            Assert.Equal(101, power.Min);
            Assert.Equal(102, power.Mean);
            Assert.Equal(103, power.Max);

            var vm = new ModelSettingsViewModel(
                repo, null, null, reference);
            await vm.LoadAsync();

            int applied = vm.ApplyReferenceFills(
                new[] { new ReferenceFill(TestSteps.Open, JudgeItemKeys.Power, 100, 104) });

            Assert.Equal(1, applied);
            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            Assert.Equal(100, open.PowerLo);
            Assert.Equal(104, open.PowerHi);
            Assert.True(vm.IsDirty);
            Assert.False(string.IsNullOrWhiteSpace(vm.StatusNotice));
        });

    /// <summary>SN 子串比对：启用扫码后才可配置，判定串为空必须拦住保存。</summary>
    [Fact]
    public Task ModelSettings_BarcodeMatch_ValidationAndBuild()
        => _ui.RunAsync(async () =>
        {
            var vm = new ModelSettingsViewModel(new OnlineTestRepository(_factory));
            await vm.LoadAsync();
            vm.UseBarcode = true;
            vm.BarcodeMatchEnabled = true;
            vm.BarcodeMatchText = "love";

            Assert.DoesNotContain(vm.CollectValidationIssues(),
                i => i.IsBlocking && i.Field == nameof(ModelSettingsViewModel.BarcodeMatchText));
            var built = vm.BuildModelFromFields();
            Assert.True(built.UseBarcode);
            Assert.True(built.BarcodeMatchEnabled);
            Assert.Equal("love", built.BarcodeMatchText);

            vm.BarcodeMatchText = "  ";
            Assert.Contains(vm.CollectValidationIssues(),
                i => i.IsBlocking && i.Field == nameof(ModelSettingsViewModel.BarcodeMatchText));

            // 关闭扫码后比对开关不得落盘，避免隐藏配置仍生效
            vm.BarcodeMatchText = "love";
            vm.UseBarcode = false;
            Assert.DoesNotContain(vm.CollectValidationIssues(),
                i => i.IsBlocking && i.Field == nameof(ModelSettingsViewModel.BarcodeMatchText));
            Assert.False(vm.BuildModelFromFields().BarcodeMatchEnabled);
        });

    /// <summary>配方页 SN 比对控件按「启用条码 → 启用比对」两级显隐。</summary>
    [Fact]
    public Task Page_BarcodeMatchControls_FollowUseBarcodeAndMatchEnabled()
        => _ui.RunAsync(async () =>
        {
            var vm = new ModelSettingsViewModel(new OnlineTestRepository(_factory));
            await vm.LoadAsync();
            vm.CanEditModels = true;
            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var toggle = Assert.Single(VisualDescendants(page)
                .OfType<System.Windows.Controls.Primitives.ToggleButton>().Where(b =>
                    BindingOperations.GetBinding(b, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)
                        ?.Path.Path == "BarcodeMatchEnabled"));
            var box = Assert.Single(Descendants(page).OfType<TextBox>().Where(b =>
                BindingOperations.GetBinding(b, TextBox.TextProperty)?.Path.Path == "BarcodeMatchText"));

            static FrameworkElement AncestorWithVisibilityBinding(DependencyObject node, string path)
            {
                for (DependencyObject? cur = node; cur != null; cur = VisualTreeHelper.GetParent(cur))
                    if (cur is FrameworkElement fe
                        && BindingOperations.GetBinding(fe, UIElement.VisibilityProperty)?.Path.Path == path)
                        return fe;
                throw new Xunit.Sdk.XunitException($"No ancestor with visibility binding '{path}'.");
            }

            var useBarcodePanel = AncestorWithVisibilityBinding(toggle,
                nameof(ModelSettingsViewModel.UseBarcode));
            var matchEnabledPanel = AncestorWithVisibilityBinding(box,
                nameof(ModelSettingsViewModel.BarcodeMatchEnabled));

            Assert.Equal(Visibility.Collapsed, useBarcodePanel.Visibility);
            Assert.Equal(Visibility.Collapsed, matchEnabledPanel.Visibility);
            vm.UseBarcode = true;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, useBarcodePanel.Visibility);
            Assert.Equal(Visibility.Collapsed, matchEnabledPanel.Visibility);
            vm.BarcodeMatchEnabled = true;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, matchEnabledPanel.Visibility);
        });

    /// <summary>单配方文件：导出后可原样读回，主键/外键必须清零，避免跨工位撞主键。</summary>
    [Fact]
    public Task RecipeFile_RoundTripsAndResetsIdentifiers()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var model = await repo.GetActiveModelAsync();
            string path = Path.Combine(_tempDir, "roundtrip.recipe.json");

            var service = new RecipeFileService(_factory);
            await service.ExportAsync(model.ModelName, path);
            Assert.True(File.Exists(path));

            var imported = await service.ReadAsync(path);
            Assert.Equal(model.ModelName, imported.ModelName);
            Assert.Equal(model.RotateVol, imported.RotateVol);
            Assert.Equal(model.StepLimits.Count, imported.StepLimits.Count);
            Assert.All(imported.StepLimits, l => Assert.Equal(0, l.Id));
            Assert.Equal(
                model.GetStepLimit(TestSteps.Open).PowerHi,
                imported.GetStepLimit(TestSteps.Open).PowerHi);
        });

    /// <summary>Excel 配方必须完整往返全部标量字段与分步限值：任何新增字段漏进/漏出都视为回归。</summary>
    [Fact]
    public Task RecipeFile_ExcelRoundTripsEveryFieldAndStepLimit()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var model = await repo.GetActiveModelAsync();
            model.Standard = TestStandard.US;
            model.RatedFrequencyHz = 60;
            model.VoltageTolerancePct = 1.25;
            model.FlowUnit = FlowUnit.Cfm;
            model.RatedVoltageMin = 220;
            model.RatedVoltageMax = 240;
            model.RotateVol = 230;
            model.AdaptiveStabilityEnabled = true;
            model.AdaptiveStabilitySteps = "Open,Eta1";
            model.AdaptivePowerFluctuationPct = 1.75;
            model.BarcodePattern = "^SN\\d{6}$";
            model.UseBarcode = true;
            model.LegacyDivideMaxHBy3 = false;
            model.StepOrder = "Eta2,Open,Eta1,Eta3,Vac";
            model.GetStepLimit(TestSteps.Eta2).EfficHi = 42.75;
            model.GetStepLimit(TestSteps.Eta2).JudgedItems = "Power,Q";
            await repo.SaveOrUpdateModelAsync(model);

            var expected = await repo.GetModelByNameAsync(model.ModelName);
            Assert.NotNull(expected);
            expected.EnsureStepLimits();

            string path = Path.Combine(_tempDir, "roundtrip.recipe.xlsx");
            var service = new RecipeFileService(_factory);
            await service.ExportAsync(expected.ModelName, path);

            using (var wb = new XLWorkbook(path))
            {
                Assert.Equal("Parameter", wb.Worksheet("Recipe").Cell(1, 1).GetString());
                Assert.Equal("Value", wb.Worksheet("Recipe").Cell(1, 2).GetString());
                Assert.Equal("Step", wb.Worksheet("StepLimits").Cell(1, 1).GetString());
                Assert.Equal("OnlineTestSystem.Recipe", wb.Worksheet("Meta").Cell(1, 2).GetString());
            }

            var imported = await service.ReadAsync(path);
            Assert.Equal(0, imported.Id);
            Assert.All(imported.StepLimits, l => Assert.Equal(0, l.Id));

            foreach (var prop in RecipeScalarProperties())
                Assert.Equal(prop.GetValue(expected), prop.GetValue(imported));

            Assert.Equal(expected.StepLimits.Count, imported.StepLimits.Count);
            foreach (var expectedLimit in expected.StepLimits)
            {
                var actual = imported.GetStepLimit(expectedLimit.Step);
                foreach (var prop in StepLimitScalarProperties())
                    Assert.Equal(prop.GetValue(expectedLimit), prop.GetValue(actual));
            }
        });

    /// <summary>误选报表 Excel、篡改字段名或非法数值时必须拒绝，不允许静默丢参数或灌入默认值。</summary>
    [Fact]
    public Task RecipeFile_ExcelRejectsForeignOrCorruptedRecipeFiles()
        => _ui.RunAsync(async () =>
        {
            var service = new RecipeFileService(_factory);
            var model = await new OnlineTestRepository(_factory).GetActiveModelAsync();
            string good = Path.Combine(_tempDir, "good.recipe.xlsx");
            await service.ExportAsync(model.ModelName, good);

            string foreign = Path.Combine(_tempDir, "report.xlsx");
            using (var wb = new XLWorkbook())
            {
                wb.AddWorksheet("Report").Cell(1, 1).Value = "SN";
                wb.SaveAs(foreign);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadAsync(foreign));

            string badFormat = Path.Combine(_tempDir, "badformat.recipe.xlsx");
            using (var wb = new XLWorkbook(good))
            {
                wb.Worksheet("Meta").Cell(1, 2).Value = "SomethingElse";
                wb.SaveAs(badFormat);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadAsync(badFormat));

            string unknownField = Path.Combine(_tempDir, "unknown.recipe.xlsx");
            using (var wb = new XLWorkbook(good))
            {
                var sheet = wb.Worksheet("Recipe");
                var row = sheet.RowsUsed().First(r => r.Cell(1).GetString() == nameof(VacuumModelSetting.RotateVol));
                row.Cell(1).Value = "BrandNewParameter";
                wb.SaveAs(unknownField);
            }
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadAsync(unknownField));
            Assert.Contains("BrandNewParameter", ex.Message);

            string badNumber = Path.Combine(_tempDir, "badnumber.recipe.xlsx");
            using (var wb = new XLWorkbook(good))
            {
                var sheet = wb.Worksheet("Recipe");
                var row = sheet.RowsUsed().First(r => r.Cell(1).GetString() == nameof(VacuumModelSetting.RotateVol));
                row.Cell(2).Value = "not-a-number";
                wb.SaveAs(badNumber);
            }
            var numEx = await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadAsync(badNumber));
            Assert.Contains(nameof(VacuumModelSetting.RotateVol), numEx.Message);
        });

    /// <summary>现场手工编辑的最小 Excel（仅 Recipe 表，无 Meta/StepLimits）也应可读，限值按全局值补齐。</summary>
    [Fact]
    public Task RecipeFile_ReadsMinimalHandEditedExcelAndFillsStepLimits()
        => _ui.RunAsync(async () =>
        {
            string path = Path.Combine(_tempDir, "manual.xlsx");
            using (var wb = new XLWorkbook())
            {
                var sheet = wb.AddWorksheet("Recipe");
                sheet.Cell(1, 1).Value = "Parameter";
                sheet.Cell(1, 2).Value = "Value";
                sheet.Cell(2, 1).Value = nameof(VacuumModelSetting.ModelName);
                sheet.Cell(2, 2).Value = "MANUAL-X";
                sheet.Cell(3, 1).Value = nameof(VacuumModelSetting.RotateVol);
                sheet.Cell(3, 2).Value = 225.5;
                sheet.Cell(4, 1).Value = nameof(VacuumModelSetting.Standard);
                sheet.Cell(4, 2).Value = "US";
                wb.SaveAs(path);
            }

            var imported = await new RecipeFileService(_factory).ReadAsync(path);
            Assert.Equal("MANUAL-X", imported.ModelName);
            Assert.Equal(225.5, imported.RotateVol);
            Assert.Equal(TestStandard.US, imported.Standard);
            Assert.Equal(TestSteps.All.Length, imported.StepLimits.Count);
            Assert.Equal(0, imported.Id);
            Assert.All(imported.StepLimits, l => Assert.Equal(0, l.Id));
        });

    /// <summary>JSON 与 Excel 按扩展名分派，两种格式仍可共存互读。</summary>
    [Fact]
    public Task RecipeFile_SelectsFormatByExtension()
        => _ui.RunAsync(async () =>
        {
            var service = new RecipeFileService(_factory);
            var model = await new OnlineTestRepository(_factory).GetActiveModelAsync();
            string json = Path.Combine(_tempDir, "dual.recipe.json");
            string excel = Path.Combine(_tempDir, "dual.recipe.xlsx");

            await service.ExportAsync(model.ModelName, json);
            await service.ExportAsync(model.ModelName, excel);

            var fromJson = await service.ReadAsync(json);
            var fromExcel = await service.ReadAsync(excel);
            Assert.Equal(fromJson.ModelName, fromExcel.ModelName);
            Assert.Equal(fromJson.RotateVol, fromExcel.RotateVol);
            Assert.Equal(fromJson.StepLimits.Count, fromExcel.StepLimits.Count);
        });

    private static IEnumerable<System.Reflection.PropertyInfo> RecipeScalarProperties()
        => ScalarProperties<VacuumModelSetting>(
            nameof(VacuumModelSetting.Id), nameof(VacuumModelSetting.AddTime),
            nameof(VacuumModelSetting.StepLimits));

    private static IEnumerable<System.Reflection.PropertyInfo> StepLimitScalarProperties()
        => ScalarProperties<ModelStepLimit>(
            nameof(ModelStepLimit.Id), nameof(ModelStepLimit.ModelId), nameof(ModelStepLimit.Model));

    private static IEnumerable<System.Reflection.PropertyInfo> ScalarProperties<T>(params string[] exclude)
        => typeof(T).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite
                        && (p.PropertyType == typeof(string) || p.PropertyType == typeof(double)
                            || p.PropertyType == typeof(int) || p.PropertyType == typeof(bool)
                            || p.PropertyType.IsEnum)
                        && !p.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true)
                        && !p.IsDefined(typeof(System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute), true)
                        && !exclude.Contains(p.Name));

    /// <summary>工艺卡 PDF/Excel 生成是纯数据层动作，至少保证能产出非空文件。</summary>
    [Fact]
    public Task CraftCard_GeneratesPdfAndExcelFiles()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var model = await repo.GetActiveModelAsync();
            model.Standard = TestStandard.US;
            model.RatedFrequencyHz = 60;
            model.FlowUnit = FlowUnit.Cfm;

            var stepLabels = TestSteps.All.ToDictionary(x => x, x => x, StringComparer.OrdinalIgnoreCase);
            var itemLabels = TestSteps.ItemOrder.ToDictionary(x => x, x => x, StringComparer.OrdinalIgnoreCase);
            var texts = new RecipeCraftCardTexts(
                "Craft", "Model", "Line", "Voltage", "Unit", "Step", "Enabled", "Time", "Hole",
                "Limits", "Caliber", "Label", "Exported", "Yes", "No", stepLabels, itemLabels);

            string pdf = Path.Combine(_tempDir, "craft.pdf");
            string xlsx = Path.Combine(_tempDir, "craft.xlsx");
            var generator = new RecipeCraftCardGenerator();

            await Task.Run(() =>
            {
                generator.GeneratePdf(model, texts, pdf);
                generator.GenerateExcel(model, texts, xlsx);
            });

            Assert.True(new FileInfo(pdf).Length > 1000, "PDF 工艺卡不应为空");
            Assert.True(new FileInfo(xlsx).Length > 1000, "Excel 工艺卡不应为空");

            using var workbook = new XLWorkbook(xlsx);
            var values = workbook.Worksheet(1).CellsUsed().Select(c => c.GetString()).ToList();
            Assert.Contains(values, v => v.Contains("ASTM F558"));
            Assert.Contains(values, v => v.Contains("CFM"));
            Assert.Contains(values, v => v.Contains("60 Hz"));
            // 交流供电由 HEC-1110 程控输出，工艺卡写新设备名。
            Assert.Contains(values, v => v.Contains("HEC-1110"));
        });

    /// <summary>
    /// 新增的四个弹窗必须在加载时就能解析全部 StaticResource；缺键只会在打开时炸，
    /// 纯逻辑测试发现不了，所以这里只构造不显示。
    /// </summary>
    [Fact]
    public Task NewRecipeWindows_LoadWithoutMissingResources()
        => _ui.RunAsync(async () =>
        {
            await Task.CompletedTask;

            var models = new List<VacuumModelSetting>
            {
                new() { ModelName = "COMPARE-A" },
                new() { ModelName = "COMPARE-B" }
            };
            var changes = new List<RecipeChange>
            {
                new("Steps", "Power", "0 ~ 1", "0 ~ 2")
            };
            var report = new ModelReferenceReport(
                "COMPARE-A", 0, null, null, FlowUnit.LiterPerSecond, Array.Empty<ReferenceStat>());

            var windows = new Window[]
            {
                new RecipeChangeListWindow("Changes", "summary", changes),
                new RecipeHistoryWindow("COMPARE-A", Array.Empty<RecipeHistoryEntry>(), null),
                new RecipeCompareWindow(models, "COMPARE-A", "COMPARE-B"),
                new ModelReferenceWindow("COMPARE-A", report, _ => 0)
            };

            foreach (var window in windows) window.Close();
        });

    /// <summary>历史实测参考弹窗：真空度项必须按报告冻结/目标单位标注（美标 inH₂O / 公制 kPa）。</summary>
    [Fact]
    public Task ModelReferenceWindow_ShowsVacuumUnitFromReport()
        => _ui.RunAsync(() =>
        {
            var report = new ModelReferenceReport(
                "REF-US", 1, DateTime.Today, DateTime.Today, FlowUnit.Cfm,
                new[] { new ReferenceStat(TestSteps.Open, JudgeItemKeys.Vacuum, 1, 20, 22.5, 25, 1.2) },
                PressureUnit.InH2O);
            var window = new ModelReferenceWindow("REF-US", report, _ => 0);
            try
            {
                var list = Assert.IsType<ListBox>(window.FindName("StatList"));
                var row = Assert.IsType<ReferenceStatRow>(list.Items[0]);
                Assert.Contains("inH2O", row.ItemLabel);
            }
            finally
            {
                window.Close();
            }
            return Task.CompletedTask;
        });

    /// <summary>
    /// 历史实测参考弹窗：StatList 的每行必须横向撑满，Min/Mean/Max 星号列才不会被压到内容宽度而叠字
    /// （110% 下曾出现「704.23829.3241257.27」）。
    /// </summary>
    [Fact]
    public Task ModelReferenceWindow_StatRowsStretchAcrossFullWidth()
        => _ui.RunAsync(() =>
        {
            var report = new ModelReferenceReport(
                "REF-WIDE", 50, DateTime.Today.AddDays(-1), DateTime.Today, FlowUnit.LiterPerSecond,
                new[] { new ReferenceStat(TestSteps.Open, JudgeItemKeys.Power, 50, 704.23, 829.324, 1257.27, 99.1) });
            var window = new ModelReferenceWindow("REF-WIDE", report, _ => 0);
            try
            {
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(820, 560));
                content.Arrange(new Rect(0, 0, 820, 560));
                content.UpdateLayout();
                var list = Assert.IsType<ListBox>(window.FindName("StatList"));
                Assert.Equal(HorizontalAlignment.Stretch, list.HorizontalContentAlignment);
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Equal(HorizontalAlignment.Stretch, row.HorizontalContentAlignment);
                Assert.True(row.ActualWidth >= list.ActualWidth - 30,
                    $"row width {row.ActualWidth:0.0} should fill list width {list.ActualWidth:0.0}");
            }
            finally
            {
                window.Close();
            }
            return Task.CompletedTask;
        });

    /// <summary>
    /// 单元格内的 L/H 前缀、未判定虚线框、0/0 黄色提示都要真的出现在视觉树里；
    /// 这些只是提示层，不能影响 HasRangeError 的保存口径。
    /// </summary>
    [Fact]
    public Task RangeCell_ShowsLowerUpperLabelsAndZeroRangeWarning()
        => _ui.RunAsync(async () =>
        {
            await Task.CompletedTask;

            var row = new ModelStepRow(TestSteps.Open);
            row.PowerLo = 0;
            row.PowerHi = 0;

            var cell = new RangeCell();
            cell.SetBinding(RangeCell.LowerTextProperty,
                new Binding(nameof(ModelStepRow.PowerLo)) { Source = row, Mode = BindingMode.TwoWay });
            cell.SetBinding(RangeCell.UpperTextProperty,
                new Binding(nameof(ModelStepRow.PowerHi)) { Source = row, Mode = BindingMode.TwoWay });

            cell.Measure(new Size(120, 60));
            cell.Arrange(new Rect(0, 0, 120, 60));
            cell.UpdateLayout();

            var texts = VisualDescendants(cell).OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("L", texts);
            Assert.Contains("H", texts);
            Assert.True(cell.IsZeroRange);
            Assert.False(cell.HasRangeError);

            row.PowerHi = 10;
            Assert.False(cell.IsZeroRange);
            Assert.False(cell.HasRangeError);

            // 只测不判：0/0 提示让位给灰色虚线框，且不再有红框
            cell.IsMuted = true;
            Assert.False(cell.IsZeroRange);
            Assert.False(cell.HasRangeError);
            var rectangles = VisualDescendants(cell).OfType<System.Windows.Shapes.Rectangle>().ToList();
            Assert.Contains(rectangles, r => r.Visibility == Visibility.Visible && r.StrokeThickness == 1);
        });

    /// <summary>停用行的序号徽标要一起变灰，并且有可见的「停用」徽标。</summary>
    [Fact]
    public Task Page_DisabledRow_GreysOrderBadgeAndShowsOffPill()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var eta2 = vm.StepRows.Single(r => r.Step == TestSteps.Eta2);
            Assert.False(eta2.IsRowEditable);

            var badge = VisualDescendants(page).OfType<Border>()
                .Where(b => ReferenceEquals(b.DataContext, eta2))
                .First(b => Math.Abs(b.Width - 16) < 0.1 && Math.Abs(b.Height - 16) < 0.1);
            Assert.Equal(
                (Brush)Application.Current.FindResource("Brush.TextDisabled"),
                badge.Background);

            string offLabel = (string)Application.Current.FindResource("LblRowDisabled");
            var offText = VisualDescendants(page).OfType<TextBlock>()
                .SingleOrDefault(t => ReferenceEquals(t.DataContext, eta2) && t.Text == offLabel);
            Assert.NotNull(offText);

            var pill = FindBorderAncestor(offText);
            Assert.NotNull(pill);
            Assert.Equal(Visibility.Visible, pill!.Visibility);
        });

    /// <summary>
    /// 判定项上下限都是 0 时只提示、不阻断保存；
    /// 顶部校验条要能列出这条非阻断项，修好后自动消失。
    /// </summary>
    [Fact]
    public Task Validation_ZeroZeroLimitsAreWarningOnly()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            Assert.True(open.JudgesPower);
            open.PowerLo = 0;
            open.PowerHi = 0;

            var zero = Assert.Single(vm.CollectValidationIssues().Where(i => !i.IsBlocking));
            Assert.Contains(open.Label, zero.Message);
            Assert.True(vm.ValidateModelFields(out _));
            Assert.True(vm.HasValidationIssues);

            open.PowerHi = 800;
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => !i.IsBlocking);
            Assert.False(vm.HasValidationIssues);
        });

    /// <summary>表头不再重复「下限/上限」，改为单元格内的 L/H 前缀。</summary>
    [Fact]
    public Task Page_StepHeaderUsesUnitsInsteadOfRepeatedLowerUpper()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            string lowerUpper = (string)Application.Current.FindResource("ColLowerUpper");
            Assert.DoesNotContain(
                VisualDescendants(page).OfType<TextBlock>(),
                t => t.Text == lowerUpper);

            Assert.Contains(
                VisualDescendants(page).OfType<TextBlock>(),
                t => t.Text == vm.FlowUnitLabel);
        });

    private static Border? FindBorderAncestor(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is Border border) return border;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    /// <summary>斑马纹：相邻步骤行背景必须不同，10 列密集表格才不容易串行。</summary>
    [Fact]
    public Task Page_StepRowsUseZebraBackground()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var rowBorders = vm.StepRows
                .Select(row => VisualDescendants(page).OfType<Border>().First(b =>
                    ReferenceEquals(b.DataContext, row)
                    && b.BorderThickness == new Thickness(0, 0, 0, 1)))
                .ToList();

            Assert.Equal(vm.StepRows.Count, rowBorders.Count);
            Assert.NotEqual(rowBorders[0].Background, rowBorders[1].Background);
        });

    /// <summary>启用但判定项为 0 时，行副标题「判 0 项」必须变红，而不是继续灰着。</summary>
    [Fact]
    public Task Page_JudgeCountZeroTurnsSubLabelRed()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            open.JudgesPower = false;
            open.JudgesCurrent = false;
            open.JudgesFlow = false;
            open.JudgesVacuum = false;
            open.JudgesInletPower = false;
            open.JudgesEfficiency = false;
            Assert.Equal(0, open.JudgeCount);

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var tableView = VisualDescendants(page).OfType<Grid>()
                .Single(g => g.Name == "StepTableView");
            var subLabel = VisualDescendants(tableView).OfType<TextBlock>()
                .Single(t => ReferenceEquals(t.DataContext, open) && t.Text == open.SubLabel);
            Assert.Equal(
                (Brush)Application.Current.FindResource("Brush.DangerText"),
                subLabel.Foreground);
        });

    /// <summary>全闭风量默认不判定，提示文案要说明「通常为 0、需要时再勾选」。</summary>
    [Fact]
    public Task VacFlowTooltip_ExplainsDefaultNotJudged()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var vac = vm.StepRows.Single(r => r.Step == TestSteps.Vac);
            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            Assert.Contains("0", vac.FlowJudgeTooltip);
            Assert.NotEqual(open.FlowJudgeTooltip, vac.FlowJudgeTooltip);
            Assert.Contains(
                "Excel",
                (string)Application.Current.FindResource("ModelStepLimitsGridHint"));

            await Task.CompletedTask;
        });

    /// <summary>舒适密度：行高 54→70、普通输入 26→34、限值输入 24→30（面向触摸屏放大点按目标）。</summary>
    [Fact]
    public Task Page_ComfortableDensityGrowsRowsAndInputs()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;

            // 默认是矩阵 + 舒适密度；这里切回表格并先测紧凑档。
            vm.IsMatrixView = false;
            vm.IsComfortableDensity = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            var rowGrid = VisualDescendants(page).OfType<Grid>()
                .First(g => ReferenceEquals(g.DataContext, open) && Math.Abs(g.Height - 54) < 0.1);
            var timeBox = VisualDescendants(page).OfType<TextBox>().Single(b =>
                ReferenceEquals(b.DataContext, open)
                && BindingOperations.GetBinding(b, TextBox.TextProperty)?.Path.Path == "Time");
            var rangeCell = VisualDescendants(page).OfType<RangeCell>()
                .First(c => ReferenceEquals(c.DataContext, open));
            var rangeBox = VisualDescendants(rangeCell).OfType<TextBox>().First();

            Assert.Equal(54d, rowGrid.Height);
            Assert.Equal(26d, timeBox.Height);
            Assert.Equal(24d, rangeBox.Height);

            vm.IsComfortableDensity = true;
            page.UpdateLayout();

            Assert.Equal(70d, rowGrid.Height);
            Assert.Equal(34d, timeBox.Height);
            Assert.Equal(30d, rangeBox.Height);
        });

    /// <summary>判定复选框要有可读的自动化名称：步骤名 + 指标名。</summary>
    [Fact]
    public Task Page_JudgeCheckboxesExposeAccessibleNames()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            var powerBox = VisualDescendants(page).OfType<CheckBox>().First(c =>
                ReferenceEquals(c.DataContext, open)
                && BindingOperations.GetBinding(c, CheckBox.IsCheckedProperty)?.Path.Path == "JudgesPower");

            string name = AutomationProperties.GetName(powerBox);
            Assert.Contains(open.Label, name);
            Assert.Contains((string)Application.Current.FindResource("LblPowerCol"), name);
        });

    /// <summary>横向溢出时出现右侧滚动阴影，不溢出时收起。</summary>
    [Fact]
    public Task Page_TableScrollShadowAppearsOnlyWhenOverflowing()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1250, 900));
            page.Arrange(new Rect(0, 0, 1250, 900));
            page.UpdateLayout();

            var shadow = VisualDescendants(page).OfType<Border>()
                .Single(b => b.Name == "StepTableScrollShadow");
            Assert.Equal(Visibility.Collapsed, shadow.Visibility);

            page.Measure(new Size(700, 900));
            page.Arrange(new Rect(0, 0, 700, 900));
            page.UpdateLayout();

            Assert.Equal(Visibility.Visible, shadow.Visibility);
        });

    /// <summary>指标矩阵：默认表格；切换后表格隐藏、矩阵显示，6 行 × 5 步。</summary>
    [Fact]
    public Task Page_MatrixView_TogglesAndMirrorsStepData()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var tableView = VisualDescendants(page).OfType<Grid>().Single(g => g.Name == "StepTableView");
            var matrixView = VisualDescendants(page).OfType<ScrollViewer>().Single(s => s.Name == "StepMatrixView");

            // 默认：指标矩阵 + 舒适密度都选中。
            Assert.True(vm.IsMatrixView);
            Assert.True(vm.IsComfortableDensity);
            Assert.Equal(Visibility.Collapsed, tableView.Visibility);
            Assert.Equal(Visibility.Visible, matrixView.Visibility);
            Assert.Equal(6, vm.StepMatrixRows.Count);
            Assert.All(vm.StepMatrixRows, row => Assert.Equal(vm.StepRows.Count, row.Cells.Count));
            Assert.Equal(30, VisualDescendants(matrixView).OfType<RangeCell>().Count());
            Assert.False(vm.IsDirty);
            Assert.Contains("Excel", vm.StepGridHintText);

            // 取消勾选回到表格。
            vm.IsMatrixView = false;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, tableView.Visibility);
            Assert.Equal(Visibility.Collapsed, matrixView.Visibility);
            Assert.True(vm.IsComfortableDensity);
        });

    /// <summary>辅助区（说明/执行顺序/限值复制）默认折叠，收进「更多」菜单；一键展开且不标脏。</summary>
    [Fact]
    public Task Page_StepTools_DefaultCollapsedAndToggle()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var panel = (StackPanel)page.FindName("StepToolsPanel");
            var more = VisualDescendants(page).OfType<Button>().Single(b => Equals(b.Tag, "StepMoreActions"));

            // 默认折叠：首屏只留标题行、工具行和限值表/矩阵；低频入口收进「更多」菜单。
            Assert.False(vm.ShowStepTools);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
            Assert.False(vm.IsDirty);

            // 菜单里的「显示说明与工具」展开辅助区，且只是查看偏好，不能把配方记成有未保存改动。
            more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var menu = more.ContextMenu;
            Assert.NotNull(menu);
            var showItem = menu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, vm.StepToolsToggleText));
            Assert.Equal((string)Application.Current.FindResource("BtnShowStepTools"), showItem.Header);
            showItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            page.UpdateLayout();
            Assert.True(vm.ShowStepTools);
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.False(vm.IsDirty);

            // 再次打开菜单：标题随展开态变为「收起说明与工具」，点击后收起。
            more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var hideItem = more.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, vm.StepToolsToggleText));
            Assert.Equal((string)Application.Current.FindResource("BtnHideStepTools"), hideItem.Header);
            hideItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            page.UpdateLayout();
            Assert.False(vm.ShowStepTools);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
            Assert.False(vm.IsDirty);
        });

    /// <summary>
    /// 步骤卡头部与工具行：摘要合并成一行；舒适密度与表格/矩阵切换同组（标题行）；
    /// 一级工具只留预演流程 / 配方对比 / 更多；辅助区就地展开把表格向下推，不再浮层遮挡。
    /// </summary>
    [Fact]
    public Task Page_StepToolbar_CompactHeaderAndInlineTools()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var preview = VisualDescendants(page).OfType<Button>()
                .Single(b => ReferenceEquals(b.Command, vm.TogglePlanPreviewCommand));
            var more = VisualDescendants(page).OfType<Button>()
                .Single(b => Equals(b.Tag, "StepMoreActions"));
            var density = VisualDescendants(page).OfType<CheckBox>()
                .Single(c => Equals(c.Tag, "DensityToggle"));
            var viewRadios = VisualDescendants(page).OfType<RadioButton>()
                .Where(r => r.GroupName == "StepViewMode").ToList();

            double CenterY(FrameworkElement e) => e.TranslatePoint(new Point(0, e.ActualHeight / 2), page).Y;

            // 预演流程与「更多」同一行；舒适密度与表格/矩阵分段切换同一行（位于标题行）。
            Assert.InRange(CenterY(more), CenterY(preview) - 2, CenterY(preview) + 2);
            Assert.Equal(2, viewRadios.Count);
            Assert.InRange(CenterY(density), CenterY(viewRadios[0]) - 3, CenterY(viewRadios[0]) + 3);
            Assert.True(CenterY(density) < CenterY(preview));

            // 摘要合并成一处：不再同时出现规模摘要 / 预计单台耗时 / 预演摘要三段重复文案。
            var summaryBlocks = VisualDescendants(page).OfType<TextBlock>()
                .Where(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path
                    is "StepSummaryText" or "StepScaleText" or "EstimatedTestDurationText").ToList();
            Assert.Single(summaryBlocks);
            Assert.Equal("StepSummaryText", BindingOperations.GetBinding(summaryBlocks[0], TextBlock.TextProperty)!.Path.Path);
            Assert.Contains("启用", summaryBlocks[0].Text);

            // 预演流程只是查看计划：打开/收起同样不能把配方标成「未保存」。
            Assert.False(vm.IsDirty);
            vm.ShowPlanPreview = true;
            Assert.True(vm.ShowPlanPreview);
            Assert.False(vm.IsDirty);
            vm.ShowPlanPreview = false;
            Assert.False(vm.IsDirty);

            // 表头紧贴工具行：中间不再夹一行说明文字。
            var tableView = VisualDescendants(page).OfType<Grid>().Single(g => g.Name == "StepTableView");
            double gap = tableView.TranslatePoint(new Point(0, 0), page).Y
                - (preview.TranslatePoint(new Point(0, 0), page).Y + preview.ActualHeight);
            Assert.InRange(gap, 0, 20);

            // 说明与工具改为就地展开：展开后把表格向下推，而不是用浮层盖住限值表第一屏。
            double tableTopBefore = tableView.TranslatePoint(new Point(0, 0), page).Y;
            vm.ShowStepTools = true;
            page.UpdateLayout();
            var panel = (StackPanel)page.FindName("StepToolsPanel");
            Assert.Contains(VisualDescendants(panel).OfType<TextBlock>(), t => t.Text == vm.StepGridHintText);
            double tableTopAfter = tableView.TranslatePoint(new Point(0, 0), page).Y;
            Assert.True(tableTopAfter > tableTopBefore);
        });

    /// <summary>
    /// 步骤卡摘要随启用/节拍变化；矩阵列头改为整列胶囊开关启用步骤，停用列不显示 0 值占位而是 —。
    /// </summary>
    [Fact]
    public Task StepCard_Summary_MergedAndMatrixColumnSemantics()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            string expectedSummary = $"启用 {vm.StepRows.Count(r => r.IsEnabled)}/{vm.StepRows.Count} 步"
                + $" · 判定 {vm.StepRows.Sum(r => r.JudgeCount)} 项 · 预计 {vm.EstimatedTestDurationSeconds} s";
            Assert.Equal(expectedSummary, vm.StepSummaryText);

            // 启用/停用任一步骤，摘要立即变化。
            var eta1 = vm.StepRows.Single(r => r.Step == TestSteps.Eta1);
            string before = vm.StepSummaryText;
            eta1.IsEnabled = !eta1.IsEnabled;
            Assert.NotEqual(before, vm.StepSummaryText);
            eta1.IsEnabled = !eta1.IsEnabled;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var matrix = VisualDescendants(page).OfType<ScrollViewer>().Single(s => s.Name == "StepMatrixView");
            var stepToggles = VisualDescendants(matrix).OfType<ToggleButton>()
                .Where(t => BindingOperations.GetBinding(t, ToggleButton.IsCheckedProperty)?.Path.Path == "IsEnabled").ToList();
            Assert.Equal(vm.StepRows.Count, stepToggles.Count);

            // 矩阵列头开关直接驱动对应步骤的启用状态；停用列整列显示 —（每列 6 项指标）。
            var eta1Toggle = stepToggles[vm.StepRows.IndexOf(eta1)];
            Assert.Equal(eta1.IsEnabled, eta1Toggle.IsChecked);
            bool target = !eta1.IsEnabled;
            eta1Toggle.IsChecked = target;
            page.UpdateLayout();
            Assert.Equal(target, eta1.IsEnabled);

            int disabledSteps = vm.StepRows.Count(r => !r.IsEnabled);
            int dashCount = VisualDescendants(matrix).OfType<TextBlock>()
                .Count(t => t.Text == "—" && t.Visibility == Visibility.Visible);
            Assert.Equal(disabledSteps * vm.StepMatrixRows.Count, dashCount);
        });

    /// <summary>
    /// 口径与标签卡：卡头显示口径摘要；标准下拉用简称 + 下方标准号/联动说明；
    /// 兼容口径说明只在展开时出现；条码区展开不推动标签尺寸列。
    /// </summary>
    [Fact]
    public Task CaliberLabelCard_ThreeColumnLayout_Summary_StandardShort_AndCollapsedHint()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            // 卡头徽标绑定口径摘要：标准简称 · 风量单位，随选择实时变化。
            var summary = VisualDescendants(page).OfType<TextBlock>()
                .Single(t => BindingOperations.GetBinding(t, TextBlock.TextProperty)?.Path.Path == "CaliberSummaryText");
            Assert.Equal(vm.CaliberSummaryText, summary.Text);
            vm.StandardIndex = 2; // US → ASTM F558-21 / CFM
            page.UpdateLayout();
            Assert.Contains("美标 ASTM", vm.CaliberSummaryText);
            Assert.Contains("CFM", vm.CaliberSummaryText);
            Assert.Equal("ASTM F558-21", vm.StandardMethodText);
            Assert.Equal(vm.CaliberSummaryText, summary.Text);
            vm.StandardIndex = 0; // CN
            page.UpdateLayout();
            Assert.Contains("国标 GB", vm.CaliberSummaryText);

            // 适用标准下拉只放简称，标准号与联动说明显示在下方次级行。
            var combo = VisualDescendants(page).OfType<ComboBox>().Single(c =>
                BindingOperations.GetBinding(c, System.Windows.Controls.Primitives.Selector.SelectedIndexProperty)?.Path.Path == "StandardIndex");
            var items = combo.Items.OfType<ComboBoxItem>().Select(i => i.Content?.ToString()).ToList();
            Assert.Equal(new[] { "国标 GB", "欧标 EN", "美标 ASTM" }, items);
            Assert.Contains(VisualDescendants(page).OfType<TextBlock>(), t => t.Text == vm.StandardMethodText);

            // 兼容口径说明只在展开时出现；收起态只留标题 + 已自定义徽标。
            var caliberHint = VisualDescendants(page).OfType<TextBlock>()
                .Single(t => t.Text == (string)Application.Current.FindResource("LblAdvancedCaliberHint"));
            Assert.False(vm.IsCaliberExpanded);
            Assert.False(IsEffectivelyVisible(caliberHint, page));
            vm.ToggleCaliberCommand.Execute(null);
            page.UpdateLayout();
            Assert.True(IsEffectivelyVisible(caliberHint, page));
            vm.ToggleCaliberCommand.Execute(null);

            // 条码区展开 SN 比对不推动标签尺寸与预览：标签列独立于条码列。
            var labelWidthBox = VisualDescendants(page).OfType<TextBox>()
                .Single(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path.Path == "LabelWidthMm");
            double beforeY = labelWidthBox.TranslatePoint(new Point(0, 0), page).Y;
            vm.BarcodeMatchText = "SN123";
            vm.UseBarcode = true;
            vm.BarcodeMatchEnabled = true;
            page.UpdateLayout();
            Assert.True(vm.UseBarcode && vm.BarcodeMatchEnabled);
            Assert.DoesNotContain(vm.CollectValidationIssues(), i => i.Field == nameof(vm.BarcodeMatchText));
            double afterY = labelWidthBox.TranslatePoint(new Point(0, 0), page).Y;
            Assert.Equal(beforeY, afterY, 1);
        });

    /// <summary>逐级看 Visibility 而不是 IsVisible：离屏页面没有挂进窗口时 IsVisible 恒为 false。</summary>
    private static bool IsEffectivelyVisible(DependencyObject element, DependencyObject root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
            if (ReferenceEquals(current, root)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return true;
    }

    /// <summary>矩阵单元格编辑必须直接写回分步行，并触发脏状态。</summary>
    [Fact]
    public Task MatrixCell_EditWritesThroughToStepRow()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var powerRow = vm.StepMatrixRows.Single(r => r.ItemKey == JudgeItemKeys.Power);
            var openCell = powerRow.Cells.Single(c => c.Row.Step == TestSteps.Open);

            openCell.Hi = 850;
            Assert.Equal(850d, vm.StepRows.Single(r => r.Step == TestSteps.Open).PowerHi);
            Assert.True(vm.IsDirty);

            openCell.IsJudged = false;
            Assert.False(vm.StepRows.Single(r => r.Step == TestSteps.Open).JudgesPower);
        });

    /// <summary>步骤重排后，矩阵列顺序要同步重建。</summary>
    [Fact]
    public Task Matrix_RebuildsWhenStepOrderChanges()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            vm.MoveStepDownCommand.Execute(open);

            Assert.Equal(TestSteps.Eta1, vm.StepMatrixRows[0].Cells[0].Row.Step);
            Assert.Equal(TestSteps.Open, vm.StepMatrixRows[0].Cells[1].Row.Step);
        });

    /// <summary>校验项携带字段绑定名，界面点击后可直接定位到出错控件。</summary>
    [Fact]
    public Task ValidationIssues_CarryFieldForDirectJump()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.ModelName = string.Empty;
            vm.NgTime = -1;
            var open = vm.StepRows.Single(r => r.Step == TestSteps.Open);
            open.Time = 0;

            var issues = vm.CollectValidationIssues();
            Assert.Contains(issues, i => i.SectionKey == SectionKeys.ModelBasic && i.Field == nameof(vm.ModelName));
            Assert.Contains(issues, i => i.SectionKey == SectionKeys.ModelOutput && i.Field == nameof(vm.NgTime));
            Assert.Contains(issues, i => i.Step == TestSteps.Open && i.Field == nameof(ModelStepRow.Time));
        });

    /// <summary>校验摘要钉在编辑滚动区之外，点击后字段仍可按绑定路径定位到。</summary>
    [Fact]
    public Task ValidationSummary_SticksOutsideEditorScroll()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.ModelName = string.Empty;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var editor = VisualDescendants(page).OfType<ScrollViewer>().Single(s => s.Name == "EditorScroll");
            var issueButton = VisualDescendants(page).OfType<Button>()
                .Single(b => b.Tag is ValidationIssue { Field: nameof(vm.ModelName) });
            Assert.False(IsDescendantOf(issueButton, editor));
            Assert.Contains(VisualDescendants(page).OfType<TextBox>(),
                t => BindingOperations.GetBindingExpression(t, TextBox.TextProperty)?.ParentBinding.Path?.Path == nameof(vm.ModelName));

            issueButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });

    private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
    {
        for (DependencyObject? current = child; current != null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    /// <summary>步骤卡：分段视图切换、表头分组色带、规模徽标随启用步数刷新。</summary>
    [Fact]
    public Task StepCard_SegmentedView_GroupHeaders_AndScaleBadge()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var toggles = VisualDescendants(page).OfType<RadioButton>()
                .Where(r => r.GroupName == "StepViewMode").ToList();
            Assert.Equal(2, toggles.Count);
            Assert.Contains(VisualDescendants(page).OfType<TextBlock>(),
                t => t.Text == (string)Application.Current.FindResource("StepGroupTiming"));

            string before = vm.StepScaleText;
            var firstEnabled = vm.StepRows.First(r => r.IsEnabled);
            firstEnabled.IsEnabled = false;
            Assert.NotEqual(before, vm.StepScaleText);
        });

    /// <summary>基本信息按分组折叠，分区导航三枚常驻并与当前分区联动。</summary>
    [Fact]
    public Task BasicInfo_GroupingAndSectionNav()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();
            vm.IsMatrixView = false;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var nav = VisualDescendants(page).OfType<Button>()
                .Where(b => b.Tag is string s && s.StartsWith("Model.", StringComparison.Ordinal)).ToList();
            Assert.Equal(3, nav.Count);
            Assert.Equal(SectionKeys.ModelBasic, vm.ActiveSectionKey);
            Assert.False(vm.IsBasicAdvancedExpanded);
            Assert.Contains(VisualDescendants(page).OfType<TextBlock>(),
                t => t.Text == (string)Application.Current.FindResource("GrpBasicIdentity"));

            vm.ToggleBasicAdvancedCommand.Execute(null);
            Assert.True(vm.IsBasicAdvancedExpanded);
            vm.ToggleBasicAdvancedCommand.Execute(null);
            Assert.False(vm.IsBasicAdvancedExpanded);
        });

    [Fact]
    public Task ReportParameters_PersistWithRecipe_AndRenderInReportSection()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo);
            await vm.LoadAsync();

            vm.MotorModel = " MM-220 ";
            vm.ProductName = " Vacuum Cleaner ";
            vm.ProductModel = " VC-100 ";
            Assert.True(vm.IsDirty);

            var model = vm.BuildModelFromFields();
            Assert.Equal("MM-220", model.MotorModel);
            Assert.Equal("Vacuum Cleaner", model.ProductName);
            Assert.Equal("VC-100", model.ProductModel);

            await repo.SaveOrUpdateModelAsync(model);
            var saved = await repo.GetModelByNameAsync(model.ModelName);
            Assert.NotNull(saved);
            Assert.Equal("MM-220", saved!.MotorModel);
            Assert.Equal("Vacuum Cleaner", saved.ProductName);
            Assert.Equal("VC-100", saved.ProductModel);

            vm.ApplyModelToFields(saved);
            Assert.Equal("MM-220", vm.MotorModel);
            Assert.Equal("Vacuum Cleaner", vm.ProductName);
            Assert.Equal("VC-100", vm.ProductModel);

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var boxes = Descendants(page).OfType<TextBox>().ToList();
            Assert.Contains(boxes, box => box.Name == "MotorModelBox"
                && BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "MotorModel");
            Assert.Contains(boxes, box => box.Name == "ProductNameBox"
                && BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "ProductName");
            Assert.Contains(boxes, box => box.Name == "ProductModelBox"
                && BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "ProductModel");

            // 页面上的输入直接回写 VM，保存后随配方持久化。
            Descendants(page).OfType<TextBox>().Single(box => box.Name == "MotorModelBox").Text = "MM-330";
            Assert.Equal("MM-330", vm.MotorModel);
        });

    /// <summary>逻辑树递归：DataTemplate 里的控件也在其中，够用来断言控件已实例化。</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            yield return dep;
            foreach (var nested in Descendants(dep)) yield return nested;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // SQLite 文件可能仍被池化连接占用，测试结束删不掉不影响结果
        }
        GC.SuppressFinalize(this);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
