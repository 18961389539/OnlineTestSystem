using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Mock;

namespace OnlineTestSystem.Hardware;

public sealed class HardwareManager : IAsyncDisposable
{
    private readonly HhcR4I4DController _realIo = new();
    private readonly Const218APressureMeter _realPressure = new();
    private readonly Zwd415ElectricMeter _realElectric = new();
    private readonly BdswlTempHumiSensor _realTempHumi = new();

    private readonly MockIOController _mockIo;
    private readonly MockPressureMeter _mockPressure;
    private readonly MockElectricMeter _mockElectric;
    private readonly MockTempHumiSensor _mockTempHumi;

    public MockHardwareState MockState { get; } = new();
    public bool UseMock { get; private set; } = true;
    public IReadOnlyList<string> LastConnectionErrors { get; private set; } = Array.Empty<string>();

    private AppRuntimeSettings? _lastSettings;

    /// <summary>测试执行期间占用的门闩：自动/手动重连在测试中必须被拒绝。</summary>
    private readonly SemaphoreSlim _testGate = new(1, 1);

    public IIOController IO { get; }
    public IPressureMeter Pressure { get; }
    public IElectricMeter Electric { get; }
    public ITempHumiSensor TempHumi { get; }

    public event Action<string>? FrameLogged;

    public HardwareManager()
    {
        _mockIo = new MockIOController(MockState);
        _mockPressure = new MockPressureMeter(MockState);
        _mockElectric = new MockElectricMeter(MockState);
        _mockTempHumi = new MockTempHumiSensor(MockState);

        _realIo.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realPressure.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realElectric.FrameLogged += msg => FrameLogged?.Invoke(msg);
        _realTempHumi.FrameLogged += msg => FrameLogged?.Invoke(msg);

        IO = new IoProxy(this);
        Pressure = new PressureProxy(this);
        Electric = new ElectricProxy(this);
        TempHumi = new TempHumiProxy(this);
    }

    private IIOController ActiveIo => UseMock ? _mockIo : _realIo;
    private IPressureMeter ActivePressure => UseMock ? _mockPressure : _realPressure;
    private IElectricMeter ActiveElectric => UseMock ? _mockElectric : _realElectric;
    private ITempHumiSensor ActiveTempHumi => UseMock ? _mockTempHumi : _realTempHumi;

    public async Task<IReadOnlyList<string>> ApplySettingsAsync(
        AppRuntimeSettings settings,
        double ratedVoltage,
        bool connectTempHumiEvenIfDisabled = false,
        CancellationToken ct = default)
    {
        await DisconnectAllAsync();
        UseMock = settings.UseMockHardware;
        _lastSettings = settings;
        MockState.RatedVoltage = ratedVoltage > 0 ? ratedVoltage : 220;

        var errors = new List<string>();

        var plan = new List<(string Device, string Port, Func<Task> Connect)>
        {
            ("4I4D", settings.Com4I4D, () => ActiveIo.ConnectAsync(settings.Com4I4D, ct)),
            ("218A", settings.Com218A, async () =>
            {
                await ActivePressure.ConnectAsync(settings.Com218A, ct);
                // 启动必须强制 kPa：VB6 从不设置单位，调试窗还能切成 inH2O（frmDebug.frm:632），
                // 一旦单位不是 kPa，后续全部气动量都会错且无任何告警。
                if (!await ActivePressure.SwitchUnitAsync(PressureUnit.KPa, ct))
                    throw new InvalidOperationException("切换单位到 kPa 失败");
            }),
            ("871XC", settings.Com871XC, () => ActiveElectric.ConnectAsync(settings.Com871XC, ct))
        };

        if (settings.EnableTempHumiSensor || connectTempHumiEvenIfDisabled)
            plan.Add(("BDSWL", settings.ComDwsp, () => ActiveTempHumi.ConnectAsync(settings.ComDwsp, ct)));

        var pending = new List<(string Device, string Port, Func<Task> Connect)>();
        if (UseMock)
        {
            pending.AddRange(plan);
        }
        else
        {
            // 端口预检：空端口名 / 多设备配同一端口。
            // 直接 Open 只会得到晦涩的 IO 异常，且重复的那个设备会静默离线，这里前置拦截并给出明确原因。
            var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in plan)
            {
                var port = (item.Port ?? string.Empty).Trim();
                if (port.Length == 0)
                {
                    errors.Add($"{item.Device}: 端口未配置");
                    continue;
                }
                if (owner.TryGetValue(port, out var first))
                {
                    errors.Add($"{item.Device}({port}): 与 {first} 端口重复，未连接");
                    continue;
                }
                owner[port] = item.Device;
                pending.Add(item);
            }
        }

        foreach (var (device, port, connect) in pending)
            await TryConnectAsync(device, port, connect, errors);

        LastConnectionErrors = errors;
        return errors;
    }

    private async Task TryConnectAsync(string deviceName, string portName, Func<Task> connectAction, List<string> errors)
    {
        try
        {
            await connectAction();
        }
        catch (Exception ex)
        {
            var msg = $"{deviceName}({portName}): {ex.Message}";
            errors.Add(msg);
            FrameLogged?.Invoke($"CONNECT_ERR[{deviceName}]: {msg}");
        }
    }

    public string GetPort(DeviceKind device) => device switch
    {
        DeviceKind.Io => _lastSettings?.Com4I4D ?? string.Empty,
        DeviceKind.Pressure => _lastSettings?.Com218A ?? string.Empty,
        DeviceKind.Electric => _lastSettings?.Com871XC ?? string.Empty,
        DeviceKind.TempHumi => _lastSettings?.ComDwsp ?? string.Empty,
        _ => string.Empty
    };

    public bool IsConnected(DeviceKind device) => device switch
    {
        DeviceKind.Io => IO.IsConnected,
        DeviceKind.Pressure => Pressure.IsConnected,
        DeviceKind.Electric => Electric.IsConnected,
        DeviceKind.TempHumi => TempHumi.IsConnected,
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
                        await _realIo.ConnectAsync(_lastSettings.Com4I4D, ct);
                        break;

                    case DeviceKind.Pressure:
                        await _realPressure.ConnectAsync(_lastSettings.Com218A, ct);
                        // 单位必须回到 kPa，否则气动量全部错且无告警
                        if (!await _realPressure.SwitchUnitAsync(PressureUnit.KPa, ct))
                            throw new InvalidOperationException("Switch unit to kPa failed");
                        break;

                    case DeviceKind.Electric:
                        await _realElectric.ConnectAsync(_lastSettings.Com871XC, ct);
                        break;

                    case DeviceKind.TempHumi:
                        await _realTempHumi.ConnectAsync(_lastSettings.ComDwsp, ct);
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
        await SafeDisconnectAsync("871XC", _realElectric.DisconnectAsync);
        await SafeDisconnectAsync("BDSWL", _realTempHumi.DisconnectAsync);

        await SafeDisconnectAsync("Mock4I4D", _mockIo.DisconnectAsync);
        await SafeDisconnectAsync("Mock218A", _mockPressure.DisconnectAsync);
        await SafeDisconnectAsync("Mock871XC", _mockElectric.DisconnectAsync);
        await SafeDisconnectAsync("MockBDSWL", _mockTempHumi.DisconnectAsync);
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
    }

    private sealed class IoProxy(HardwareManager owner) : IIOController
    {
        public bool IsConnected => owner.ActiveIo.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActiveIo.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActiveIo.DisconnectAsync();
        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default) => owner.ActiveIo.SetChannelAsync(channel, on, ct);
        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => owner.ActiveIo.SetAllOffAsync(ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class PressureProxy(HardwareManager owner) : IPressureMeter
    {
        public bool IsConnected => owner.ActivePressure.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => owner.ActivePressure.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => owner.ActivePressure.DisconnectAsync();
        public Task<double?> ReadPressureAsync(CancellationToken ct = default) => owner.ActivePressure.ReadPressureAsync(ct);
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default) => owner.ActivePressure.SwitchUnitAsync(unit, ct);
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
}
