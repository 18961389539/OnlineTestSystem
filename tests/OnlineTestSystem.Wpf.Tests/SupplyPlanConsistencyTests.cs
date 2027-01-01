using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 跨模块供电方案一致性回归（任务 14：电池产品供电方式统一解析）。
/// <para>
/// 同一个配方在「配方页 / 设备诊断 / 主界面」显示的供电方案必须完全一致，
/// 且必须与统一解析服务 <see cref="SupplyPlanResolver"/> 的结果一致。
/// 这里只做界面层的一致性断言：解析规则本身的组合覆盖在
/// tests/OnlineTestSystem.Tests/SupplyPlanResolverTests.cs。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class SupplyPlanConsistencyTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public SupplyPlanConsistencyTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_supply_ui_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "supply.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    /// <summary>
    /// 电池产品 + 配方写着交流：三处都必须显示「走直流电源」，并且都要报出配方冲突。
    /// 以前配方页会把下拉刷成生效类型，冲突在配方页直接消失，与主界面/引擎/报告说法不一。
    /// </summary>
    [Fact]
    public Task BatteryProductWithAcRecipe_AllModulesShowDcSupplyAndFlagConflict()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            var ctx = await BuildModulesAsync(hw, battery: true, configured: PowerSupplyType.Ac,
                enableAc: true, enableDc: true);

            // 统一解析服务：电池产品强制直流，配方冲突必须上报
            var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            Assert.Equal(PowerSupplyType.Dc, plan.SupplyType);
            Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
            Assert.True(plan.HasConfigurationConflict);
            Assert.True(plan.IsBatterySubstitute);

            string dcText = Loc.T("SupplyPlanDeviceDc", "PSU (DC)");
            string acText = Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)");

            // 配方页
            var recipePlan = ctx.Recipe.CurrentSupplyPlan();
            Assert.Equal(PowerSupplyType.Dc, recipePlan.SupplyType);
            Assert.Equal(SupplyDeviceKind.DcPowerSupply, recipePlan.Device);
            Assert.True(recipePlan.HasConfigurationConflict);
            Assert.Contains(dcText, ctx.Recipe.SupplyPlanText);
            Assert.DoesNotContain(acText, ctx.Recipe.SupplyPlanText);

            // 设备诊断
            Assert.Contains(dcText, ctx.Debug.SupplyPlanText);
            Assert.DoesNotContain(acText, ctx.Debug.SupplyPlanText);

            // 主界面
            Assert.Contains(dcText, ctx.Main.SupplyPlanText);
            Assert.DoesNotContain(acText, ctx.Main.SupplyPlanText);
            Assert.True(ctx.Main.SupplyPlanConflict);
        });

    /// <summary>非电池产品 + 交流配方：三处都显示 HEC-1110 程控供电，且无冲突。</summary>
    [Fact]
    public Task NonBatteryAcRecipe_AllModulesShowHec1110Supply()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            var ctx = await BuildModulesAsync(hw, battery: false, configured: PowerSupplyType.Ac,
                enableAc: true, enableDc: true);

            var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            Assert.Equal(PowerSupplyType.Ac, plan.SupplyType);
            Assert.Equal(SupplyDeviceKind.AcPowerSource, plan.Device);
            Assert.Equal(SupplyMode.Programmable, plan.Mode);
            Assert.True(plan.IsAvailable);
            Assert.False(plan.HasConfigurationConflict);

            string acText = Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)");
            string dcText = Loc.T("SupplyPlanDeviceDc", "PSU (DC)");

            Assert.Equal(SupplyDeviceKind.AcPowerSource, ctx.Recipe.CurrentSupplyPlan().Device);
            Assert.Contains(acText, ctx.Recipe.SupplyPlanText);
            Assert.Contains(acText, ctx.Debug.SupplyPlanText);
            Assert.Contains(acText, ctx.Main.SupplyPlanText);
            Assert.False(ctx.Main.SupplyPlanConflict);
            Assert.DoesNotContain(dcText, ctx.Main.SupplyPlanText);
        });

    /// <summary>非电池产品 + 直流配方：三处都必须显示数控直流电源。</summary>
    [Fact]
    public Task NonBatteryDcRecipe_AllModulesShowDcSupply()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            var ctx = await BuildModulesAsync(hw, battery: false, configured: PowerSupplyType.Dc,
                enableAc: true, enableDc: true);

            var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            Assert.Equal(PowerSupplyType.Dc, plan.SupplyType);
            Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);

            string dcText = Loc.T("SupplyPlanDeviceDc", "PSU (DC)");

            Assert.Equal(SupplyDeviceKind.DcPowerSupply, ctx.Recipe.CurrentSupplyPlan().Device);
            Assert.Contains(dcText, ctx.Recipe.SupplyPlanText);
            Assert.Contains(dcText, ctx.Debug.SupplyPlanText);
            Assert.Contains(dcText, ctx.Main.SupplyPlanText);
        });

    /// <summary>
    /// 两路程控电源都没启用：交流配方走 HEC-1110，主界面必须判为不可用并给出「交流电源未启用」原因。
    /// </summary>
    [Fact]
    public Task BothSuppliesDisabled_AcPlanUnavailableWithAcSourceDisabled()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            var ctx = await BuildModulesAsync(hw, battery: false, configured: PowerSupplyType.Ac,
                enableAc: false, enableDc: false);

            Assert.Equal(SupplyMode.Relay, ctx.Availability.Mode);

            var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            Assert.Equal(SupplyDeviceKind.AcPowerSource, plan.Device);
            Assert.False(plan.IsAvailable);
            Assert.Equal(SupplyPlanReasonCodes.AcSourceDisabled, plan.ReasonCode);

            string acText = Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)");
            Assert.Contains(acText, ctx.Recipe.SupplyPlanText);
            Assert.Contains(acText, ctx.Debug.SupplyPlanText);
            Assert.Contains(acText, ctx.Main.SupplyPlanText);
            Assert.False(ctx.Main.SupplyPlanAvailable);
            Assert.Contains(
                Loc.T("ErrSupplyAcSourceDisabled", "AC power source is disabled - Test Aborted"),
                ctx.Main.SupplyPlanDetail);
            Assert.DoesNotContain(Loc.T("SupplyPlanDeviceDc", "PSU (DC)"), ctx.Main.SupplyPlanText);
        });

    /// <summary>
    /// 所需电源没启用：主界面必须判为不可用并写明原因，
    /// 配方页仍只描述「会用哪一路」，两者的「能不能用」口径不冲突。
    /// </summary>
    [Fact]
    public Task RequiredSupplyDisabled_MainWindowReportsUnavailableWithReason()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            // 直流配方，但工位只启用了交流电源 → 直流电源不可用
            var ctx = await BuildModulesAsync(hw, battery: false, configured: PowerSupplyType.Dc,
                enableAc: true, enableDc: false);

            var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            Assert.False(plan.IsAvailable);
            Assert.Equal(SupplyPlanReasonCodes.DcSupplyDisabled, plan.ReasonCode);

            Assert.False(ctx.Main.SupplyPlanAvailable);
            Assert.Contains(
                Loc.T("ErrSupplyDcSupplyDisabled", "DC power supply is disabled"),
                ctx.Main.SupplyPlanDetail);
        });

    /// <summary>
    /// 同一份配方在三处解析出的方案必须逐字段相同（不只是设备名相同）。
    /// </summary>
    [Fact]
    public Task AllModules_ResolveIdenticalSupplyPlan()
        => _ui.RunAsync(async () =>
        {
            await using var hw = new HardwareManager();
            var ctx = await BuildModulesAsync(hw, battery: true, configured: PowerSupplyType.Ac,
                enableAc: true, enableDc: true);

            var expected = SupplyPlanResolver.Default.ResolveSupplyPlan(ctx.Model, ctx.Availability, 220);
            var fromRecipe = ctx.Recipe.CurrentSupplyPlan();

            Assert.Equal(expected.Mode, fromRecipe.Mode);
            Assert.Equal(expected.SupplyType, fromRecipe.SupplyType);
            Assert.Equal(expected.ConfiguredSupplyType, fromRecipe.ConfiguredSupplyType);
            Assert.Equal(expected.IsBatteryProduct, fromRecipe.IsBatteryProduct);
            Assert.Equal(expected.Device, fromRecipe.Device);
            Assert.Equal(expected.HasConfigurationConflict, fromRecipe.HasConfigurationConflict);
            Assert.Equal(expected.ReasonCode, fromRecipe.ReasonCode);
            Assert.Equal(expected.TestVoltage, fromRecipe.TestVoltage);
            Assert.Equal(expected.RatedFrequencyHz, fromRecipe.RatedFrequencyHz);
        });

    private sealed record ModuleContext(
        VacuumModelSetting Model,
        ModelSettingsViewModel Recipe,
        DeviceDebugViewModel Debug,
        MainViewModel Main,
        HardwareAvailability Availability);

    /// <summary>
    /// 按给定供电配置铺一套模块：同一个配方分别灌进配方页、设备诊断与主界面，
    /// 返回各模块实例与工位可用性快照，供一致性断言使用。
    /// </summary>
    private async Task<ModuleContext> BuildModulesAsync(
        HardwareManager hw,
        bool battery,
        PowerSupplyType configured,
        bool enableAc,
        bool enableDc)
    {
        var repo = new OnlineTestRepository(_factory);

        // 配方：直接改激活机型，字段与线上一致（PowerSupplyType 是配方原始字段，不做归一化）
        var model = await repo.GetActiveModelAsync();
        model.IsBatteryProduct = battery;
        model.PowerSupplyType = configured;
        await repo.SaveOrUpdateModelAsync(model);
        await repo.ActivateModelWithAuditAsync(model.ModelName, null);

        // 工位设置：供电模式由「两路是否启用」推导
        var settings = await repo.GetRuntimeSettingsAsync();
        settings.UseMockHardware = true;
        settings.EnableAcPowerSource = enableAc;
        settings.EnablePowerSupply = enableDc;
        await repo.SaveRuntimeSettingsAsync(settings);

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);

        // 配方页
        var recipe = new ModelSettingsViewModel(repo);
        await recipe.LoadAsync();
        recipe.ApplyModelToFields(model);

        // 设备诊断
        var debug = new DeviceDebugViewModel(hw, repo);
        await debug.InitializeAsync();

        // 主界面
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var main = new MainViewModel(repo, hw, engine);
        await main.ReloadConfigurationAsync();

        var availability = HardwareAvailability.FromSettings(
            settings, hw.AcPowerSource.IsConnected, hw.PowerSupply.IsConnected);

        return new ModuleContext(model, recipe, debug, main, availability);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
