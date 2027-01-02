using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

public interface IIOController : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();

    /// <summary>写单个线圈开关输出通道 1~16（Y1~Y16，FC05）。</summary>
    Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default);

    /// <summary>
    /// 批量写多个输出通道（改动集合按通道号给出）。默认实现逐通道调用 <see cref="SetChannelAsync"/>，
    /// 支持批量协议（如 FC0F 多线圈）的驱动可覆盖本方法减少串口往返；任一通道失败返回 false。
    /// </summary>
    async Task<bool> SetChannelsAsync(
        IReadOnlyList<(int Channel, bool On)> changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        bool allOk = true;
        foreach (var (channel, on) in changes)
        {
            if (!await SetChannelAsync(channel, on, ct).ConfigureAwait(false))
                allOk = false;
        }
        return allOk;
    }

    /// <summary>批量全关（FC0F 写 16 路线圈，并用 FC01 回读确认）。</summary>
    Task<bool> SetAllOffAsync(CancellationToken ct = default);

    /// <summary>批量全开/全关（FC0F 写 16 路线圈，并用 FC01 回读确认）。</summary>
    Task<bool> SetAllAsync(bool on, CancellationToken ct = default);

    /// <summary>按位控制输出通道 1~16（保持寄存器 0x0035，低 16 位有效）。</summary>
    Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default);

    /// <summary>读 16 路线圈（输出 Y1~Y16）实际状态（FC01）。</summary>
    Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default);

    /// <summary>读 8 路离散输入（X1~X8）实际状态（FC02）。</summary>
    Task<bool[]?> ReadInputsAsync(CancellationToken ct = default);

    /// <summary>设置通道工作模式（FC06 写保持寄存器 0x0096 + 通道偏移）。</summary>
    Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default);

    /// <summary>读通道工作模式（FC03 读保持寄存器 0x0096 + 通道偏移）。</summary>
    Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default);

    /// <summary>通讯超时检测（保持寄存器 0x0030，N×0.1s，0 关闭）。</summary>
    Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default);

    /// <summary>输入主动上传（保持寄存器 0x0031：0 关闭，1 变化上传，&gt;1 间隔 (N-1)×0.01s）。</summary>
    Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default);
}

public interface IPressureMeter : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<double?> ReadPressureAsync(CancellationToken ct = default);
    Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default);

    /// <summary>
    /// 执行仪表内压力模块零点清零（CONST218A SCPI：<c>PRESsure:ZERO</c>）。
    /// 调用方必须保证压力表已处于大气基准（腔体通大气、无真空源）。
    /// 默认实现返回 <see cref="PressureZeroOutcome.Unsupported"/>，测试桩无需逐个实现。
    /// </summary>
    Task<PressureZeroResult> ZeroModuleAsync(CancellationToken ct = default)
        => Task.FromResult(new PressureZeroResult(
            PressureZeroOutcome.Unsupported, "Pressure meter does not support zero calibration."));

    /// <summary>读取仪表主程序/固件版本字符串（用于日志与清零指令兼容性判断）；未知返回 null。</summary>
    Task<string?> ReadFirmwareVersionAsync(CancellationToken ct = default)
        => Task.FromResult<string?>(null);
}

public interface IElectricMeter : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<ElectricReading?> ReadAsync(CancellationToken ct = default);
}

public interface ITempHumiSensor : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default);
}

/// <summary>
/// 数控型直流电源：读输出电压/电流/状态，设定电压/电流，控制输出开关与过压过流保护。
/// 具体走 Modbus RTU 还是 SCPI 由实现类按配置决定，接口层不感知。
/// </summary>
public interface IPowerSupply : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<PowerSupplyReading?> ReadAsync(CancellationToken ct = default);
    Task<bool> SetVoltageAsync(double voltage, CancellationToken ct = default);
    Task<bool> SetCurrentAsync(double current, CancellationToken ct = default);
    Task<bool> ApplyAsync(double voltage, double current, CancellationToken ct = default);
    Task<bool> SetOutputAsync(bool on, CancellationToken ct = default);
    Task<bool> SetProtectionAsync(double overVoltage, double overCurrent, CancellationToken ct = default);
}

/// <summary>
/// PA63000 系列变频电源（自定义 8 字节帧协议，RS232）：
/// 读输出状态与测量量，设定频率/电压/最大电流，控制输出开关与清除故障。
/// </summary>
public interface IAcPowerSource : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<AcPowerReading?> ReadAsync(CancellationToken ct = default);
    Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default);
    Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default);
    Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default);
    Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default);
    Task<bool> SetOutputAsync(bool on, CancellationToken ct = default);
    Task<bool> ClearFaultAsync(CancellationToken ct = default);
    Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default);
}

/// <summary>
/// 转速采集设备（老程序 SDD4040 脉冲计数器等价接口）。
/// 返回当前转速 RPM；读取失败/未连接返回 null，测试继续但记录保留上一拍值。
/// </summary>
public interface IRpmMeter : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<int?> ReadRpmAsync(CancellationToken ct = default);
}
