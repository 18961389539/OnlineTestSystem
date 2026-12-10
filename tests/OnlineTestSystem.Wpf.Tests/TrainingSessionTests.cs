using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 演练会话的契约。
/// <para>
/// 这里守的是最要命的两件事：
/// ① 只有管理员能进（权限位 <see cref="AppPermission.TrainingMode"/>）；
/// ② 进入后 <b>硬件真的切到了 Mock</b>，退出后 <b>真的回到数据库里的设置</b>——
///    如果只改界面标志，演练就会在真实台架上跑出真实开关量，并让人以为"结果没落库所以没事"。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class TrainingSessionTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_training_{Guid.NewGuid():N}");

    [Fact]
    public void TrainingModePermission_BelongsToAdministratorOnly()
    {
        Assert.True(RolePermissions.Has(UserRole.Administrator, AppPermission.TrainingMode));
        Assert.False(RolePermissions.Has(UserRole.Inspector, AppPermission.TrainingMode));
        Assert.False(RolePermissions.Has(UserRole.Operator, AppPermission.TrainingMode));
    }

    [Fact]
    public void Session_IsIdempotent_AndClearsStateOnExit()
    {
        var session = new TrainingSession();
        Assert.False(session.IsActive);

        session.Enter();
        Assert.True(session.IsActive);
        Assert.NotNull(session.StartedAt);

        DateTimeOffset? started = session.StartedAt;
        session.Enter(); // 重复进入不改变开始时间
        Assert.Equal(started, session.StartedAt);

        session.IsScriptExpanded = true;
        session.Exit();
        Assert.False(session.IsActive);
        Assert.Null(session.StartedAt);
        Assert.False(session.IsScriptExpanded); // 退出后剧本收起，下次进来是干净的

        session.Exit(); // 重复退出无副作用
        Assert.False(session.IsActive);
    }

    [Fact]
    public Task EnterAndExit_SwitchRealHardwareModeThroughTheSavedSettings() => _ui.RunAsync(async () =>
    {
        var (vm, _) = await BuildViewModelAsync();

        Assert.False(vm.Training.IsActive);
        Assert.False(vm.IsMockMode);                 // 数据库里默认是真实硬件
        Assert.True(vm.CanStartTraining);

        Assert.True(await vm.EnterTrainingAsync());
        Assert.True(vm.Training.IsActive);
        // 关键：不是界面骗自己，而是运行时设置被改成 Mock（HardwareManager 按它选设备）
        Assert.True(vm.IsMockMode);
        Assert.True(vm.RuntimeSettings.UseMockHardware);
        Assert.False(vm.CanStartTraining);           // 已在演练中，入口关闭
        Assert.True(vm.CanExitTraining);

        await vm.ExitTrainingAsync();
        Assert.False(vm.Training.IsActive);
        // 退出后重新读库：真实模式回来，且没有把 Mock 写进数据库
        Assert.False(vm.IsMockMode);
        Assert.False(vm.RuntimeSettings.UseMockHardware);
        Assert.True(vm.CanStartTraining);
    });

    [Fact]
    public Task TrainingOverride_IsNotPersistedToDatabase() => _ui.RunAsync(async () =>
    {
        var (vm, factory) = await BuildViewModelAsync();

        Assert.True(await vm.EnterTrainingAsync());

        // 演练只在进程内强制 Mock；数据库里必须仍是 false，
        // 否则下次开机还是 Mock，产线会"测了半天没数据"。
        await using var db = await factory.CreateDbContextAsync();
        var settings = await db.RuntimeSettings.FirstAsync();
        Assert.False(settings.UseMockHardware);

        await vm.ExitTrainingAsync();
    });

    [Fact]
    public Task CannotStartWhileTesting() => _ui.RunAsync(async () =>
    {
        var (vm, _) = await BuildViewModelAsync();

        vm.IsTesting = true;
        Assert.False(vm.CanStartTraining);
        Assert.False(await vm.EnterTrainingAsync());   // 拒绝进入，也不会切硬件
        Assert.False(vm.Training.IsActive);

        vm.IsTesting = false;
        Assert.True(vm.CanStartTraining);
    });

    private async Task<(MainViewModel Vm, TestDbFactory Factory)> BuildViewModelAsync()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, $"training_{Guid.NewGuid():N}.db")}")
            .Options;
        var factory = new TestDbFactory(options);

        await using (var db = await factory.CreateDbContextAsync())
            await DatabaseInitializer.InitializeAsync(db);

        var hw = new HardwareManager();
        var vm = new MainViewModel(
            new OnlineTestRepository(factory),
            hw,
            new Core.Services.TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi));
        await vm.ReloadConfigurationAsync();
        return (vm, factory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
