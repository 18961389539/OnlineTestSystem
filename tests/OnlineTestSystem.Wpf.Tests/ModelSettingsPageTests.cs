using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Converters;
using OnlineTestSystem.Wpf.ViewModels;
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
            var importer = new LegacyImporter(_factory);
            var vm = new ModelSettingsViewModel(repo, importer);

            await vm.LoadAsync();

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            // 工作台式布局所有字段一屏可见，不再需要切换页签才能实例化控件
            Assert.Empty(Descendants(page).OfType<TabControl>());

            var eta2TimeBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "EtaTime2Box");
            var eta3TimeBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "EtaTime3Box");
            var eta2HoleBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "PHosize2Box");
            var eta3HoleBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "PHosize3Box");
            Assert.False(eta2TimeBox.IsEnabled);
            Assert.False(eta3TimeBox.IsEnabled);
            Assert.False(eta2HoleBox.IsEnabled);
            Assert.False(eta3HoleBox.IsEnabled);

            // 页面里必须真的存在「标定档」下拉，且选项覆盖 Auto / Amend3a / Amend3b
            var combos = Descendants(page).OfType<ComboBox>().ToList();
            var calibrationBox = combos.SingleOrDefault(c => ReferenceEquals(c.ItemsSource, vm.CalibrationOptions));
            Assert.NotNull(calibrationBox);
            Assert.Equal(3, calibrationBox!.Items.Count);

            // 默认激活机型没绑定标定档 → 界面显示 Auto（空串在 ComboBox 里会变成"未选中"）
            Assert.Equal(ModelSettingsViewModel.AutoCalibrationKey, vm.CalibrationProfileKey);
            Assert.Equal(ModelSettingsViewModel.AutoCalibrationKey, calibrationBox.SelectedValue);

            // 种子机型默认启用全开与真空、口径为 ÷3、标签 60×40
            Assert.True(vm.EnableOpenTest);
            Assert.True(vm.EnableVacTest);
            Assert.True(vm.LegacyDivideMaxHBy3);
            Assert.Equal(60, vm.DcVoltageThreshold);
            Assert.Equal(2, vm.DcSeriesMultiplier);
            Assert.Equal(60, vm.LabelWidthMm);
            Assert.Equal(40, vm.LabelHeightMm);
        });

    [Fact]
    public Task ValidateRejectsUnknownCalibrationKey_AndLabelRefreshKeepsSelection()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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

            vm.CalibrationProfileKey = "Amend9";
            Assert.False(vm.ValidateModelFields(out string error));
            Assert.Contains("Amend9", error);

            vm.CalibrationProfileKey = "Amend3b";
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

            // 引擎 ResolveCalibrationProfile 是 OrdinalIgnoreCase 匹配的，
            // 前端校验必须同样宽容，否则「界面存不下去、引擎却认得」。
            vm.CalibrationProfileKey = "amend3b";
            Assert.True(vm.ValidateModelFields(out _));

            // 语言切换后重算下拉文案：必须保留选中项，也不能把表单记成「有未保存改动」
            bool dirtyBefore = vm.IsDirty;
            vm.RefreshCalibrationOptionLabels();
            Assert.Equal(3, vm.CalibrationOptions.Count);
            Assert.Equal("amend3b", vm.CalibrationProfileKey);
            Assert.Equal(dirtyBefore, vm.IsDirty);
        });

    [Fact]
    public Task RefreshLocalizedText_RebuildsCalibrationLabelsWithoutTouchingSelection()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await Task.CompletedTask;

            vm.CalibrationProfileKey = "Amend3a";
            bool dirtyBefore = vm.IsDirty;
            var before = vm.CalibrationOptions.ToList();
            Assert.Equal(3, before.Count);

            // 系统设置页/顶部语言下拉切语言只走 MainWindow 的 LanguageChanged → RefreshLocalizedText，
            // 不经过保存路径；下拉文案若只挂在保存后重算，这里就会留着旧语言。
            vm.RefreshLocalizedText();

            Assert.Equal(3, vm.CalibrationOptions.Count);
            Assert.NotSame(before[0], vm.CalibrationOptions[0]);   // 真的重建了，不是原地不动
            Assert.Equal("Amend3a", vm.CalibrationProfileKey);
            Assert.Equal(dirtyBefore, vm.IsDirty);
        });

    [Fact]
    public Task BuildModelFromFields_KeepsTestCaliberOnTheRecipe()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await vm.LoadAsync();

            vm.EnableEta1Test = true;
            vm.LegacyDivideMaxHBy3 = false;
            vm.DcVoltageThreshold = 48;
            vm.DcSeriesMultiplier = 3;
            vm.LabelWidthMm = 80;
            vm.LabelHeightMm = 50;
            vm.AutoPrintLabel = true;
            vm.UseBarcode = true;
            vm.CalibrationProfileKey = "Amend3b";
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
            Assert.Equal(48, model.DcVoltageThreshold);
            Assert.Equal(3, model.DcSeriesMultiplier);
            Assert.Equal(80, model.LabelWidthMm);
            Assert.Equal(50, model.LabelHeightMm);
            Assert.True(model.AutoPrintLabel);
            Assert.True(model.UseBarcode);
            Assert.Equal("Amend3b", model.CalibrationProfileKey);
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
                Assert.Equal("Amend3b", saved.CalibrationProfileKey);
                Assert.Equal(48, saved.DcVoltageThreshold);
                Assert.Equal(80, saved.LabelWidthMm);

                // 全局列降级为「新建配方的默认值来源」，保存配方不得反过来改动它们。
                // 这里读的正是标了 Obsolete 的已迁移列——断言的目的就是确认它们没被反冲。
#pragma warning disable CS0618 // 合法用途：断言已迁移的全局列保持默认值
                var runtime = await db.RuntimeSettings.AsNoTracking().FirstAsync();
                Assert.True(runtime.LegacyDivideMaxHBy3, "global legacy-vacuum default must not be overwritten by a recipe save");
                Assert.Equal(60, runtime.DcVoltageThreshold);
                Assert.Equal(60, runtime.LabelWidthMm);
#pragma warning restore CS0618
            }

            // Auto 在落库时必须是空串（引擎据此按实测电压自动选档）
            vm.CalibrationProfileKey = ModelSettingsViewModel.AutoCalibrationKey;
            Assert.Equal(string.Empty, vm.BuildModelFromFields().CalibrationProfileKey);
        });

    [Fact]
    public Task ModelAndSystemSettings_SaveAndDirtyStateAreIndependent()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var modelVm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            var systemVm = new SystemSettingsViewModel(repo);
            await modelVm.LoadAsync();
            await systemVm.LoadAsync();

            double savedQHi = modelVm.QHi;
            modelVm.QHi = savedQHi + 1;
            systemVm.UseMockHardware = true;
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
            Assert.True(runtimeAfterSystemSave.UseMockHardware);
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
    public Task ApplyModelToFields_UsesCurrentDcMultiplierDefault()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await Task.CompletedTask;

            vm.ApplyModelToFields(new VacuumModelSetting
            {
                ModelName = "LEGACY",
                DcSeriesMultiplier = 0
            });

            Assert.Equal(2, vm.DcSeriesMultiplier);
        });

    [Fact]
    public Task SavingUnderAnotherExistingName_RequiresOverwriteApproval()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await vm.LoadAsync();
            vm.CanEditModels = true;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var rotateBox = Descendants(page).OfType<TextBox>().Single(box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == "RotateVol");
            double savedVoltage = vm.RotateVol;

            rotateBox.Text = "not-a-number";
            Assert.True(Validation.GetHasError(rotateBox));
            Assert.True(page.HasInvalidInputs());
            Assert.Equal(savedVoltage, vm.RotateVol);

            rotateBox.Text = "0";
            Assert.True(Validation.GetHasError(rotateBox));
            Assert.Equal(savedVoltage, vm.RotateVol);

            rotateBox.Text = 225.5.ToString(CultureInfo.InvariantCulture);
            Assert.False(Validation.GetHasError(rotateBox));
            Assert.False(page.HasInvalidInputs());
            Assert.Equal(225.5, vm.RotateVol);

            var powerRange = Descendants(page).OfType<RangeInputBox>().First();
            powerRange.LowerText = "800";
            powerRange.UpperText = "200";
            Assert.True(powerRange.HasRangeError);
            Assert.True(page.HasInvalidInputs());
        });

    [Fact]
    public Task Page_ReadOnlyMode_HidesEditActionsAndDisablesForm()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            string[] hiddenKeys = ["BtnCopyRecipe", "BtnDiscardRecipe", "BtnSaveRecipe", "BtnDelete", "BtnImportLegacy", "BtnNewRecipe"];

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
        });

    [Fact]
    public Task Page_IgnoresDisabledStepPlaceholdersButValidatesThemWhenEnabled()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await vm.LoadAsync();
            vm.CanEditModels = true;
            vm.EnableEta2Test = false;
            vm.EtaTime2 = 0;
            vm.PHosize2 = 0;

            var page = new ModelSettingsPageView { DataContext = vm };
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var eta2TimeBox = Descendants(page).OfType<TextBox>().Single(box => box.Name == "EtaTime2Box");
            Assert.False(eta2TimeBox.IsEnabled);
            Assert.False(page.HasInvalidInputs());

            vm.EnableEta2Test = true;
            page.UpdateLayout();
            Assert.True(eta2TimeBox.IsEnabled);
            Assert.Equal("0", eta2TimeBox.Text);
            var eta2Binding = BindingOperations.GetBindingExpression(
                eta2TimeBox, TextBox.TextProperty)!;
            var eta2Rule = Assert.IsType<NumericValidationRule>(
                eta2Binding.ParentBinding.ValidationRules.Single());
            Assert.True(eta2Rule.Integer);
            Assert.Equal(1, eta2Rule.Minimum);
            Assert.False(eta2Rule.Validate("0", CultureInfo.InvariantCulture).IsValid);
            Assert.True(page.HasInvalidInputs());

            vm.EtaTime2 = 1;
            vm.PHosize2 = 16;
            page.UpdateLayout();
            Assert.False(page.HasInvalidInputs());
        });

    [Fact]
    public Task Page_RecipeListShowsActiveRecipeAndConfigurationSummary()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            sample.UnitIsLiterPerSec = false;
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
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
            var vm = new ModelSettingsViewModel(repo, new LegacyImporter(_factory));
            await vm.LoadAsync();
            vm.CanEditModels = true;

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

            var qTimeBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "QTimeBox");
            var openHoleBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "OpenHosizeBox");
            var etaTimeBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "EtaTimeBox");
            var pHoleBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "PHosizeBox");
            var vacTimeBox = Descendants(page).OfType<TextBox>().Single(x => x.Name == "VacTimeBox");

            Assert.True(qTimeBox.IsEnabled);
            Assert.True(openHoleBox.IsEnabled);
            Assert.True(etaTimeBox.IsEnabled);
            Assert.True(pHoleBox.IsEnabled);
            Assert.True(vacTimeBox.IsEnabled);

            vm.EnableOpenTest = false;
            vm.EnableEta1Test = false;
            vm.EnableVacTest = false;
            page.UpdateLayout();

            Assert.False(qTimeBox.IsEnabled);
            Assert.False(openHoleBox.IsEnabled);
            Assert.False(etaTimeBox.IsEnabled);
            Assert.False(pHoleBox.IsEnabled);
            Assert.False(vacTimeBox.IsEnabled);
            Assert.Equal(0, vm.EstimatedTestDurationSeconds);

            var powerRange = Descendants(page).OfType<RangeInputBox>().First();
            powerRange.LowerText = "900";
            powerRange.UpperText = "100";
            Assert.False(page.EnsureInputsValidForSave(out string message));
            Assert.Contains(powerRange.Label, message);
            Assert.Contains(powerRange.Label, vm.StatusNotice);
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
