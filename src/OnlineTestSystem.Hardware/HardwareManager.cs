using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Configuration;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Mock;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware;

public sealed class HardwareManager : IAsyncDisposable
{
    private readonly HhcR4I4DController _realIo = new();
    private readonly Const218APressureMeter _realPressure = new();
    private readonly Zwd415ElectricMeter _realElectric = new();
    private readonly BdswlTempHumiSensor _realTempHumi = new();
    private readonly DcPowerSupply _realPowerSupply = new();
    private readonly Pa63000AcPowerSource _realAcPowerSource = new();
    private readonly Sdd4040RpmMeter _realRpm = new();

    /// <summary>每台设备当前生效的串口参数（自动探测命中后覆盖默认波特率/停止位，无需改数据库）。</summary>
    private readonly Dictionary<DeviceKind, SerialConnectionParams> _runtimeParams = new();

    public SerialDeviceDetector Detector { get; }
    public IReadOnlyDictionary<DeviceKind, SerialConnectionParams> RuntimeParams => _runtimeParams;

    /// <summary>
    /// 仓库跟踪的通信参数（communication.json）。非空时优先于驱动内置默认值提供
    /// 波特率/校验/数据位/停止位/从站地址/协议；端口仍以运行设置为准（启动时已由配置同步）。
    /// </summary>
    public DeviceCommunicationConfig? CommunicationConfig { get; set; }

    /// <summary>最近一次自动探测实际生效的设备参数摘要，供设置页透明展示。</summary>
    public string LastAutoDetectSummary { get; private set; } = string.Empty;

    private readonly MockIOController _mockIo;
    private readonly MockPressureMeter _mockPressure;
    private readonly MockElectricMeter _mockElectric;
    private readonly MockTempHumiSensor _mockTempHumi;
    private readonly MockPowerSupply _mockPowerSupply;
    private readonly MockAcPowerSource _mockAcPowerSource;
    private readonly MockRpmMeter _mockRpm;

    public MockHardwareState MockState { get; } = new();
    public bool UseMock { get; private set; } = true;
    /// <summary>最近一次连接的报错文案，按读取时的界面语言实时格式化，切换语言后提示随之更新。</summary>
    public IReadOnlyList<string> LastConnectionErrors => _connectionErrorBuilders.Select(build => build()).ToList();

    private readonly List<Func<string>> _connectionErrorBuilders = new();

    private AppRuntimeSettings? _lastSettings;

    /// <summary>测试执行期间占用的门闩：自动/手动重连在测试中必须被拒绝。</summary>
    private readonly SemaphoreSlim _testGate = new(1, 1);

    public IIOController IO { get; }
    public IPressureMeter Pressure { get; }
    /// <summary>
    /// 真实 CONST218A 的完整 SCPI 通信接口（压力/系统/数据管理全指令）；模拟模式下为 null，
    /// 因为 <see cref="MockPressureMeter"/> 只实现引擎所需的 <see cref="IPressureMeter"/>。
    /// </summary>
    public IConst218ACommunicator? Const218ACommunicator => ActivePressure as IConst218ACommunicator;
    /// <summary>真实 ZWD415 电参数仪的完整 Modbus 寄存器接口；模拟模式下为 null。</summary>
    public IZwd415Communicator? Zwd415Communicator => ActiveElectric as IZwd415Communicator;
    /// <summary>真实 DX6200 直流电源的完整通信接口；模拟模式下为 null。</summary>
    public IDcPowerSupplyCommunicator? DcPowerSupplyCommunicator => ActivePowerSupply as IDcPowerSupplyCommunicator;
    /// <summary>真实 PA63000 变频电源的完整通信接口；模拟模式下为 null。</summary>
    public IPa63000Communicator? Pa63000Communicator => ActiveAcPowerSource as IPa63000Communicator;
    public IElectricMeter Electric { get; }
    public ITempHumiSensor TempHumi { get; }
    public IPowerSupply PowerSupply { get; }
    public IAcPowerSource AcPowerSource { get; }
    /// <summary>转速采集（老程序 SDD4040 脉冲计数器；由 EnableRpmSensor 控制启用）。</summary>
    public IRpmMeter Rpm { get; }

    public event Action<string>? FrameLogged;

    /// <summary>
    /// 可选本地化回调：由宿主按资源键解析当前语言文案（与 TestEngine 同机制）。
    /// 未设置或键缺失时使用英文兜底，硬件层本身不依赖 WPF 资源。
    /// </summary>
    public Func<string, string?>? Localize { get; set; }

    private string L(string key, string fallback) => Localize?.Invoke(key) ?? fallback;

    private string F(string key, string fallback, params object[] args)
        => string.Format(L(key, fallback), args);

    public HardwareManager(SerialDeviceDetector? detector = null)
    {
        Detector = detector ?? new SerialDeviceDetector();
        _mockIo = new MockIOController(MockState);
        _mockPressure = new MockPressureMeter(MockState);
        _mockElectric = new MockElectricMeter(MockState);
        _mockTempHumi = new MockTempHumiSensor(MockState);
        _mockPowerSupply = new MockPowerSupply(MockState);
        _mockAcPowerSource = new MockAcPowerSource(MockState);
        _mockRpm = new MockRpmMeter(MockState);

        _realIo.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realPressure.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realElectric.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realTempHumi.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realPowerSupply.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realAcPowerSource.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realRpm.FrameLogged += msg => FrameLogged?.Invoke(msg);

        IO = new IoProxy(this);
        Pressure = new PressureProxy(this);
        Electric = new ElectricProxy(this);
        TempHumi = new TempHumiProxy(this);
        PowerSupply = new PowerSupplyProxy(this);
        AcPowerSource = new AcPowerSourceProxy(this);
        Rpm = new RpmProxy(this);
    }

    private IIOController ActiveIo => UseMock ? _mockIo : _realIo;
    private IPressureMeter ActivePressure => UseMock ? _mockPressure : _realPressure;
    private IElectricMeter ActiveElectric => UseMock ? _mockElectric : _realElectric;
    private ITempHumiSensor ActiveTempHumi => UseMock ? _mockTempHumi : _realTempHumi;
    private IPowerSupply ActivePowerSupply => UseMock ? _mockPowerSupply : _realPowerSupply;
    private IAcPowerSource ActiveAcPowerSource => UseMock ? _mockAcPowerSource : _realAcPowerSource;
    private IRpmMeter ActiveRpm => UseMock ? _mockRpm : _realRpm;
    private SerialConnectionParams? _rpmRuntimeParams;

    public async Task<IReadOnlyList<string>> ApplySettingsAsync(
        AppRuntimeSettings settings,
        double ratedVoltage,
        CancellationToken ct = default)
    {
        await DisconnectAllAsync();
        UseMock = settings.UseMockHardware;
        _lastSettings = settings;
        _runtimeParams.Clear();
        _rpmRuntimeParams = null;
        LastAutoDetectSummary = string.Empty;
        MockState.RatedVoltage = ratedVoltage > 0 ? ratedVoltage : 220;
        MockState.IoMap = IoChannelMapping.FromJson(settings.IoChannelMapJson);

        var errors = new List<Func<string>>();
        bool includeTempHumi = settings.EnableTempHumiSensor;
        bool includePowerSupply = settings.EnablePowerSupply;
        bool includeAcPowerSource = settings.EnableAcPowerSource;
        bool includeRpm = settings.EnableRpmSensor;
        InitializeRuntimeParams(settings);

        var appliedDevices = new HashSet<DeviceKind>();
        // 真实模式先做只读参数探测：已配置端口/波特率不对时自动纠正
        // （如模块实际在 COM2@38400，而配置仍是 COM1@9600）。全部命中时只走快路径。
        if (!UseMock)
        {
            // 自动纠偏必须有时间上限：某台已启用设备离线或不应答时，
            // 全量兜底扫描（端口×波特率×从站）可能拖住启动几十秒。4 秒后停止兜底扫描，
            // 未命中的设备继续按已配置端口连接（连接失败会给出明确离线原因）。
            //
            // 温湿度传感器例外：只有设置启用且探测命中时才连接；未启用时既不探测也不打开串口，
            // 启用但探测无应答时不再用“能打开端口”冒充已连接，直接按离线处理。
            int expectedDetections = 3
                                     + (includeTempHumi ? 1 : 0)
                                     + (includePowerSupply ? 1 : 0)
                                     + (includeAcPowerSource ? 1 : 0);
            var hits = await Detector.DetectAllAsync(
                BuildPreferredParams(includeTempHumi, includePowerSupply, includeAcPowerSource),
                includeTempHumi,
                includePowerSupply,
                includeAcPowerSource,
                ct,
                scanBudget: TimeSpan.FromSeconds(4));
            if (hits.Count < expectedDetections)
            {
                FrameLogged?.Invoke(
                    $"AUTO_DETECT: {hits.Count}/{expectedDetections} device(s) matched within the 4 s scan budget; continuing with configured ports");
            }
            appliedDevices = ApplyProbeResults(hits, settings, errors);
            SyncDriverParams();
        }

        var ioPort = GetPort(DeviceKind.Io);
        var pressurePort = GetPort(DeviceKind.Pressure);
        var electricPort = GetPort(DeviceKind.Electric);
        var tempHumiPort = GetPort(DeviceKind.TempHumi);
        var powerSupplyPort = GetPort(DeviceKind.PowerSupply);
        var acPowerSourcePort = GetPort(DeviceKind.AcPowerSource);

        var plan = new List<(string Device, DeviceKind Kind, string Port, Func<Task> Connect)>
        {
            ("4I4D", DeviceKind.Io, ioPort, () => ActiveIo.ConnectAsync(ioPort, ct)),
            ("218A", DeviceKind.Pressure, pressurePort, async () =>
            {
                await ActivePressure.ConnectAsync(pressurePort, ct);
                try
                {
                    // 启动必须强制 kPa：VB6 从不设置单位，调试窗还能切成 inH2O（frmDebug.frm:632），
                    // 一旦单位不是 kPa，后续全部气动量都会错且无任何告警。
                    if (!await ActivePressure.SwitchUnitAsync(PressureUnit.KPa, ct))
                        throw new InvalidOperationException(L("HwErrSwitchUnitKpaFailed", "Switch unit to kPa failed"));
                }
                catch
                {
                    // 握手失败不能把已经打开的串口留在手里：否则 IsConnected 仍为 true，
                    // 健康监控误判在线不再重连，且该端口会被占用到重启，其他设备也无法使用。
                    try { await ActivePressure.DisconnectAsync(); } catch { /* 清理失败不改写原始错误 */ }
                    throw;
                }
            }),
            ("ZWD415", DeviceKind.Electric, electricPort, () => ActiveElectric.ConnectAsync(electricPort, ct))
        };

        if (includeTempHumi)
        {
            if (UseMock || appliedDevices.Contains(DeviceKind.TempHumi))
            {
                plan.Add(("BDSWL", DeviceKind.TempHumi, tempHumiPort, () => ActiveTempHumi.ConnectAsync(tempHumiPort, ct)));
            }
            else
            {
                // 启用了但探测没有应答：不打开配置端口冒充已连接，直接按离线记录原因。
                var portLabel = string.IsNullOrWhiteSpace(tempHumiPort) ? "-" : tempHumiPort;
                errors.Add(() => F("HwErrTempHumiNotDetected", "{0}({1}): not detected, not connected", "BDSWL", portLabel));
            }
        }
        if (includePowerSupply)
            plan.Add(("PSU", DeviceKind.PowerSupply, powerSupplyPort, () => ActivePowerSupply.ConnectAsync(powerSupplyPort, ct)));
        if (includeAcPowerSource)
            plan.Add(("HEC-1110", DeviceKind.AcPowerSource, acPowerSourcePort, () => ActiveAcPowerSource.ConnectAsync(acPowerSourcePort, ct)));

        var pending = new List<(string Device, DeviceKind Kind, string Port, Func<Task> Connect)>();
        if (UseMock)
        {
            pending.AddRange(plan);
        }
        else
        {
            // 端口预检：空端口名 / 不兼容的多设备共口。
            // 同一条 RS485 总线上允许 Modbus 从站共用端口（4I4D + ZWD415），其余重复端口前置拦截并给出明确原因；
            // 直接 Open 只会得到晦涩的 IO 异常，且重复的那个设备会静默离线。
            var owners = new Dictionary<string, List<(string Device, DeviceKind Kind, SerialConnectionParams Params)>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var item in plan)
            {
                var port = (item.Port ?? string.Empty).Trim();
                if (port.Length == 0)
                {
                    errors.Add(() => F("HwErrPortNotConfigured", "{0}: Port not configured", item.Device));
                    continue;
                }

                SerialConnectionParams parameters = GetRuntimeParam(item.Kind) with { PortName = port };
                if (owners.TryGetValue(port, out var existing))
                {
                    var conflict = existing.FirstOrDefault(owner =>
                        !SerialPortSharing.CanShare(owner.Kind, owner.Params, item.Kind, parameters));
                    if (conflict.Device != null)
                    {
                        errors.Add(() => F("HwErrPortDuplicate", "{0}({1}): Duplicate port with {2}, not connected", item.Device, port, conflict.Device));
                        continue;
                    }
                    existing.Add((item.Device, item.Kind, parameters));
                }
                else
                {
                    owners[port] = new List<(string, DeviceKind, SerialConnectionParams)> { (item.Device, item.Kind, parameters) };
                }

                pending.Add(item);
            }
        }

        foreach (var (device, _, port, connect) in pending)
            await TryConnectAsync(device, port, connect, errors);

        // 转速采集（老程序 SDD4040）：老程序按全局 [RPM] 开关决定是否后台采集；
        // 未启用时不打开串口。Mock 模式始终可模拟转速。
        if (includeRpm)
        {
            string rpmPort = (settings.ComRpm ?? string.Empty).Trim();
            if (!UseMock && rpmPort.Length == 0)
            {
                errors.Add(() => F("HwErrPortNotConfigured", "{0}: Port not configured", "RPM"));
            }
            else
            {
                await TryConnectAsync(
                    "RPM", UseMock ? (rpmPort.Length == 0 ? "MOCK" : rpmPort) : rpmPort,
                    () => ActiveRpm.ConnectAsync(UseMock ? (rpmPort.Length == 0 ? "MOCK" : rpmPort) : rpmPort, ct),
                    errors);
            }
        }

        _connectionErrorBuilders.Clear();
        _connectionErrorBuilders.AddRange(errors);
        return LastConnectionErrors;
    }

    private async Task TryConnectAsync(string deviceName, string portName, Func<Task> connectAction, List<Func<string>> errors)
    {
        try
        {
            await connectAction();
        }
        catch (Exception ex)
        {
            var msg = $"{deviceName}({portName}): {ex.Message}";
            errors.Add(() => msg);
            FrameLogged?.Invoke($"CONNECT_ERR[{deviceName}]: {msg}");
        }
    }

    public string GetPort(DeviceKind device) => _runtimeParams.TryGetValue(device, out var p)
        ? p.PortName
        : device switch
        {
            DeviceKind.Io => _lastSettings?.Com4I4D ?? string.Empty,
            DeviceKind.Pressure => _lastSettings?.Com218A ?? string.Empty,
            DeviceKind.Electric => _lastSettings?.ComZWD415 ?? string.Empty,
            DeviceKind.TempHumi => _lastSettings?.ComDwsp ?? string.Empty,
            DeviceKind.PowerSupply => _lastSettings?.ComPowerSupply ?? string.Empty,
            DeviceKind.AcPowerSource => _lastSettings?.ComAcPowerSource ?? string.Empty,
            _ => string.Empty
        };

    private void InitializeRuntimeParams(AppRuntimeSettings settings)
    {
        _runtimeParams[DeviceKind.Io] = ResolveConnectionParams(DeviceKind.Io, settings.Com4I4D);
        _runtimeParams[DeviceKind.Pressure] = ResolveConnectionParams(DeviceKind.Pressure, settings.Com218A);
        _runtimeParams[DeviceKind.Electric] = ResolveConnectionParams(DeviceKind.Electric, settings.ComZWD415);
        _runtimeParams[DeviceKind.TempHumi] = ResolveConnectionParams(DeviceKind.TempHumi, settings.ComDwsp);
        _runtimeParams[DeviceKind.PowerSupply] = ResolveConnectionParams(
            DeviceKind.PowerSupply, settings.ComPowerSupply, settings.PowerSupplyProtocol);
        _runtimeParams[DeviceKind.AcPowerSource] = ResolveConnectionParams(
            DeviceKind.AcPowerSource, settings.ComAcPowerSource);
        _rpmRuntimeParams = settings.EnableRpmSensor
            ? ResolveRpmConnectionParams(settings.ComRpm)
            : null;
    }

    /// <summary>SDD4040 转速模块串口参数：communication.json 可用 "RPM" 或旧名 "SDD4040" 键。</summary>
    private SerialConnectionParams ResolveRpmConnectionParams(string? port)
    {
        string trimmed = (port ?? string.Empty).Trim();
        if (CommunicationConfig != null)
        {
            foreach (var pair in CommunicationConfig.Devices)
            {
                if (string.Equals(pair.Key, "RPM", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pair.Key, "SDD4040", StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value.ToParams(DeviceKind.Electric, trimmed) with { PortName = trimmed };
                }
            }
        }
        return new SerialConnectionParams(trimmed, 9600, SlaveAddress: Sdd4040RpmMeter.DefaultSlaveAddress);
    }

    /// <summary>
    /// 按仓库跟踪的通信参数解析设备串口参数；未配置该设备时回退驱动默认值。
    /// 端口始终取传入的实时运行设置端口，保证设置页修改端口后立即生效。
    /// </summary>
    public SerialConnectionParams ResolveConnectionParams(
        DeviceKind kind,
        string port,
        PowerSupplyProtocol protocol = PowerSupplyProtocol.ModbusRtu)
    {
        string trimmed = (port ?? string.Empty).Trim();
        if (CommunicationConfig != null && CommunicationConfig.TryGet(kind, out DeviceSerialConfig? entry))
        {
            return entry.ToParams(kind, trimmed, kind == DeviceKind.PowerSupply ? protocol : null) with { PortName = trimmed };
        }
        return SerialConnectionParams.FromSettings(kind, trimmed, protocol);
    }

    private SerialConnectionParams GetRuntimeParam(DeviceKind device)
        => _runtimeParams.TryGetValue(device, out var p)
            ? p
            : SerialConnectionParams.FromSettings(device, GetPort(device));

    private Dictionary<DeviceKind, SerialConnectionParams> BuildPreferredParams(
        bool includeTempHumi, bool includePowerSupply = false, bool includeAcPowerSource = false)
    {
        var map = new Dictionary<DeviceKind, SerialConnectionParams>
        {
            [DeviceKind.Io] = GetRuntimeParam(DeviceKind.Io),
            [DeviceKind.Pressure] = GetRuntimeParam(DeviceKind.Pressure),
            [DeviceKind.Electric] = GetRuntimeParam(DeviceKind.Electric)
        };
        if (includeTempHumi)
            map[DeviceKind.TempHumi] = GetRuntimeParam(DeviceKind.TempHumi);
        if (includePowerSupply)
            map[DeviceKind.PowerSupply] = GetRuntimeParam(DeviceKind.PowerSupply);
        if (includeAcPowerSource)
            map[DeviceKind.AcPowerSource] = GetRuntimeParam(DeviceKind.AcPowerSource);
        return map;
    }

    /// <summary>
    /// 把探测命中的端口与参数同步到运行期配置与驱动，并回填内存中的 settings.Com*。
    /// 返回实际应用的设备集合（端口冲突被拒绝的命中不算）。
    /// </summary>
    private HashSet<DeviceKind> ApplyProbeResults(
        IReadOnlyList<SerialProbeResult> hits,
        AppRuntimeSettings settings,
        List<Func<string>>? errors = null)
    {
        var claimed = new Dictionary<string, List<(DeviceKind Kind, SerialConnectionParams Params)>>(
            StringComparer.OrdinalIgnoreCase);
        var applied = new List<string>();
        var appliedDevices = new HashSet<DeviceKind>();
        foreach (var hit in hits)
        {
            var port = hit.Parameters.PortName;
            if (claimed.TryGetValue(port, out var portOwners))
            {
                DeviceKind? conflictingKind = null;
                foreach (var owner in portOwners)
                {
                    if (!SerialPortSharing.CanShare(owner.Kind, owner.Params, hit.Device, hit.Parameters))
                    {
                        conflictingKind = owner.Kind;
                        break;
                    }
                }
                if (conflictingKind.HasValue)
                {
                    // 同一端口上不兼容的设备（或 Modbus 从站地址冲突）不能同时应用。
                    DeviceKind conflicting = conflictingKind.Value;
                    errors?.Add(() => F("HwErrProbePortConflict", "{0}({1}): Detected port conflicts with {2}, not applied", hit.Device, port, conflicting));
                    FrameLogged?.Invoke($"AUTO_DETECT_CONFLICT[{hit.Device}]: {hit.Device}({port}): detected port conflicts with {conflicting}, not applied");
                    continue;
                }
                portOwners.Add((hit.Device, hit.Parameters));
            }
            else
            {
                claimed[port] = new List<(DeviceKind, SerialConnectionParams)> { (hit.Device, hit.Parameters) };
            }

            _runtimeParams[hit.Device] = hit.Parameters;
            SetSettingsPort(settings, hit.Device, port);
            // 自动探测命中的电源通讯模式回填，避免端口对了但模式仍不匹配
            if (hit.Device == DeviceKind.PowerSupply)
                settings.PowerSupplyProtocol = hit.Parameters.Protocol;
            appliedDevices.Add(hit.Device);
            applied.Add(hit.Describe());
            FrameLogged?.Invoke($"AUTO_DETECT[{hit.Device}]: {hit.Describe()}");
        }
        if (applied.Count > 0)
            LastAutoDetectSummary = string.Join(" | ", applied);
        return appliedDevices;
    }

    private static void SetSettingsPort(AppRuntimeSettings settings, DeviceKind device, string port)
    {
        switch (device)
        {
            case DeviceKind.Io: settings.Com4I4D = port; break;
            case DeviceKind.Pressure: settings.Com218A = port; break;
            case DeviceKind.Electric: settings.ComZWD415 = port; break;
            case DeviceKind.TempHumi: settings.ComDwsp = port; break;
            case DeviceKind.PowerSupply: settings.ComPowerSupply = port; break;
            case DeviceKind.AcPowerSource: settings.ComAcPowerSource = port; break;
        }
    }

    private void SyncDriverParams()
    {
        if (_runtimeParams.TryGetValue(DeviceKind.Io, out var io))
        {
            _realIo.BaudRate = io.BaudRate;
            _realIo.StopBits = io.StopBits;
            _realIo.SlaveAddress = io.SlaveAddress;
        }
        if (_runtimeParams.TryGetValue(DeviceKind.Pressure, out var pressure))
        {
            _realPressure.BaudRate = pressure.BaudRate;
            _realPressure.StopBits = pressure.StopBits;
        }
        if (_runtimeParams.TryGetValue(DeviceKind.Electric, out var electric))
        {
            _realElectric.BaudRate = electric.BaudRate;
            _realElectric.StopBits = electric.StopBits;
            _realElectric.SlaveAddress = electric.SlaveAddress;
        }
        if (_runtimeParams.TryGetValue(DeviceKind.TempHumi, out var tempHumi))
        {
            _realTempHumi.BaudRate = tempHumi.BaudRate;
            _realTempHumi.StopBits = tempHumi.StopBits;
        }
        if (_runtimeParams.TryGetValue(DeviceKind.PowerSupply, out var powerSupply))
        {
            _realPowerSupply.BaudRate = powerSupply.BaudRate;
            _realPowerSupply.StopBits = powerSupply.StopBits;
            _realPowerSupply.SlaveAddress = powerSupply.SlaveAddress;
            _realPowerSupply.Protocol = powerSupply.Protocol;
        }
        if (_runtimeParams.TryGetValue(DeviceKind.AcPowerSource, out var acPowerSource))
        {
            _realAcPowerSource.BaudRate = acPowerSource.BaudRate;
            _realAcPowerSource.StopBits = acPowerSource.StopBits;
            _realAcPowerSource.DeviceId = acPowerSource.SlaveAddress;
        }
        if (_rpmRuntimeParams != null)
        {
            _realRpm.BaudRate = _rpmRuntimeParams.BaudRate;
            _realRpm.StopBits = _rpmRuntimeParams.StopBits;
            _realRpm.SlaveAddress = _rpmRuntimeParams.SlaveAddress;
        }
    }

    /// <summary>供设置页主动触发全量探测；命中后更新运行期参数与内存中的端口配置。</summary>
    public async Task<IReadOnlyList<SerialProbeResult>> AutoDetectAsync(
        bool includeTempHumi = true,
        bool includePowerSupply = false,
        bool includeAcPowerSource = false,
        CancellationToken ct = default)
    {
        if (UseMock) return Array.Empty<SerialProbeResult>();

        var hits = await Detector.DetectAllAsync(
            BuildPreferredParams(includeTempHumi, includePowerSupply, includeAcPowerSource),
            includeTempHumi,
            includePowerSupply,
            includeAcPowerSource,
            ct);
        if (_lastSettings != null)
        {
            ApplyProbeResults(hits, _lastSettings);
        }
        else
        {
            foreach (var hit in hits)
            {
                _runtimeParams[hit.Device] = hit.Parameters;
                FrameLogged?.Invoke($"AUTO_DETECT[{hit.Device}]: {hit.Describe()}");
            }
        }
        SyncDriverParams();
        return hits;
    }

    public bool IsConnected(DeviceKind device) => device switch
    {
        DeviceKind.Io => IO.IsConnected,
        DeviceKind.Pressure => Pressure.IsConnected,
        DeviceKind.Electric => Electric.IsConnected,
        DeviceKind.TempHumi => TempHumi.IsConnected,
        DeviceKind.PowerSupply => PowerSupply.IsConnected,
        DeviceKind.AcPowerSource => AcPowerSource.IsConnected,
        _ => false
    };

    /// <summary>测试期间持有该作用域，阻止重连打断采样；释放后重新允许重连。</summary>
    public async Task<IDisposable> BeginTestScopeAsync(CancellationToken ct = default)
    {
        // 必须异步且可取消：以前是同步 Wait()，UI 线程调用时整窗卡到拿到门闩为止，
        // 而门闩又可能被一个正在结束的测试持有，表现为「点开始测试没反应」。
        await _testGate.WaitAsync(ct);
        return new TestScope(this);
    }

    /// <summary>
    /// 只重连单个设备，不动其他通道。自动重连不能调用 ApplySettingsAsync：
    /// 那会把四个设备全部断开重开，正在采样的通道会被打断。
    /// 测试作用域持有期间直接返回 busy，避免检查与重连之间的竞态。
    /// </summary>
    public async Task<DeviceReconnectResult> ReconnectAsync(DeviceKind device, CancellationToken ct = default)
    {
        if (UseMock)
            return new DeviceReconnectResult(device, true, "mock");

        if (_lastSettings == null)
            return new DeviceReconnectResult(device, false, "settings not applied");

        if (IsConnected(device))
            return new DeviceReconnectResult(device, true, "already connected");

        if (!_testGate.Wait(0))
            return new DeviceReconnectResult(device, false, "test in progress");

        try
        {
            try
            {
                switch (device)
                {
                    case DeviceKind.Io:
                        await TryConnectWithAutoDetectAsync(
                            DeviceKind.Io, () => _realIo.ConnectAsync(GetPort(DeviceKind.Io), ct), ct);
                        break;

                    case DeviceKind.Pressure:
                        await TryConnectWithAutoDetectAsync(DeviceKind.Pressure, async () =>
                        {
                            await _realPressure.ConnectAsync(GetPort(DeviceKind.Pressure), ct);
                            try
                            {
                                // 单位必须回到 kPa，否则气动量全部错且无告警
                                if (!await _realPressure.SwitchUnitAsync(PressureUnit.KPa, ct))
                                    throw new InvalidOperationException(L("HwErrSwitchUnitKpaFailed", "Switch unit to kPa failed"));
                            }
                            catch
                            {
                                try { await _realPressure.DisconnectAsync(); } catch { /* 清理失败不改写原始错误 */ }
                                throw;
                            }
                        }, ct);
                        break;

                    case DeviceKind.Electric:
                        await TryConnectWithAutoDetectAsync(
                            DeviceKind.Electric, () => _realElectric.ConnectAsync(GetPort(DeviceKind.Electric), ct), ct);
                        break;

                    case DeviceKind.TempHumi:
                        if (_lastSettings is { EnableTempHumiSensor: false })
                            return new DeviceReconnectResult(device, false, "disabled");
                        await TryConnectWithAutoDetectAsync(
                            DeviceKind.TempHumi, () => _realTempHumi.ConnectAsync(GetPort(DeviceKind.TempHumi), ct), ct);
                        break;

                    case DeviceKind.PowerSupply:
                        if (_lastSettings is { EnablePowerSupply: false })
                            return new DeviceReconnectResult(device, false, "disabled");
                        await TryConnectWithAutoDetectAsync(
                            DeviceKind.PowerSupply,
                            () => _realPowerSupply.ConnectAsync(GetPort(DeviceKind.PowerSupply), ct),
                            ct);
                        break;

                    case DeviceKind.AcPowerSource:
                        if (_lastSettings is { EnableAcPowerSource: false })
                            return new DeviceReconnectResult(device, false, "disabled");
                        await TryConnectWithAutoDetectAsync(
                            DeviceKind.AcPowerSource,
                            () => _realAcPowerSource.ConnectAsync(GetPort(DeviceKind.AcPowerSource), ct),
                            ct);
                        break;
                }

                bool ok = IsConnected(device);
                return new DeviceReconnectResult(device, ok, ok ? "reconnected" : "no response");
            }
            catch (Exception ex)
            {
                FrameLogged?.Invoke($"RECONNECT_ERR[{device}]: {ex.Message}");
                return new DeviceReconnectResult(device, false, ex.Message);
            }
        }
        finally
        {
            _testGate.Release();
        }
    }

    /// <summary>当前参数连不上时，对该设备定向做一次端口+波特率探测并重试。</summary>
    private async Task TryConnectWithAutoDetectAsync(
        DeviceKind device, Func<Task> connect, CancellationToken ct)
    {
        try
        {
            await connect();
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FrameLogged?.Invoke($"RECONNECT_TRY[{device}]: {ex.Message}");
        }

        var hit = await Detector.DetectAsync(device, GetRuntimeParam(device), ct);
        if (hit == null) return;

        if (_lastSettings != null)
            ApplyProbeResults(new[] { hit }, _lastSettings);
        else
            _runtimeParams[hit.Device] = hit.Parameters;
        SyncDriverParams();

        await connect();
    }

    private sealed class TestScope(HardwareManager owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            // using + 显式 Dispose 同时出现时，bool 标志在两个线程上都有竞态窗口，
            // 一次误判 Release 就会把信号量抬到 2，之后「测试期间禁止重连」直接失效。
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            owner._testGate.Release();
        }
    }

    /// <summary>
    /// 逐设备断开。任一设备断开失败只记日志，绝不抛出：
    /// ApplySettingsAsync 第一行就调用本方法，若这里抛出，异常会一路冒泡到 App.OnStartup 的
    /// catch → Shutdown(-1)，等于「一个设备异常拖垮整个程序」，与逐设备隔离的目标相悖。
    /// </summary>
    public async Task DisconnectAllAsync()
    {
        await SafeDisconnectAsync("4I4D", _realIo.DisconnectAsync);
        await SafeDisconnectAsync("218A", _realPressure.DisconnectAsync);
        await SafeDisconnectAsync("ZWD415", _realElectric.DisconnectAsync);
        await SafeDisconnectAsync("BDSWL", _realTempHumi.DisconnectAsync);
        await SafeDisconnectAsync("PSU", _realPowerSupply.DisconnectAsync);
        await SafeDisconnectAsync("HEC-1110", _realAcPowerSource.DisconnectAsync);
        await SafeDisconnectAsync("RPM", _realRpm.DisconnectAsync);

        await SafeDisconnectAsync("Mock4I4D", _mockIo.DisconnectAsync);
        await SafeDisconnectAsync("Mock218A", _mockPressure.DisconnectAsync);
        await SafeDisconnectAsync("MockZWD415", _mockElectric.DisconnectAsync);
        await SafeDisconnectAsync("MockBDSWL", _mockTempHumi.DisconnectAsync);
        await SafeDisconnectAsync("MockPSU", _mockPowerSupply.DisconnectAsync);
        await SafeDisconnectAsync("MockHEC-1110", _mockAcPowerSource.DisconnectAsync);
        await SafeDisconnectAsync("MockRPM", _mockRpm.DisconnectAsync);
    }

    private async Task SafeDisconnectAsync(string deviceName, Func<Task> disconnectAction)
    {
        try
        {
            await disconnectAction();
        }
        catch (Exception ex)
        {
            FrameLogged?.Invoke($"DISCONNECT_ERR[{deviceName}]: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAllAsync();
        await _realIo.DisposeAsync();
        await _realPressure.DisposeAsync();
        await _realElectric.DisposeAsync();
        await _realTempHumi.DisposeAsync();
        await _realPowerSupply.DisposeAsync();
        await _realAcPowerSource.DisposeAsync();
        await _realRpm.DisposeAsync();
    }

    private sealed class RpmProxy(HardwareManager owner) : IRpmMeter
    {
        public bool IsConnected => owner.ActiveRpm.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveRpm.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveRpm.DisconnectAsync();
        public Task<int?> ReadRpmAsync(CancellationToken ct = default) => owner.ActiveRpm.ReadRpmAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class IoProxy(HardwareManager owner) : IIOController
    {
        public bool IsConnected => owner.ActiveIo.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveIo.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveIo.DisconnectAsync();
        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default) => owner.ActiveIo.SetChannelAsync(channel, on, ct);
        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => owner.ActiveIo.SetAllOffAsync(ct);
        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => owner.ActiveIo.SetAllAsync(on, ct);
        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default) => owner.ActiveIo.SetBitmaskAsync(bitmask, ct);
        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default) => owner.ActiveIo.ReadOutputsAsync(ct);
        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => owner.ActiveIo.ReadInputsAsync(ct);
        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default)
            => owner.ActiveIo.SetChannelModeAsync(channel, mode, ct);
        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default)
            => owner.ActiveIo.ReadChannelModeAsync(channel, ct);
        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default) => owner.ActiveIo.SetCommTimeoutAsync(seconds, ct);
        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default) => owner.ActiveIo.SetInputUploadAsync(mode, ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class PressureProxy(HardwareManager owner) : IPressureMeter
    {
        public bool IsConnected => owner.ActivePressure.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActivePressure.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActivePressure.DisconnectAsync();
        public Task<double?> ReadPressureAsync(CancellationToken ct = default) => owner.ActivePressure.ReadPressureAsync(ct);
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default) => owner.ActivePressure.SwitchUnitAsync(unit, ct);
        public Task<PressureZeroResult> ZeroModuleAsync(CancellationToken ct = default) => owner.ActivePressure.ZeroModuleAsync(ct);
        public Task<string?> ReadFirmwareVersionAsync(CancellationToken ct = default) => owner.ActivePressure.ReadFirmwareVersionAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ElectricProxy(HardwareManager owner) : IElectricMeter
    {
        public bool IsConnected => owner.ActiveElectric.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveElectric.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveElectric.DisconnectAsync();
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default) => owner.ActiveElectric.ReadAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TempHumiProxy(HardwareManager owner) : ITempHumiSensor
    {
        public bool IsConnected => owner.ActiveTempHumi.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveTempHumi.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveTempHumi.DisconnectAsync();
        public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default) => owner.ActiveTempHumi.ReadAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class PowerSupplyProxy(HardwareManager owner) : IPowerSupply
    {
        public bool IsConnected => owner.ActivePowerSupply.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActivePowerSupply.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActivePowerSupply.DisconnectAsync();
        public Task<PowerSupplyReading?> ReadAsync(CancellationToken ct = default) => owner.ActivePowerSupply.ReadAsync(ct);
        public Task<bool> SetVoltageAsync(double voltage, CancellationToken ct = default) => owner.ActivePowerSupply.SetVoltageAsync(voltage, ct);
        public Task<bool> SetCurrentAsync(double current, CancellationToken ct = default) => owner.ActivePowerSupply.SetCurrentAsync(current, ct);
        public Task<bool> ApplyAsync(double voltage, double current, CancellationToken ct = default) => owner.ActivePowerSupply.ApplyAsync(voltage, current, ct);
        public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default) => owner.ActivePowerSupply.SetOutputAsync(on, ct);
        public Task<bool> SetProtectionAsync(double overVoltage, double overCurrent, CancellationToken ct = default)
            => owner.ActivePowerSupply.SetProtectionAsync(overVoltage, overCurrent, ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class AcPowerSourceProxy(HardwareManager owner) : IAcPowerSource
    {
        public bool IsConnected => owner.ActiveAcPowerSource.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveAcPowerSource.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveAcPowerSource.DisconnectAsync();
        public Task<AcPowerReading?> ReadAsync(CancellationToken ct = default) => owner.ActiveAcPowerSource.ReadAsync(ct);
        public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default) => owner.ActiveAcPowerSource.SetFrequencyAsync(hertz, ct);
        public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default) => owner.ActiveAcPowerSource.SetVoltageAsync(volts, ct);
        public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default) => owner.ActiveAcPowerSource.SetHighRangeVoltageAsync(volts, ct);
        public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default) => owner.ActiveAcPowerSource.SetMaxCurrentAsync(amps, ct);
        public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default) => owner.ActiveAcPowerSource.SetOutputAsync(on, ct);
        public Task<bool> ClearFaultAsync(CancellationToken ct = default) => owner.ActiveAcPowerSource.ClearFaultAsync(ct);
        public Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default) => owner.ActiveAcPowerSource.ReadSerialNumberAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
