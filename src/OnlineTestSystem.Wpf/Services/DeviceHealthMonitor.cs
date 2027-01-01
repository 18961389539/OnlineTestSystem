using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using Serilog;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 设备健康监控：周期检查各串口设备的在线状态与最近一次应答，
/// 状态翻转时写事件表；非测试期按退避策略自动重连单台设备。
/// </summary>
public sealed class DeviceHealthMonitor : IAsyncDisposable
{
    private static readonly TimeSpan[] RetryBackoff =
    {
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromMinutes(5)
    };

    private readonly HardwareManager _hardware;
    private readonly TestEngine _engine;
    private readonly OnlineTestRepository _repo;

    private readonly object _gate = new();
    private readonly Dictionary<DeviceKind, DeviceState> _states = new();
    private readonly Dictionary<DeviceKind, DateTime> _nextRetry = new();
    private readonly Dictionary<DeviceKind, int> _retryStep = new();
    private readonly Dictionary<DeviceKind, DateTime> _lastErrorEvent = new();
    private readonly Dictionary<DeviceKind, DateTime> _lastNoDataEvent = new();
    private readonly Dictionary<(DeviceKind Device, DeviceEventKind Kind), DateTime> _lastStateEvent = new();
    private readonly Dictionary<string, DeviceKind> _portMap = new(StringComparer.OrdinalIgnoreCase);

    private AppRuntimeSettings _settings = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _firstPass = true;

    public DeviceHealthMonitor(HardwareManager hardware, TestEngine engine, OnlineTestRepository repo)
    {
        _hardware = hardware;
        _engine = engine;
        _repo = repo;
        _hardware.FrameLogged += OnFrameLogged;
        ApplySettings(new AppRuntimeSettings());
    }

    public event Action? HealthChanged;

    public void ApplySettings(AppRuntimeSettings settings)
    {
        _settings = settings;

        lock (_gate)
        {
            _portMap.Clear();
            AddPort(settings.Com4I4D, DeviceKind.Io);
            AddPort(settings.Com218A, DeviceKind.Pressure);
            AddPort(settings.ComZWD415, DeviceKind.Electric);
            AddPort(settings.ComDwsp, DeviceKind.TempHumi);
            AddPort(settings.ComPowerSupply, DeviceKind.PowerSupply);
            AddPort(settings.ComAcPowerSource, DeviceKind.AcPowerSource);
        }
    }

    private void AddPort(string? port, DeviceKind device)
    {
        string key = (port ?? string.Empty).Trim();
        if (key.Length > 0) _portMap[key] = device;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        if (_loop != null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public IReadOnlyList<DeviceHealthSnapshot> GetSnapshot()
    {
        lock (_gate)
        {
            return Enum.GetValues<DeviceKind>()
                .Select(device =>
                {
                    var state = GetOrCreate(device);
                    return new DeviceHealthSnapshot(
                        device,
                        GetPort(device),
                        state.IsConnected,
                        state.LastFrameAt,
                        state.LastChangedAt,
                        state.DisconnectCount,
                        state.ErrorCount,
                        state.LastError,
                        DeviceFreshnessEvaluator.Evaluate(
                            state.IsConnected, _engine.IsTesting, state.LastFrameAt, DateTimeOffset.Now));
                })
                .ToList();
        }
    }

    private string GetPort(DeviceKind device) => device switch
    {
        DeviceKind.Io => _settings.Com4I4D,
        DeviceKind.Pressure => _settings.Com218A,
        DeviceKind.Electric => _settings.ComZWD415,
        DeviceKind.TempHumi => _settings.ComDwsp,
        DeviceKind.PowerSupply => _settings.ComPowerSupply,
        DeviceKind.AcPowerSource => _settings.ComAcPowerSource,
        _ => string.Empty
    };

    /// <summary>手动自检：已连接的直接通过，离线的尝试重连一次，并把结果写进事件表。</summary>
    public async Task<IReadOnlyList<DeviceReconnectResult>> RunSelfTestAsync(CancellationToken ct = default)
    {
        var results = new List<DeviceReconnectResult>();

        foreach (var device in Enum.GetValues<DeviceKind>())
        {
            if (_hardware.IsConnected(device))
            {
                results.Add(new DeviceReconnectResult(device, true, "online"));
                continue;
            }

            var result = await _hardware.ReconnectAsync(device, ct);
            results.Add(result);

            if (result.Success)
            {
                lock (_gate)
                {
                    GetOrCreate(device).LastError = string.Empty;
                }
                await WriteEventAsync(device, DeviceEventKind.Reconnected, "self-test: " + result.Message, ct);
            }
            else
            {
                await WriteEventAsync(device, DeviceEventKind.Error, "self-test: " + result.Message, ct);
            }
        }

        return results;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var device in Enum.GetValues<DeviceKind>())
                {
                    bool connected = _hardware.IsConnected(device);
                    bool changed;

                    lock (_gate)
                    {
                        var state = GetOrCreate(device);
                        changed = state.IsConnected != connected;
                        if (changed)
                        {
                            state.IsConnected = connected;
                            state.LastChangedAt = DateTimeOffset.Now;
                            if (!connected) state.DisconnectCount++;
                        }
                    }

                    if (changed)
                    {
                        if (connected)
                        {
                            _retryStep[device] = 0;
                            lock (_gate)
                            {
                                GetOrCreate(device).LastError = string.Empty;
                            }
                            await WriteStateEventAsync(device, DeviceEventKind.Reconnected, "device online", ct);
                        }
                        else if (!_firstPass)
                        {
                            await WriteStateEventAsync(device, DeviceEventKind.Disconnected, "device offline", ct);
                        }
                    }

                    if (!connected)
                        await TryAutoReconnectAsync(device, ct);

                    await CheckNoDataAsync(device, ct);
                }

                _firstPass = false;
                HealthChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Device health loop failed");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TryAutoReconnectAsync(DeviceKind device, CancellationToken ct)
    {
        if (!_settings.AutoReconnect) return;
        if (_hardware.UseMock) return;
        if (!IsDeviceEnabled(device)) return;

        // 测试中绝不重连：断开重开会让采样读到空值，直接判 NG
        if (_engine.IsTesting) return;

        DateTime now = DateTime.Now;
        if (_nextRetry.TryGetValue(device, out var next) && now < next) return;

        int step = Math.Clamp(_retryStep.GetValueOrDefault(device), 0, RetryBackoff.Length - 1);
        _nextRetry[device] = now + RetryBackoff[step];
        _retryStep[device] = Math.Min(step + 1, RetryBackoff.Length - 1);

        var result = await _hardware.ReconnectAsync(device, ct);
        if (result.Success)
        {
            _retryStep[device] = 0;
            lock (_gate)
            {
                GetOrCreate(device).LastError = string.Empty;
            }
            await WriteEventAsync(device, DeviceEventKind.Reconnected, "auto reconnect: " + result.Message, ct);
            return;
        }

        lock (_gate)
        {
            var state = GetOrCreate(device);
            state.ErrorCount++;
            state.LastError = result.Message;
        }

        // 同一设备的失败事件最多每 10 分钟记一条，避免拔线一晚上写满表
        if (_lastErrorEvent.TryGetValue(device, out var last) && now - last < TimeSpan.FromMinutes(10))
            return;

        _lastErrorEvent[device] = now;
        await WriteEventAsync(device, DeviceEventKind.Error, "auto reconnect failed: " + result.Message, ct);
    }

    private bool IsDeviceEnabled(DeviceKind device) => device switch
    {
        DeviceKind.TempHumi => _settings.EnableTempHumiSensor,
        DeviceKind.PowerSupply => _settings.EnablePowerSupply,
        DeviceKind.AcPowerSource => _settings.EnableAcPowerSource,
        _ => true
    };

    private async Task CheckNoDataAsync(DeviceKind device, CancellationToken ct)
    {
        if (!_engine.IsTesting) return;

        bool stale;
        lock (_gate)
        {
            var state = GetOrCreate(device);
            stale = state.IsConnected
                    && DeviceFreshnessEvaluator.Evaluate(true, true, state.LastFrameAt, DateTimeOffset.Now)
                       == DeviceDataFreshness.Stale;
        }
        if (!stale) return;

        // 同一设备 5 分钟内最多记一条，避免设备长时间无应答时刷屏。
        DateTime now = DateTime.Now;
        lock (_gate)
        {
            if (_lastNoDataEvent.TryGetValue(device, out var last) && now - last < TimeSpan.FromMinutes(5))
                return;
            _lastNoDataEvent[device] = now;
        }

        await WriteEventAsync(
            device,
            DeviceEventKind.NoData,
            $"no data for over {(int)DeviceFreshnessEvaluator.StaleAfter.TotalSeconds}s during test",
            ct);
    }

    private void OnFrameLogged(string message)
    {
        // 形如 "RX[COM3]: ..."；只有收到应答才算通信正常
        if (message.Length < 4 || !message.StartsWith("RX[", StringComparison.Ordinal)) return;

        int end = message.IndexOf(']', 3);
        if (end < 0) return;

        string port = message[3..end];
        DeviceKind device;
        lock (_gate)
        {
            if (!_portMap.TryGetValue(port, out device)) return;
            var state = GetOrCreate(device);
            state.LastFrameAt = DateTimeOffset.Now;
            _lastNoDataEvent.Remove(device);
        }
    }

    /// <summary>断线/恢复事件每设备每 30 秒最多一条，避免接触不良时事件表被刷屏。</summary>
    private async Task WriteStateEventAsync(
        DeviceKind device,
        DeviceEventKind kind,
        string message,
        CancellationToken ct)
    {
        DateTime now = DateTime.Now;
        lock (_gate)
        {
            var key = (device, kind);
            if (_lastStateEvent.TryGetValue(key, out var last) && now - last < TimeSpan.FromSeconds(30))
                return;
            _lastStateEvent[key] = now;
        }

        await WriteEventAsync(device, kind, message, ct);
    }

    private async Task WriteEventAsync(DeviceKind device, DeviceEventKind kind, string message, CancellationToken ct)
    {
        try
        {
            await _repo.AddDeviceEventAsync(new DeviceEvent
            {
                Timestamp = DateTime.Now,
                Device = device.ToString(),
                Kind = kind.ToString(),
                Message = message
            }, ct);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to persist device event {Device} {Kind}", device, kind);
        }
    }

    private DeviceState GetOrCreate(DeviceKind device)
    {
        if (!_states.TryGetValue(device, out var state))
        {
            state = new DeviceState { IsConnected = _hardware.IsConnected(device) };
            _states[device] = state;
        }
        return state;
    }

    public async ValueTask DisposeAsync()
    {
        _hardware.FrameLogged -= OnFrameLogged;
        await StopAsync();
    }

    private sealed class DeviceState
    {
        public bool IsConnected;
        public DateTimeOffset? LastFrameAt;
        public DateTimeOffset? LastChangedAt;
        public int DisconnectCount;
        public int ErrorCount;
        public string LastError = string.Empty;
    }
}
