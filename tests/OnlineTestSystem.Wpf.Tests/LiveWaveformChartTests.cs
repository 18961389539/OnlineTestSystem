using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 实时波形空态：真机待机时集合里可能已有一条 (0, 0) 采样，或者只有空集合；
/// 两种情况都应显示「测试开始后显示…」提示，不能留一块让人误以为曲线没画出来的空白网格。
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
        Assert.Equal(Visibility.Visible, hint.Visibility);

        // 占位零采样：仍视为空态
        samples.Add(new WaveformSample(0, 0));
        host.UpdateLayout();
        Assert.Equal(Visibility.Visible, hint.Visibility);

        // 真实非零采样：隐藏提示并开始描线
        samples.Add(new WaveformSample(826.9, 4.28));
        host.UpdateLayout();
        Assert.Equal(Visibility.Collapsed, hint.Visibility);

        // 清空后回到空态
        samples.Clear();
        host.UpdateLayout();
        Assert.Equal(Visibility.Visible, hint.Visibility);
        return Task.CompletedTask;
    });
}
