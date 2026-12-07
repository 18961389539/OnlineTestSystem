using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>应用退出/数据库替换前的统一静默点，保证所有后台任务停在已知状态。</summary>
public sealed class ApplicationLifetimeService : IAsyncDisposable
{
    private readonly MainViewModel _main;
    private readonly DatabaseMaintenanceService _maintenance;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _prepared;
    private bool _suspended;
    private bool _unsafeHardwareState;

    public ApplicationLifetimeService(MainViewModel main, DatabaseMaintenanceService maintenance)
    {
        _main = main;
        _maintenance = maintenance;
    }

    public async Task PrepareForExitAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_prepared) return;
            _suspended = true;
            await _maintenance.StopAsync();
            try
            {
                await _main.PrepareForShutdownAsync();
            }
            catch (HardwareSafetyException)
            {
                _unsafeHardwareState = true;
                throw;
            }
            _prepared = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PrepareForDatabaseRestoreAsync(CancellationToken ct = default)
        => await PrepareForExitAsync(ct);

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_suspended) return;
            if (_unsafeHardwareState)
                throw new HardwareSafetyException(
                    "HwErrResumeBlocked",
                    "Automatic resume is blocked because the outputs were not confirmed OFF. Resolve the hardware condition first.");
            await _main.ResumeMonitoringAsync();
            _maintenance.Start();
            _prepared = false;
            _suspended = false;
            _unsafeHardwareState = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsPrepared => _prepared;

    public async ValueTask DisposeAsync()
        => await PrepareForExitAsync();
}
