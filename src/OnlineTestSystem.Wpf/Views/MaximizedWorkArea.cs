using System.Runtime.InteropServices;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 无边框最大化窗口的工作区钳制计算。
/// <para>
/// WindowStyle=None + WindowChrome 下，系统默认把最大化窗口铺满整块显示器（rcMonitor），
/// 底部任务栏会盖住窗口最下面的内容。这里把最大化矩形改取显示器工作区（rcWork）：
/// 任务栏在下/左/上/右或窗口位于副屏时，都能完整露出页面底部。
/// </para>
/// </summary>
internal static class MaximizedWorkArea
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>
    /// WM_GETMINMAXINFO 需要的结果：MaxPosition 相对显示器左上角，MaxSize 为窗口尺寸（物理像素）。
    /// </summary>
    internal readonly record struct Result(int MaxPositionX, int MaxPositionY, int MaxSizeX, int MaxSizeY);

    private const int MinMaxWidth = 320;
    private const int MinMaxHeight = 240;

    /// <summary>按工作区计算最大化位置与尺寸；工作区退化到 0 时保留最小可用尺寸。</summary>
    internal static Result Compute(RECT monitor, RECT work)
    {
        int width = Math.Max(MinMaxWidth, work.Right - work.Left);
        int height = Math.Max(MinMaxHeight, work.Bottom - work.Top);
        return new Result(
            MaxPositionX: work.Left - monitor.Left,
            MaxPositionY: work.Top - monitor.Top,
            MaxSizeX: width,
            MaxSizeY: height);
    }

    /// <summary>
    /// 把普通窗口矩形挪进工作区：尺寸超过工作区时收缩到工作区大小，再按右/下/左/上顺序平移回来。
    /// 用于「最大化 → 还原」后 RestoreBounds 仍按整屏居中或旧坐标、底部伸到任务栏后面的场景。
    /// </summary>
    internal static RECT ClampIntoWorkArea(RECT window, RECT work)
    {
        int workWidth = Math.Max(1, work.Right - work.Left);
        int workHeight = Math.Max(1, work.Bottom - work.Top);
        int width = Math.Clamp(window.Right - window.Left, 1, workWidth);
        int height = Math.Clamp(window.Bottom - window.Top, 1, workHeight);
        int left = window.Left;
        int top = window.Top;

        if (left + width > work.Right) left = work.Right - width;
        if (left < work.Left) left = work.Left;
        if (top + height > work.Bottom) top = work.Bottom - height;
        if (top < work.Top) top = work.Top;

        return new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }
}
