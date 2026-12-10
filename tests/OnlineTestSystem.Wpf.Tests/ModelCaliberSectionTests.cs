using System.IO;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 「高级 / 兼容口径」折叠区与生产中机种提示的契约。
/// <para>
/// 折叠本身是纯样式；真正要守住的是两件事：
/// ① 有非默认值时<b>必须自动展开并可见</b>——折叠着又不提示，等于把改过的换算口径藏起来；
/// ② 编辑的正是生产中机种时要明说"保存立即影响主测试台"。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class ModelCaliberSectionTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_caliber_{Guid.NewGuid():N}");

    private (ModelSettingsViewModel Vm, ModelSettingsPageView Page) Build()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "caliber.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var vm = new ModelSettingsViewModel(new OnlineTestRepository(factory), new LegacyImporter(factory));
        var page = new ModelSettingsPageView { DataContext = vm };
        page.Measure(new Size(1400, 900));
        page.Arrange(new Rect(0, 0, 1400, 900));
        page.UpdateLayout();
        return (vm, page);
    }

    [Fact]
    public Task FreshModel_IsNotCustom_AndSectionStaysCollapsed() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();

        vm.NewBlankRecipe();

        Assert.False(vm.HasCustomCaliber);
        Assert.False(vm.HasCustomLegacyVacuum);
        Assert.False(vm.HasCustomDcSettings);
        Assert.False(vm.IsCaliberExpanded);
    });

    [Fact]
    public Task CustomValue_AutoExpandsSection_AndFlagsBadge() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();
        vm.NewBlankRecipe();
        Assert.False(vm.IsCaliberExpanded);

        // 只改直流倍率：从默认 2.0 改成 2.5
        vm.DcSeriesMultiplier = 2.5;

        Assert.True(vm.HasCustomDcSettings);
        Assert.True(vm.HasCustomCaliber);
        Assert.True(vm.IsCaliberExpanded); // 否则用户看不到自己改过的口径
    });

    [Fact]
    public Task LegacyVacuumToggleOff_CountsAsCustom() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();
        vm.NewBlankRecipe();

        // 实体默认是 true（按旧版负压/3 口径），关掉就是非默认
        vm.LegacyDivideMaxHBy3 = false;

        Assert.True(vm.HasCustomLegacyVacuum);
        Assert.True(vm.HasCustomCaliber);
        Assert.True(vm.IsCaliberExpanded);
    });

    [Fact]
    public Task UserCanCollapseEvenWhenCustom_ButEditingValueReopens() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();
        vm.NewBlankRecipe();
        vm.DcVoltageThreshold = 45;
        Assert.True(vm.IsCaliberExpanded);

        // 用户自己收起：不要跟他抢
        vm.ToggleCaliberCommand.Execute(null);
        Assert.False(vm.IsCaliberExpanded);

        // 再次改动（已经是自定义状态）不应把折叠区重新弹开
        vm.RefreshCaliberState();
        Assert.False(vm.IsCaliberExpanded);
    });

    [Fact]
    public Task ToggleCommand_FlipsExpandedState() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();

        Assert.False(vm.IsCaliberExpanded);
        vm.ToggleCaliberCommand.Execute(null);
        Assert.True(vm.IsCaliberExpanded);
        vm.ToggleCaliberCommand.Execute(null);
        Assert.False(vm.IsCaliberExpanded);
    });

    /// <summary>
    /// 展开/收起只是展示动作，绝不能把配方标脏。
    /// 标脏会凭空空亮"保存"按钮，并把「选用」锁住（CanActivateSelectedModel 要求 !IsDirty），
    /// 用户点一下折叠区就发现机种选不了了。
    /// </summary>
    [Fact]
    public Task TogglingSection_DoesNotMarkRecipeDirty() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();
        // 空白新建本身就是要保存的新配方（会正常标脏），这里要的是"干净状态"，
        // 所以走载入已有配方这条路。
        await vm.LoadAsync();
        Assert.False(vm.IsDirty);

        bool before = vm.IsCaliberExpanded;
        vm.ToggleCaliberCommand.Execute(null);
        Assert.NotEqual(before, vm.IsCaliberExpanded);
        Assert.False(vm.IsDirty);

        // 反过来，真正改口径仍然要标脏，否则改了不提示保存
        vm.DcSeriesMultiplier = 2.5;
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public Task EditingActiveModel_ShowsImpactHint() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();

        vm.ActiveModelName = "C3003-B3";
        vm.EditingModelName = "C3003-B3";
        Assert.True(vm.IsEditingActiveModel);
        Assert.True(vm.ShowActiveModelImpactHint);

        vm.EditingModelName = "C4004-B1";
        Assert.False(vm.IsEditingActiveModel);
        Assert.False(vm.ShowActiveModelImpactHint);
    });

    [Fact]
    public Task SwitchingModel_ExpandsSectionWhenThatRecipeIsCustomized() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = Build();

        var customized = new VacuumModelSetting
        {
            ModelName = "DC-200W",
            EnableOpenTest = true,
            QTime = 4,
            OpenHosize = 12,
            PHosize = 12,
            RotateVol = 24,
            DcVoltageThreshold = 30,
            DcSeriesMultiplier = 3.5
        };

        vm.ApplyModelToFields(customized);

        // 切换机种时要强制展开：这是用户第一次看到这份配方
        Assert.True(vm.HasCustomDcSettings);
        Assert.True(vm.IsCaliberExpanded);
    });

    [Fact]
    public Task CollapsedContent_IsBoundToExpandedState() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, page) = Build();
        vm.NewBlankRecipe();
        page.UpdateLayout();

        // 折叠时口径输入框不该出现在界面上（Visibility=Collapsed），否则"折叠"只是视觉错觉
        Assert.True(vm.IsCaliberExpanded == false);
        var dcBoxes = VisualDescendants(page)
            .OfType<System.Windows.Controls.TextBox>()
            .Where(box => box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.ParentBinding.Path.Path
                          is nameof(ModelSettingsViewModel.DcVoltageThreshold) or nameof(ModelSettingsViewModel.DcSeriesMultiplier))
            .ToArray();

        Assert.NotEmpty(dcBoxes);
        Assert.All(dcBoxes, box => Assert.False(IsEffectivelyVisible(box, page)));

        vm.ToggleCaliberCommand.Execute(null);
        page.UpdateLayout();
        Assert.All(dcBoxes, box => Assert.True(IsEffectivelyVisible(box, page)));
    });

    /// <summary>
    /// 逐级看 Visibility 而不是 IsVisible：页面没有挂进窗口时 IsVisible 恒为 false，
    /// 那样"折叠"的断言会假通过（永远看不到），测不出折叠到底生效没有。
    /// </summary>
    private static bool IsEffectivelyVisible(DependencyObject element, DependencyObject root)
    {
        var current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
            if (ReferenceEquals(current, root)) return true;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return true;
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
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
