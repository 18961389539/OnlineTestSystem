using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 无边框最大化窗口必须钳到显示器工作区（rcWork）而不是整块显示器（rcMonitor）：
/// 取 rcMonitor 时窗口底部会被任务栏盖住（本机实测 1920×1080 屏幕、工作区仅 1920×1030）。
/// 这里锁定边界计算，覆盖任务栏位于下/左/上及副屏的情况。
/// </summary>
public class MaximizedWorkAreaTests
{
    private static MaximizedWorkArea.RECT Rect(int left, int top, int right, int bottom)
        => new() { Left = left, Top = top, Right = right, Bottom = bottom };

    [Fact]
    public void Compute_UsesWorkArea_WhenTaskbarIsAtBottom()
    {
        // 本机实测：显示器 0..1920×1080，底部任务栏 50px，工作区 0..1920×1030
        var result = MaximizedWorkArea.Compute(Rect(0, 0, 1920, 1080), Rect(0, 0, 1920, 1030));

        Assert.Equal(0, result.MaxPositionX);
        Assert.Equal(0, result.MaxPositionY);
        Assert.Equal(1920, result.MaxSizeX);
        Assert.Equal(1030, result.MaxSizeY);
    }

    [Fact]
    public void Compute_ReturnsZeroOffset_WhenMonitorIsNotAtOrigin()
    {
        // 副屏在主屏右侧（rcMonitor 不自 0,0 开始）：MaxPosition 是相对该显示器左上角的偏移
        var result = MaximizedWorkArea.Compute(Rect(1920, 0, 3840, 1080), Rect(1920, 0, 3840, 1040));

        Assert.Equal(0, result.MaxPositionX);
        Assert.Equal(0, result.MaxPositionY);
        Assert.Equal(1920, result.MaxSizeX);
        Assert.Equal(1040, result.MaxSizeY);
    }

    [Fact]
    public void Compute_ShiftsMaxPosition_WhenTaskbarIsOnLeftOrTop()
    {
        // 左侧任务栏：工作区从 x=60 开始，最大化矩形整体右移并变窄
        var left = MaximizedWorkArea.Compute(Rect(0, 0, 1920, 1080), Rect(60, 0, 1920, 1080));
        Assert.Equal(60, left.MaxPositionX);
        Assert.Equal(0, left.MaxPositionY);
        Assert.Equal(1860, left.MaxSizeX);
        Assert.Equal(1080, left.MaxSizeY);

        // 顶部任务栏：副屏 rcMonitor 为 -1920..0，工作区从 y=50 开始
        var top = MaximizedWorkArea.Compute(Rect(-1920, 0, 0, 1080), Rect(-1920, 50, 0, 1080));
        Assert.Equal(0, top.MaxPositionX);
        Assert.Equal(50, top.MaxPositionY);
        Assert.Equal(1920, top.MaxSizeX);
        Assert.Equal(1030, top.MaxSizeY);
    }

    [Fact]
    public void Compute_KeepsMinimumUsableSize_WhenWorkAreaIsDegenerate()
    {
        var result = MaximizedWorkArea.Compute(Rect(0, 0, 1920, 1080), Rect(0, 0, 0, 0));

        Assert.Equal(0, result.MaxPositionX);
        Assert.Equal(0, result.MaxPositionY);
        Assert.Equal(320, result.MaxSizeX);
        Assert.Equal(240, result.MaxSizeY);
    }

    [Fact]
    public void ClampIntoWorkArea_MovesRestoredWindowUp_WhenBottomExtendsUnderTaskbar()
    {
        // 本机实测的「最大化 → 还原」：1360×820 DIP @125% = 1700×1025 物理像素，起点 (160,160)，
        // 底边 1185 超过工作区底边 1030；应整体上移，尺寸不变。
        var result = MaximizedWorkArea.ClampIntoWorkArea(
            Rect(160, 160, 1860, 1185), Rect(0, 0, 1920, 1030));

        Assert.Equal(160, result.Left);
        Assert.Equal(5, result.Top);
        Assert.Equal(1860, result.Right);
        Assert.Equal(1030, result.Bottom);
        Assert.Equal(1700, result.Right - result.Left);
        Assert.Equal(1025, result.Bottom - result.Top);
    }

    [Fact]
    public void ClampIntoWorkArea_ShrinksWindowLargerThanWorkArea()
    {
        var result = MaximizedWorkArea.ClampIntoWorkArea(
            Rect(-100, -50, 2000, 1200), Rect(0, 0, 1920, 1030));

        Assert.Equal(0, result.Left);
        Assert.Equal(0, result.Top);
        Assert.Equal(1920, result.Right);
        Assert.Equal(1030, result.Bottom);
    }

    [Fact]
    public void ClampIntoWorkArea_ReturnsSameRect_WhenAlreadyInsideWorkArea()
    {
        var window = Rect(100, 80, 1100, 780);
        var result = MaximizedWorkArea.ClampIntoWorkArea(window, Rect(0, 0, 1920, 1030));

        Assert.Equal(window.Left, result.Left);
        Assert.Equal(window.Top, result.Top);
        Assert.Equal(window.Right, result.Right);
        Assert.Equal(window.Bottom, result.Bottom);
    }
}
