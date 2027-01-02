using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Probes;

/// <summary>
/// 串口名称与参数自动探测器。
///
/// 按「已配置/首选参数优先 → 常见波特率 → 从站地址」在可用 COM 口上发送只读探针，
/// 用 CRC、帧结构、物理量范围三重校验识别设备的真实端口、波特率、停止位和从站地址。
/// 同一条总线上的多个兼容 Modbus 从站（线路参数一致、从站地址不同）可共用同一端口；
/// 非 Modbus 设备或地址冲突仍按端口冲突拒绝。
///
/// 安全约束：所有探针都是只读命令（FC01 / FC03 / SCPI 查询），
/// 绝不写继电器线圈、绝不改压力表单位，探测过程对产线零副作用。
/// </summary>
public sealed class SerialDeviceDetector
{
    /// <summary>常见波特率：9600 覆盖原有三台仪表，38400 覆盖现场改过波特率的下位机。</summary>
    public static IReadOnlyList<int> CandidateBaudRates { get; } = new[] { 9600, 38400, 19200, 4800, 57600, 115200 };

    /// <summary>常见 Modbus 从站地址，0x01 优先。</summary>
    public static IReadOnlyList<byte> CandidateSlaves { get; } = new byte[] { 1, 2, 3, 4 };

    private const int BinaryTimeoutMs = 100;
    private const int LineTimeoutMs = 200;

    private readonly Func<IReadOnlyList<string>> _portEnumerator;
    private readonly Func<ISerialProbeChannel> _channelFactory;

    /// <param name="portEnumerator">可注入的端口枚举器，便于单元测试不依赖物理串口。</param>
    /// <param name="channelFactory">可注入的通道工厂，便于单元测试注入假协议应答。</param>
    public SerialDeviceDetector(
        Func<IReadOnlyList<string>>? portEnumerator = null,
        Func<ISerialProbeChannel>? channelFactory = null)
    {
        _portEnumerator = portEnumerator ?? (() => SerialPort.GetPortNames());
        _channelFactory = channelFactory ?? (() => new SerialPortChannel());
    }

    /// <summary>探测单台设备：先用首选参数快连，失败再扫描所有 COM 口。</summary>
    public async Task<SerialProbeResult?> DetectAsync(
        DeviceKind device,
        SerialConnectionParams? preferred = null,
        CancellationToken ct = default)
    {
        if (preferred != null && !string.IsNullOrWhiteSpace(preferred.PortName))
        {
            var fast = await TryProbeAsync(device, preferred, ct);
            if (fast != null) return fast;
        }

        // 先只用最可能的从站（默认 0x01）扫完所有端口与波特率，
        // 全部无果才扩到 2~4 号从站，避免每个组合都白试 4 个从站。
        foreach (var slaves in SlavePasses(preferred?.SlaveAddress))
        {
            foreach (var port in OrderedPorts(preferred?.PortName))
            {
                ct.ThrowIfCancellationRequested();
                var hit = await ScanPortAsync(port, new[] { device }, preferred, slaves, existingOnPort: null, ct);
                if (hit != null) return hit;
            }
        }
        return null;
    }

    /// <summary>
    /// 全量探测：先对每台设备用首选参数快连，然后对尚未识别的设备做参数扫描。
    /// 命中的结果按设备去重；同一条 RS485 总线上兼容的 Modbus 从站可共用端口
    /// （如 4I4D 与 ZWD415），其余设备仍按端口冲突拒绝。
    /// </summary>
    public async Task<IReadOnlyList<SerialProbeResult>> DetectAllAsync(
        IReadOnlyDictionary<DeviceKind, SerialConnectionParams>? preferred = null,
        bool includeTempHumi = true,
        bool includePowerSupply = false,
        bool includeAcPowerSource = false,
        CancellationToken ct = default,
        TimeSpan? scanBudget = null)
    {
        var devices = new[]
        {
            DeviceKind.Io,
            DeviceKind.Electric,
            DeviceKind.Pressure,
            DeviceKind.TempHumi,
            DeviceKind.PowerSupply,
            DeviceKind.AcPowerSource
        }.Where(d => (includeTempHumi || d != DeviceKind.TempHumi)
                     && (includePowerSupply || d != DeviceKind.PowerSupply)
                     && (includeAcPowerSource || d != DeviceKind.AcPowerSource)).ToArray();

        var results = new List<SerialProbeResult>(devices.Length);
        var found = new HashSet<DeviceKind>();

        // 快路径：已配置参数直接握手，全部命中时零全量扫描开销
        if (preferred != null)
        {
            foreach (var device in devices)
            {
                ct.ThrowIfCancellationRequested();
                if (!preferred.TryGetValue(device, out var p) || string.IsNullOrWhiteSpace(p.PortName)) continue;
                var hit = await TryProbeAsync(device, p, ct);
                if (hit == null) continue;
                results.Add(hit);
                found.Add(device);
            }
        }

        if (found.Count == devices.Length) return results;

        var hints = preferred?.Values
            .Where(p => !string.IsNullOrWhiteSpace(p.PortName))
            .Select(p => p.PortName)
            .ToArray() ?? Array.Empty<string>();

        byte? preferredSlave = preferred != null && preferred.Count > 0
            ? preferred.Values.First().SlaveAddress
            : null;

        // 全量扫描是兜底路径：某个设备离线或探测失败时可能扫遍所有端口×波特率×从站，
        // 慢且会拖住启动/调用方；scanBudget 到点即停止并返回已命中的设备（配置端口仍会照常连接）。
        long deadline = scanBudget.HasValue && scanBudget.Value > TimeSpan.Zero
            ? Environment.TickCount64 + (long)scanBudget.Value.TotalMilliseconds
            : long.MaxValue;
        bool OutOfTime() => Environment.TickCount64 >= deadline;

        // 兜底第一层：按各设备自己的首选线路参数（波特率/停止位/从站）对所有候选端口各扫一遍。
        // 最常见的错配是端口号漂移（换 USB 转串口后 COM 号变化）而线路参数不变：这一层每台设备在每个
        // 端口只发一帧，能在启动的 4 秒预算内覆盖全部端口；若直接进入「端口×波特率×从站」深度扫描，
        // 预算会在排在前面的端口（往往已命中或为空）上耗尽，真正挂设备的新端口反而扫不到。
        if (preferred != null)
        {
            await QuickPreferredSweepAsync(preferred, devices, results, found, hints, OutOfTime, ct);
            if (found.Count == devices.Length) return results;
        }

        // 同一条端口允许挂多个兼容的 Modbus 从站：按从站轮次反复扫描，
        // 直到一整轮都没有新命中（通常两轮内完成：1 号从站轮 + 其余从站轮）。
        var slavePasses = SlavePasses(preferredSlave).ToList();
        bool progress = true;
        while (progress && found.Count < devices.Length && !OutOfTime())
        {
            progress = false;
            foreach (var slaves in slavePasses)
            {
                foreach (var port in OrderedPorts(hints))
                {
                    if (found.Count == devices.Length || OutOfTime()) break;

                    var remaining = devices.Where(d => !found.Contains(d)).ToArray();
                    // 全量扫描时多台设备共用一次串口打开，只有剩单台时才套用它的首选参数排序。
                    SerialConnectionParams? preferredForScan = remaining.Length == 1
                                                               && preferred != null
                                                               && preferred.TryGetValue(remaining[0], out var singlePreferred)
                        ? singlePreferred
                        : null;
                    var existingOnPort = results
                        .Where(r => string.Equals(r.Parameters.PortName, port, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    var hit = await ScanPortAsync(port, remaining, preferredForScan, slaves, existingOnPort, ct, OutOfTime);
                    if (hit == null) continue;

                    results.Add(hit);
                    found.Add(hit.Device);
                    progress = true;
                }
                if (found.Count == devices.Length || OutOfTime()) break;
            }
        }

        return results;
    }

    /// <summary>
    /// 兜底扫描第一层：只用每台剩余设备的首选参数（来自 communication.json 的波特率/停止位/从站）、
    /// 逐个候选端口发一帧只读探针。已挂有其它命中的端口只接受可共用总线的设备
    /// （如 4I4D 与 ZWD415），非多从站设备（218A、变频电源）直接跳过，避免浪费预算。
    /// </summary>
    private async Task QuickPreferredSweepAsync(
        IReadOnlyDictionary<DeviceKind, SerialConnectionParams> preferred,
        DeviceKind[] devices,
        List<SerialProbeResult> results,
        HashSet<DeviceKind> found,
        IReadOnlyList<string> hints,
        Func<bool> outOfTime,
        CancellationToken ct)
    {
        foreach (var port in OrderedPorts(hints.ToArray()))
        {
            if (found.Count == devices.Length || outOfTime()) return;
            var remaining = devices.Where(d => !found.Contains(d) && preferred.ContainsKey(d)).ToArray();
            if (remaining.Length == 0) return;

            foreach (var group in remaining.GroupBy(d => (preferred[d].BaudRate, preferred[d].StopBits)))
            {
                if (found.Count == devices.Length || outOfTime()) return;
                var candidates = remaining
                    .Where(d => !found.Contains(d)
                                && preferred[d].BaudRate == group.Key.BaudRate
                                && preferred[d].StopBits == group.Key.StopBits)
                    .Select(d => (Device: d, Params: preferred[d] with { PortName = port }))
                    .Where(c => CanShareWithPort(results, port, c.Device, c.Params))
                    .ToArray();
                if (candidates.Length == 0) continue;

                await using var channel = _channelFactory();
                try
                {
                    await channel.OpenAsync(port, group.Key.BaudRate, Parity.None, 8, group.Key.StopBits, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 端口不存在或被占用与波特率/从站无关，该端口整体跳过（继续下一个端口）。
                    break;
                }

                try
                {
                    foreach (var (device, p) in candidates)
                    {
                        if (found.Count == devices.Length || outOfTime()) return;
                        if (found.Contains(device)) continue;
                        // 同端口新增命中后需重新核对兼容性（从站地址不可重复）。
                        if (!CanShareWithPort(results, port, device, p)) continue;
                        var hit = await ProbeOnceAsync(channel, device, p, ct);
                        if (hit == null || !CanShareWithPort(results, port, hit.Device, hit.Parameters)) continue;
                        results.Add(hit);
                        found.Add(device);
                    }
                }
                finally
                {
                    try { await channel.CloseAsync(); } catch { /* 关端口失败不影响探测结论 */ }
                }
            }
        }
    }

    /// <summary>候选设备/参数能否与指定端口上已命中的设备共存（无已命中或可共用总线）。</summary>
    private static bool CanShareWithPort(
        IReadOnlyList<SerialProbeResult> results, string port, DeviceKind device, SerialConnectionParams p)
    {
        foreach (var existing in results)
        {
            if (!string.Equals(existing.Parameters.PortName, port, StringComparison.OrdinalIgnoreCase)) continue;
            if (!SerialPortSharing.CanShare(existing.Device, existing.Parameters, device, p)) return false;
        }
        return true;
    }

    private async Task<SerialProbeResult?> TryProbeAsync(
        DeviceKind device,
        SerialConnectionParams p,
        CancellationToken ct)
    {
        await using var channel = _channelFactory();
        try
        {
            await channel.OpenAsync(p.PortName, p.BaudRate, p.Parity, p.DataBits, p.StopBits, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        try
        {
            return await ProbeOnceAsync(channel, device, p, ct);
        }
        finally
        {
            try { await channel.CloseAsync(); } catch { /* 关端口失败不影响探测结论 */ }
        }
    }

    private async Task<SerialProbeResult?> ScanPortAsync(
        string port,
        DeviceKind[] devices,
        SerialConnectionParams? preferred,
        IReadOnlyList<byte> slavePasses,
        IReadOnlyList<SerialProbeResult>? existingOnPort,
        CancellationToken ct,
        Func<bool>? outOfTime = null)
    {
        await using var channel = _channelFactory();

        foreach (var baud in OrderedBaudRates(preferred?.BaudRate))
        {
            foreach (var (stopBits, targets) in StopBitGroups(devices, preferred?.StopBits))
            {
                ct.ThrowIfCancellationRequested();
                if (outOfTime?.Invoke() == true) return null;
                try
                {
                    await channel.OpenAsync(port, baud, Parity.None, 8, stopBits, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 端口不存在或被占用与波特率无关，整端口跳过
                    return null;
                }

                try
                {
                    foreach (var slave in slavePasses)
                    {
                        foreach (var device in targets)
                        {
                            if (outOfTime?.Invoke() == true) return null;
                            var candidate = new SerialConnectionParams(
                                port, baud, StopBits: stopBits, SlaveAddress: slave);
                            var hit = await ProbeOnceAsync(channel, device, candidate, ct);
                            if (hit != null && IsCompatibleWithPort(existingOnPort, hit)) return hit;
                        }
                    }
                }
                finally
                {
                    try { await channel.CloseAsync(); } catch { /* 关端口失败不影响探测结论 */ }
                }
            }
        }
        return null;
    }

    /// <summary>三台 Modbus 仪表固定一停止位；218A 走两停止位 ASCII 协议（必要时再试一停止位）。</summary>
    private static IEnumerable<(StopBits StopBits, DeviceKind[] Targets)> StopBitGroups(
        DeviceKind[] devices,
        StopBits? preferred)
    {
        var modbus = devices.Where(d => d != DeviceKind.Pressure).ToArray();
        if (modbus.Length > 0)
            yield return (StopBits.One, modbus);

        if (devices.Contains(DeviceKind.Pressure))
        {
            var first = preferred ?? StopBits.Two;
            yield return (first, new[] { DeviceKind.Pressure });
            if (first != StopBits.Two)
                yield return (StopBits.Two, new[] { DeviceKind.Pressure });
        }
    }

    /// <summary>与同端口已命中设备兼容才接受：同为 Modbus 从站、线路参数一致且从站地址不重复。</summary>
    private static bool IsCompatibleWithPort(IReadOnlyList<SerialProbeResult>? existingOnPort, SerialProbeResult candidate)
    {
        if (existingOnPort == null || existingOnPort.Count == 0) return true;
        foreach (var existing in existingOnPort)
        {
            if (!SerialPortSharing.CanShare(existing.Device, existing.Parameters, candidate.Device, candidate.Parameters))
                return false;
        }
        return true;
    }

    private static async Task<SerialProbeResult?> ProbeOnceAsync(
        ISerialProbeChannel channel,
        DeviceKind device,
        SerialConnectionParams p,
        CancellationToken ct)
    {
        try
        {
            return device switch
            {
                DeviceKind.Io => await ProbeIoAsync(channel, p, ct),
                DeviceKind.Electric => await ProbeElectricAsync(channel, p, ct),
                DeviceKind.TempHumi => await ProbeTempHumiAsync(channel, p, ct),
                DeviceKind.Pressure => await ProbePressureAsync(channel, p, ct),
                DeviceKind.PowerSupply => await ProbePowerSupplyAsync(channel, p, ct),
                DeviceKind.AcPowerSource => await ProbeAcPowerSourceAsync(channel, p, ct),
                _ => null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 单帧异常不该中断整轮探测
            return null;
        }
    }

    /// <summary>
    /// HHC-R4I4D：FC01 读 0x0000 起 8 路线圈（手册表 2.1，通道 1 = 0x0000；只读，不影响继电器状态）。
    /// </summary>
    private static async Task<SerialProbeResult?> ProbeIoAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var request = BuildModbusFrame(p.SlaveAddress, 0x01, 0x0000, 0x0008);
        var resp = await channel.ProbeBytesAsync(request, minBytes: 6, BinaryTimeoutMs, ct);
        if (resp == null || resp.Length < 6) return null;
        if (resp[0] != p.SlaveAddress || resp[1] != 0x01 || resp[2] != 0x01) return null;
        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, 6))) return null;

        return new SerialProbeResult(
            DeviceKind.Io,
            p,
            Crc16Helper.BytesToHex(resp.AsSpan(0, 6)),
            $"FC01 coils=0x{resp[3]:X2}");
    }

    /// <summary>青智 ZWD415：FC03 读 0x1000 起 10 个寄存器，校验 4 个 IEEE-754 浮点。</summary>
    private static async Task<SerialProbeResult?> ProbeElectricAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var request = BuildModbusFrame(p.SlaveAddress, 0x03, 0x1000, 0x000A);
        var resp = await channel.ProbeBytesAsync(request, minBytes: 25, BinaryTimeoutMs, ct);
        if (resp == null || !Crc16Helper.TryGetReadResponseFrameLength(resp, 20, out int len, p.SlaveAddress))
            return null;
        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, len))) return null;

        float v = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(3, 4));
        float c = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(7, 4));
        float power = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(11, 4));
        float pf = Crc16Helper.ParseBigEndianFloat(resp.AsSpan(19, 4));
        if (!float.IsFinite(v) || !float.IsFinite(c) || !float.IsFinite(power) || !float.IsFinite(pf))
            return null;
        if (MathF.Abs(v) > 1e6f || MathF.Abs(c) > 1e6f || MathF.Abs(power) > 1e7f || MathF.Abs(pf) > 1e6f)
            return null;

        return new SerialProbeResult(
            DeviceKind.Electric,
            p,
            Crc16Helper.BytesToHex(resp.AsSpan(0, len)),
            $"FC03 V={v:F1} C={c:F2} P={power:F1}");
    }

    /// <summary>毕达斯 BDSWL：FC03 读 0x0001 起 5 个寄存器，校验温湿度与大气压物理区间。</summary>
    private static async Task<SerialProbeResult?> ProbeTempHumiAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var request = BuildModbusFrame(p.SlaveAddress, 0x03, 0x0001, 0x0005);
        var resp = await channel.ProbeBytesAsync(request, minBytes: 15, BinaryTimeoutMs, ct);
        if (resp == null || !Crc16Helper.TryGetReadResponseFrameLength(resp, 10, out int len, p.SlaveAddress))
            return null;
        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, len))) return null;

        double temp = ((resp[3] << 8) + resp[4] - 2000) / 100.0;
        double humi = ((resp[5] << 8) + resp[6]) / 100.0;
        double press = ((resp[11] << 8) + resp[12]) * 10.0 / 1000.0;
        if (temp is < -40 or > 100 || humi is < 0 or > 100 || press is < 70 or > 120)
            return null;

        return new SerialProbeResult(
            DeviceKind.TempHumi,
            p,
            Crc16Helper.BytesToHex(resp.AsSpan(0, len)),
            $"FC03 T={temp:F1} RH={humi:F1} P={press:F1}");
    }

    /// <summary>康斯特 218A：SCPI 只读查询，要求响应带单位标识且数值落在 0~200 kPa。</summary>
    private static async Task<SerialProbeResult?> ProbePressureAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var raw = await channel.ProbeLineAsync("PRESsure? 1", LineTimeoutMs, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            // 现场 218A 刚打开端口后的首帧查询可能被丢弃（随后查询正常），
            // 重发一次只读查询，避免把在线设备误判为不在线。
            raw = await channel.ProbeLineAsync("PRESsure? 1", LineTimeoutMs, ct);
        }
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!raw.Contains("KPA", StringComparison.OrdinalIgnoreCase)) return null;

        double? pressure = Const218APressureMeter.ParsePressureResponse(raw);
        // 允许 0.000 kPa：仪表清零后通大气的稳定读数就是 0（甚至微小负漂移，解析时取绝对值）。
        // 之前写成 > 0，导致零点校准过的压力表每次启动都探测失败并掉进全量扫描，启动被拖慢几十秒。
        if (pressure is not (>= 0 and < 200)) return null;

        return new SerialProbeResult(
            DeviceKind.Pressure,
            p,
            raw.Trim().Replace('\r', ' ').Replace('\n', ' '),
            $"SCPI pressure={pressure.Value:F3} kPa");
    }

    /// <summary>
    /// 数控型直流电源：先按 Modbus RTU 读 1000 起 2 个输入寄存器（FC04），
    /// 帧不合法再按 SCPI 查询 MEAS:VOLT? / MEAS:CURR?。所有探针都是只读命令。
    /// </summary>
    private static async Task<SerialProbeResult?> ProbePowerSupplyAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var request = BuildModbusFrame(p.SlaveAddress, 0x04, 0x03E8, 0x0002);
        var resp = await channel.ProbeBytesAsync(request, minBytes: 9, BinaryTimeoutMs, ct);
        if (resp != null
            && resp.Length >= 9
            && resp[0] == p.SlaveAddress
            && resp[1] == 0x04
            && resp[2] == 0x04
            && Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, 9)))
        {
            int vRaw = (resp[3] << 8) | resp[4];
            int iRaw = (resp[5] << 8) | resp[6];
            if (vRaw < 0xFFFF && iRaw < 0xFFFF)
            {
                return new SerialProbeResult(
                    DeviceKind.PowerSupply,
                    p with { Protocol = PowerSupplyProtocol.ModbusRtu },
                    Crc16Helper.BytesToHex(resp.AsSpan(0, 9)),
                    $"FC04 Vraw={vRaw} Iraw={iRaw} (RTU)");
            }
        }

        var voltRaw = await channel.ProbeLineAsync("MEAS:VOLT?", LineTimeoutMs, ct);
        if (!DcPowerSupply.TryParseScpiNumber(voltRaw, out double voltage) || voltage < 0 || voltage > 2000)
            return null;

        var currRaw = await channel.ProbeLineAsync("MEAS:CURR?", LineTimeoutMs, ct);
        if (!DcPowerSupply.TryParseScpiNumber(currRaw, out double current) || current < 0 || current > 2000)
            return null;

        return new SerialProbeResult(
            DeviceKind.PowerSupply,
            p with { Protocol = PowerSupplyProtocol.Scpi },
            $"{voltRaw?.Trim()} | {currRaw?.Trim()}",
            $"SCPI V={voltage:0.###} I={current:0.###}");
    }

    /// <summary>
    /// PA63000 变频电源：只读 0x30 输出状态 + 0x67 频率，校验 8 字节帧、累加和与状态字节合法性。
    /// </summary>
    private static async Task<SerialProbeResult?> ProbeAcPowerSourceAsync(
        ISerialProbeChannel channel, SerialConnectionParams p, CancellationToken ct)
    {
        var statusRequest = Pa63000AcPowerSource.BuildFrame(
            p.SlaveAddress, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0);
        var statusResp = await channel.ProbeBytesAsync(statusRequest, minBytes: 8, BinaryTimeoutMs, ct);
        if (statusResp == null
            || !Pa63000AcPowerSource.TryParseResponse(
                statusResp, p.SlaveAddress, Pa63000AcPowerSource.CommandRead,
                Pa63000AcPowerSource.OpOutputStatus, out uint status))
            return null;

        // 状态 4 个字节只应为 0/1，避免其他自定义协议帧被误认成变频电源
        if ((status & 0xFF) > 1 || ((status >> 8) & 0xFF) > 1
            || ((status >> 16) & 0xFF) > 1 || ((status >> 24) & 0xFF) > 1)
            return null;

        var freqRequest = Pa63000AcPowerSource.BuildFrame(
            p.SlaveAddress, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 0);
        var freqResp = await channel.ProbeBytesAsync(freqRequest, minBytes: 8, BinaryTimeoutMs, ct);
        if (freqResp == null
            || !Pa63000AcPowerSource.TryParseResponse(
                freqResp, p.SlaveAddress, Pa63000AcPowerSource.CommandRead,
                Pa63000AcPowerSource.OpFreq, out uint freqRaw)
            || freqRaw > 2000)
            return null;

        return new SerialProbeResult(
            DeviceKind.AcPowerSource,
            p,
            $"{Crc16Helper.BytesToHex(statusResp.AsSpan(0, 8))} | {Crc16Helper.BytesToHex(freqResp.AsSpan(0, 8))}",
            $"HEC-1110 out={(status >> 24) & 1} range={(status >> 16) & 1} freq={freqRaw / 10.0:0.0}Hz");
    }

    private static byte[] BuildModbusFrame(byte slave, byte function, ushort address, ushort count)
        => Crc16Helper.AppendModbusCrc(new[]
        {
            slave,
            function,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(count >> 8),
            (byte)(count & 0xFF)
        });

    private IReadOnlyList<string> OrderedPorts(params string?[] hints)
    {
        var result = new List<string>();
        void Add(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            var name = s.Trim();
            if (!result.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                result.Add(name);
        }

        foreach (var hint in hints) Add(hint);
        foreach (var port in _portEnumerator().OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) Add(port);
        return result;
    }

    private static IReadOnlyList<int> OrderedBaudRates(int? preferred)
    {
        var list = new List<int>();
        if (preferred.HasValue && preferred.Value > 0) list.Add(preferred.Value);
        foreach (var baud in CandidateBaudRates)
            if (!list.Contains(baud)) list.Add(baud);
        return list;
    }

    /// <summary>先扫最可能的从站（默认 0x01），无果再扫其余从站。</summary>
    private static IEnumerable<byte[]> SlavePasses(byte? preferred)
    {
        byte first = preferred is > 0 ? preferred.Value : (byte)1;
        yield return new[] { first };
        var rest = CandidateSlaves.Where(s => s != first).ToArray();
        if (rest.Length > 0) yield return rest;
    }
}
