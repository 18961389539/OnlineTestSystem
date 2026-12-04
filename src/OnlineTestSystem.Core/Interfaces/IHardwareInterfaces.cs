using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

public interface IIOController : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default);
    Task<bool> SetAllOffAsync(CancellationToken ct = default);
}

public interface IPressureMeter : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(string portName, CancellationToken ct = default);
    Task DisconnectAsync();
    Task<double?> ReadPressureAsync(CancellationToken ct = default);
    Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default);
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
