using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 IO 启动按钮部分（partial 拆分）。
/// 由后台输入轮询循环把 IO 卡输入帧交给 <see cref="HandleIoStartInputs"/>：
/// 左手启动 / 右手启动（通道号见 <see cref="IoChannelMapping.LeftStart"/> /
/// <see cref="IoChannelMapping.RightStart"/>）只在「未按下 → 按下」的上升沿调用一次
/// <see cref="TestEngine.RequestStart"/>，与界面「开始测试」按钮、F9 共用统一启动守卫；
/// 按住不放不会重复开测，测试进行中按启动按钮直接忽略，不覆盖当前步骤提示。
/// </summary>
public sealed partial class TestEngine
{
    private bool _ioStartInputsBaselineReady;
    private int _ioStartLeftChannel;
    private int _ioStartRightChannel;
    private bool _ioStartLeftWasPressed;
    private bool _ioStartRightWasPressed;

    /// <summary>丢弃上一次采样的按键状态，下一帧只建立基线（不触发启动）。</summary>
    private void ResetIoStartInputTracking()
    {
        _ioStartInputsBaselineReady = false;
        _ioStartLeftWasPressed = false;
        _ioStartRightWasPressed = false;
    }

    /// <summary>
    /// 处理一帧 IO 输入中的启动按钮。仅在监控后台轮询线程调用；
    /// 映射通道变更、监控刚启动或 IO 重连后的第一帧只记录当前状态，不触发启动。
    /// </summary>
    private void HandleIoStartInputs(bool[] inputs, IoChannelMapping map)
    {
        int left = map.LeftStart;
        int right = map.RightStart;

        if (!_ioStartInputsBaselineReady || left != _ioStartLeftChannel || right != _ioStartRightChannel)
        {
            _ioStartInputsBaselineReady = true;
            _ioStartLeftChannel = left;
            _ioStartRightChannel = right;
            _ioStartLeftWasPressed = IsIoInputOn(inputs, left);
            _ioStartRightWasPressed = IsIoInputOn(inputs, right);
            return;
        }

        bool leftPressed = IsIoInputOn(inputs, left);
        bool rightPressed = IsIoInputOn(inputs, right);
        bool leftEdge = leftPressed && !_ioStartLeftWasPressed;
        bool rightEdge = rightPressed && !_ioStartRightWasPressed;
        // 每帧都更新记忆状态，按住不放时后续帧不再产生边沿；急停期间按下并保持到复位也不会补触发。
        _ioStartLeftWasPressed = leftPressed;
        _ioStartRightWasPressed = rightPressed;

        if (!leftEdge && !rightEdge) return;

        // 测试进行中（含 NG 停机待确认）按启动按钮不重复开测：
        // 走守卫会发布「测试进行中」的拒绝原因并盖住当前步骤进度提示，所以这里直接忽略。
        if (IsTesting) return;

        if (leftEdge)
            LogMessage?.Invoke($"[Start] IO start input X{left} pressed - requesting start.");
        if (rightEdge)
            LogMessage?.Invoke($"[Start] IO start input X{right} pressed - requesting start.");

        // 两个启动按钮同一拍按下也只发一次请求；急停、条码、设备、供电等条件由统一启动守卫裁决。
        RequestStart();
    }

    private static bool IsIoInputOn(bool[] inputs, int channel)
        => channel >= 1 && channel <= inputs.Length && inputs[channel - 1];
}
