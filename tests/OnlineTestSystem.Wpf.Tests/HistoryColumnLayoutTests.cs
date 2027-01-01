using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 旧版本历史页会把用户列宽写进 ui-prefs.txt（RecId 145 / Sn 125）；本机 110% 字号下 18 位编号会被截断。
/// 关键追溯列的最小可读宽度必须保持不低于当前 XAML 设定，加载旧偏好时据此抬升。
/// </summary>
public class HistoryColumnLayoutTests
{
    [Theory]
    [InlineData("RecId", 175)]
    [InlineData("Sn", 160)]
    [InlineData("ModelName", 0)]
    [InlineData("TestOpenPower", 0)]
    public void MinimumReadableColumnWidth_OnlyConstrainsTraceabilityColumns(string key, double expected)
        => Assert.Equal(expected, HistoryPageView.MinimumReadableColumnWidth(key));
}
