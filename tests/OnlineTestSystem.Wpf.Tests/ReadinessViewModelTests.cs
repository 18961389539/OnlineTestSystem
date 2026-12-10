using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 就绪灯的规则契约。
/// <para>
/// 两条红线必须被测试钉住：
/// ① 灯最高到黄——配置阻断这类"红色结论"由顶部告警条表达，灯不能也变红（否则现场看到两个故障）；
/// ② 五项必须能各自指出"所以会怎样"，尤其是"开了自动打印但没选打印机"这种<b>静默失效</b>
///   ——引擎会直接 return，标签就是不出来，而界面上原本一个字都没提。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class ReadinessViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task AllFiveReady_ShowsGreenReady() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        vm.Update(AllReady());

        Assert.Equal(ReadinessLevel.Ready, vm.Overall);
        Assert.Equal(0, vm.ProblemCount);
        Assert.False(vm.HasProblem);
        Assert.Equal(5, vm.Checks.Count);
        Assert.All(vm.Checks, c => Assert.Equal(ReadinessLevel.Ready, c.Level));
        Assert.False(string.IsNullOrWhiteSpace(vm.OverallText));
        AssertNoPlaceholder(vm);
    });

    [Fact]
    public Task MockMode_HardwareIsUnknown_NotReady() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        vm.Update(AllReady() with { MockMode = true });

        // 仿真模式没有真实设备可校验：不能冒充"就绪"
        var hardware = vm.Checks.Single(c => c.Key == "hardware");
        Assert.Equal(ReadinessLevel.Unknown, hardware.Level);
        Assert.Equal(ReadinessLevel.Unknown, vm.Overall);
        Assert.Equal(0, vm.ProblemCount);
    });

    [Fact]
    public Task OfflineDevice_IsBlockedCheck_ButLampStaysAmber() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        var devices = AllReady().Devices.ToArray();
        devices[1] = Snapshot(devices[1].Device, connected: false);
        vm.Update(AllReady() with { Devices = devices });

        var hardware = vm.Checks.Single(c => c.Key == "hardware");
        Assert.Equal(ReadinessLevel.Blocked, hardware.Level);
        Assert.Equal(1, vm.ProblemCount);

        // 红线：单行可以标"未就绪"，但整体灯只能是黄——红色交给顶部告警条
        Assert.Equal(ReadinessLevel.Attention, vm.Overall);
        AssertNoPlaceholder(vm);
    });

    [Fact]
    public Task ConfigurationBlocked_DoesNotDuplicateTheRedBanner() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        vm.Update(AllReady() with { ConfigurationBlocked = true });

        var model = vm.Checks.Single(c => c.Key == "model");
        Assert.Equal(ReadinessLevel.Blocked, model.Level);
        // 说明里必须指向顶部那条红条，而不是自己再喊一次"生产已暂停"
        Assert.Contains("C3003-B3", model.Detail, StringComparison.Ordinal);
        Assert.Equal(ReadinessLevel.Attention, vm.Overall);
    });

    [Fact]
    public Task NoActiveModel_IsBlocked() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        vm.Update(AllReady() with { ActiveModelName = "  " });

        Assert.Equal(ReadinessLevel.Blocked, vm.Checks.Single(c => c.Key == "model").Level);
    });

    [Theory]
    [InlineData(300.0, 50.0, 101.3)]   // 温度越界（Validator 上限 200）
    [InlineData(20.0, 120.0, 101.3)]   // 湿度越界
    [InlineData(20.0, 50.0, 0.0)]      // 气压必须大于 0
    public Task EnvironmentOutOfRange_IsAttention(double temp, double humidity, double pressure)
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var vm = new ReadinessViewModel();

            vm.Update(AllReady() with
            {
                TemperatureC = temp,
                HumidityRh = humidity,
                PressureKpa = pressure
            });

            var environment = vm.Checks.Single(c => c.Key == "environment");
            Assert.Equal(ReadinessLevel.Attention, environment.Level);
            Assert.Equal(1, vm.ProblemCount);
            AssertNoPlaceholder(vm);
        });

    [Fact]
    public Task AutoPrintWithoutPrinter_IsFlagged() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        // 引擎在缺打印机时直接 return，标签静默不打印——这条是就绪灯最实的价值
        vm.Update(AllReady() with { AutoPrintLabel = true, PrinterName = "   " });

        var print = vm.Checks.Single(c => c.Key == "print");
        Assert.Equal(ReadinessLevel.Attention, print.Level);
        Assert.False(string.IsNullOrWhiteSpace(print.Detail));
    });

    [Fact]
    public Task PendingRecords_AreCounted() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        vm.Update(AllReady() with { PendingRecords = 3 });

        var queue = vm.Checks.Single(c => c.Key == "queue");
        Assert.Equal(ReadinessLevel.Attention, queue.Level);
        Assert.Contains("3", queue.Detail, StringComparison.Ordinal);
        Assert.Equal(1, vm.ProblemCount);
    });

    [Fact]
    public Task Toggle_FlipsExpansionAndGlyph() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = new ReadinessViewModel();

        Assert.False(vm.IsExpanded);
        string collapsed = vm.ToggleGlyph;

        vm.ToggleExpandedCommand.Execute(null);

        Assert.True(vm.IsExpanded);
        Assert.NotEqual(collapsed, vm.ToggleGlyph);
    });

    private static void AssertNoPlaceholder(ReadinessViewModel vm)
    {
        Assert.DoesNotContain("{0}", vm.OverallText, StringComparison.Ordinal);
        foreach (var check in vm.Checks)
        {
            Assert.DoesNotContain("{0}", check.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("{1}", check.Detail, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(check.Title));
            Assert.False(string.IsNullOrWhiteSpace(check.Detail));
        }
    }

    private static ReadinessInputs AllReady() => new(
        Devices: new[]
        {
            Snapshot(DeviceKind.Io, true),
            Snapshot(DeviceKind.Pressure, true),
            Snapshot(DeviceKind.Electric, true),
            Snapshot(DeviceKind.TempHumi, true)
        },
        MockMode: false,
        ConfigurationBlocked: false,
        ActiveModelName: "C3003-B3",
        TemperatureC: 20,
        HumidityRh: 50,
        PressureKpa: 101.3,
        UseBarcode: true,
        AutoPrintLabel: false,
        PrinterName: string.Empty,
        PendingRecords: 0);

    private static DeviceHealthSnapshot Snapshot(DeviceKind kind, bool connected)
        => new(kind, "COM1", connected, null, null, 0, 0, string.Empty);
}
