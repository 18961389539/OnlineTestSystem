using CommunityToolkit.Mvvm.ComponentModel;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 培训演练会话的状态机。
/// <para>
/// 它只做三件事：记住"现在是不是演练中"、何时开始、以及状态变化时通知界面。
/// <b>不碰硬件、不碰数据库</b>——强制 Mock、禁打印这些副作用由 <c>MainViewModel</c>
/// 在既有路径上做，这样演练和真实运行走的是同一条代码路径，
/// 不会出现"演练能跑、真机不能跑"的分叉。
/// </para>
/// <para>
/// 安全边界必须写清楚：Mock 只伪造<b>读数</b>。上电/断电、气缸、拔插传感器都是真实动作，
/// 所以演练并不是零风险，只是零数据风险。进入前必须由管理员授权，并确认台架上没有产品。
/// </para>
/// </summary>
public sealed partial class TrainingSession : ObservableObject
{
    [ObservableProperty] private bool _isActive;

    /// <summary>本次演练开始时间；未进入演练时为 null。</summary>
    [ObservableProperty] private DateTimeOffset? _startedAt;

    /// <summary>演练剧本是否展开（界面上 3 张剧本卡）。</summary>
    [ObservableProperty] private bool _isScriptExpanded;

    /// <summary>进入演练。重复调用无副作用。</summary>
    public void Enter()
    {
        if (IsActive) return;
        StartedAt = DateTimeOffset.Now;
        IsActive = true;
    }

    /// <summary>退出演练。重复调用无副作用。</summary>
    public void Exit()
    {
        if (!IsActive) return;
        IsActive = false;
        StartedAt = null;
        IsScriptExpanded = false;
    }
}
