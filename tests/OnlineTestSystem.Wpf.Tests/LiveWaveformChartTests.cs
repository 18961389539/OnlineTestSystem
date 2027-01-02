using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 实时曲线：功率 / 风量 / 真空度三条线，带缺口（null）不连线；
/// 待机占位零采样仍显示空态提示，真实非零采样隐藏提示并开始描线。
/// </summary>
[Collection(WpfCollection.Name)]
public class LiveWaveformChartTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task EmptyOrZeroSamples_ShowHint_AndRealSamples_HideIt() => ui.RunAsync(() =>
    {
        var samples = new ObservableCollection<WaveformSample>();
        var chart = new LiveWaveformChart { Samples = samples, Width = 320, Height = 180 };
        var host = new Border { Child = chart, Width = 320, Height = 180 };
        host.Measure(new Size(320, 180));
        host.Arrange(new Rect(0, 0, 320, 180));
        host.UpdateLayout();

        var hint = Assert.IsAssignableFrom<FrameworkElement>(chart.FindName("EmptyHint"));
        var powerLine = Assert.IsAssignableFrom<Path>(chart.FindName("PowerLine"));
        var flowLine = Assert.IsAssignableFrom<Path>(chart.FindName("FlowLine"));
        var vacuumLine = Assert.IsAssignableFrom<Path>(chart.FindName("VacuumLine"));
        Assert.Equal(Visibility.Visible, hint.Visibility);

        // 占位零采样：仍视为空态
        samples.Add(new WaveformSample(0));
        host.UpdateLayout();
        Assert.Equal(Visibility.Visible, hint.Visibility);

        // 真实非零采样：隐藏提示并开始描线（功率 + 风量 + 真空度）
        samples.Add(new WaveformSample(826.9, 45.2, 1.8));
        samples.Add(new WaveformSample(830.1, 45.6, 1.9));
        host.UpdateLayout();
        Assert.Equal(Visibility.Collapsed, hint.Visibility);
        Assert.NotNull(powerLine.Data);
        Assert.NotNull(flowLine.Data);
        Assert.NotNull(vacuumLine.Data);

        // 图例显示最新实测值与配方单位
        var flowLegend = Assert.IsAssignableFrom<TextBlock>(chart.FindName("TxtFlowValue"));
        var vacuumLegend = Assert.IsAssignableFrom<TextBlock>(chart.FindName("TxtVacuumValue"));
        Assert.Equal("45.60 L/s", flowLegend.Text);
        Assert.Equal("1.90 kPa", vacuumLegend.Text);

        // 清空后回到空态
        samples.Clear();
        host.UpdateLayout();
        Assert.Equal(Visibility.Visible, hint.Visibility);
        Assert.Null(powerLine.Data);
        Assert.Null(flowLine.Data);
        Assert.Null(vacuumLine.Data);
        return Task.CompletedTask;
    });

    [Fact]
    public Task NullFlowOrVacuum_LeavesGap_AndUsesConfiguredUnits() => ui.RunAsync(() =>
    {
        var samples = new ObservableCollection<WaveformSample>
        {
            new(800, 40.0, 1.2),
            new(810, null, null),
            new(820, 42.0, 1.3)
        };
        var chart = new LiveWaveformChart
        {
            Samples = samples, Width = 320, Height = 180, FlowUnit = "CFM", VacuumUnit = "inH2O"
        };
        var host = new Border { Child = chart, Width = 320, Height = 180 };
        host.Measure(new Size(320, 180));
        host.Arrange(new Rect(0, 0, 320, 180));
        host.UpdateLayout();

        var flowLegend = Assert.IsAssignableFrom<TextBlock>(chart.FindName("TxtFlowValue"));
        var vacuumLegend = Assert.IsAssignableFrom<TextBlock>(chart.FindName("TxtVacuumValue"));
        Assert.Equal("42.00 CFM", flowLegend.Text);
        Assert.Equal("1.30 inH2O", vacuumLegend.Text);
        return Task.CompletedTask;
    });
}
