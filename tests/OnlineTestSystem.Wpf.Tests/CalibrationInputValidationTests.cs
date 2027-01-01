using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 校准页行内校验的拦截契约。
/// <para>
/// 关键点不是"红框会不会亮"，而是<b>红框亮着时保存会不会照样写回旧值</b>。
/// 因为校验规则用 <c>ValidationStep=RawProposedValue</c>，非法输入不会回写属性，
/// ViewModel 里仍是上一份合法值——不显式拦下，点保存就会"成功"地保存旧数字，
/// 现场只看到一条绿色成功提示。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationInputValidationTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_calib_page_{Guid.NewGuid():N}");

    [Fact]
    public Task InvalidCoefficient_IsBlockedAndNotWrittenBack() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, vm) = BuildPage();

        var box = FindCoefficientBox(page, nameof(CalibrationViewModel.KOpenQ));
        double before = vm.KOpenQ;

        // 让输入框拿到 0（合法数字，但系数必须严格大于 0）
        box.Text = "0";
        Assert.False(page.EnsureInputsValid(out string message));

        // 提示里点名了具体那个输入框，否则用户不知道 7 个系数里该改哪个
        string label = ToolTipAssistant.GetTitle(box) ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(label));
        Assert.Contains(label, message, StringComparison.Ordinal);

        // 非法值没有写回 ViewModel —— 这正是"必须拦保存"的原因
        Assert.Equal(before, vm.KOpenQ);
    });

    [Fact]
    public Task NonNumericCoefficient_IsBlocked() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, vm) = BuildPage();

        var box = FindCoefficientBox(page, nameof(CalibrationViewModel.KRpm));
        box.Text = "abc";

        Assert.False(page.EnsureInputsValid(out _));
        Assert.Equal(1.0, vm.KRpm);
    });

    [Fact]
    public Task EmptyCoefficient_IsBlocked() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, _) = BuildPage();

        var box = FindCoefficientBox(page, nameof(CalibrationViewModel.KEta));
        box.Text = "   ";

        Assert.False(page.EnsureInputsValid(out _));
    });

    [Fact]
    public Task ValidCoefficient_IsAcceptedAndWrittenBack() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, vm) = BuildPage();

        var box = FindCoefficientBox(page, nameof(CalibrationViewModel.KP2));
        box.Text = "1.25";

        Assert.True(page.EnsureInputsValid(out string message));
        Assert.Empty(message);
        Assert.Equal(1.25, vm.KP2, 6);
    });

    [Fact]
    public Task StandardVoltage_IsCoveredToo() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, _) = BuildPage();

        // 标准电压同样参与换算，0V 会让整条换算链失效，必须一并拦下
        var box = FindCoefficientBox(page, nameof(CalibrationViewModel.StandardVoltage));
        box.Text = "0";

        Assert.False(page.EnsureInputsValid(out _));
    });

    [Fact]
    public Task HoleFactorInputs_AreCoveredByTheSameScanner() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (page, vm) = BuildPage();
        vm.AddHoleFactorCommand.Execute(null);
        page.UpdateLayout();

        var factorBox = FindCoefficientBox(page, "Factor");
        factorBox.Text = "0";
        Assert.False(page.EnsureInputsValid(out string message));
        Assert.False(string.IsNullOrWhiteSpace(ToolTipAssistant.GetTitle(factorBox)));
        Assert.Contains(ToolTipAssistant.GetTitle(factorBox)!, message, StringComparison.Ordinal);

        factorBox.Text = "1.5";
        page.UpdateLayout();
        Assert.True(page.EnsureInputsValid(out _));
    });

    private (CalibrationPageView Page, CalibrationViewModel Vm) BuildPage()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "calib.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var repo = new OnlineTestRepository(factory);
        var vm = new CalibrationViewModel(repo);

        var page = new CalibrationPageView();
        page.BindCalibrationForTests(vm);
        page.Measure(new Size(1200, 900));
        page.Arrange(new Rect(0, 0, 1200, 900));
        page.UpdateLayout();

        return (page, vm);
    }

    /// <summary>按绑定路径找输入框：比按名字找稳，字段改名时测试会直接失败而不是测错控件。</summary>
    private static TextBox FindCoefficientBox(DependencyObject root, string propertyName)
    {
        var match = VisualDescendants(root)
            .OfType<TextBox>()
            .FirstOrDefault(box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == propertyName);

        Assert.True(match is not null, $"页面上找不到绑定到 {propertyName} 的输入框");
        return match!;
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

    /// <summary>项目内的测试夹具惯例：每个测试文件自带一份最小 IDbContextFactory。</summary>
    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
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
}
