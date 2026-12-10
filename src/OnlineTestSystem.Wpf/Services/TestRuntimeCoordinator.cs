using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Wpf.Services;

public sealed record TestRuntimeConfiguration(
    AppRuntimeSettings Settings,
    VacuumModelSetting Model,
    CalibrationProfile Amend3a,
    CalibrationProfile Amend3b);

/// <summary>
/// 统一负责测试配置、串口会话和后台硬件监控的生命周期。
/// ViewModel 只消费状态，不再自行决定停止顺序或遗漏安全停机。
/// </summary>
public sealed class TestRuntimeCoordinator : IAsyncDisposable
{
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager _hardware;
    private readonly TestEngine _engine;
    private readonly DeviceHealthMonitor? _healthMonitor;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private bool _paused;

    public TestRuntimeCoordinator(
        OnlineTestRepository repo,
        HardwareManager hardware,
        TestEngine engine,
        DeviceHealthMonitor? healthMonitor = null)
    {
        _repo = repo;
        _hardware = hardware;
        _engine = engine;
        _healthMonitor = healthMonitor;
    }

    public async Task<TestRuntimeConfiguration> LoadConfigurationAsync(CancellationToken ct = default)
    {
        var settings = await _repo.GetRuntimeSettingsAsync(ct);
        var model = await _repo.GetActiveModelAsync(ct);
        if (model.Id <= 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.NoActiveModel,
                "No active model is configured. Add and select a model before starting production.");
        var (amend3a, amend3b) = await _repo.GetCalibrationProfilesAsync(ct);
        TestConfigurationValidator.Validate(model, settings, amend3a, amend3b);

        _engine.UpdateConfiguration(model, settings, amend3a, amend3b);
        _healthMonitor?.ApplySettings(settings);
        return new TestRuntimeConfiguration(settings, model, amend3a, amend3b);
    }

    /// <summary>
    /// 只把配方读出来供界面展示：不做校验、也不更新引擎。
    /// 用于「配方被校验拒绝」的降级路径 —— 这时不能让界面变成一片空白，
    /// 操作员得能看见当前配方才知道要改哪一项。
    /// </summary>
    public async Task<TestRuntimeConfiguration> LoadConfigurationForDisplayAsync(CancellationToken ct = default)
    {
        var settings = await _repo.GetRuntimeSettingsAsync(ct);
        var model = await _repo.GetActiveModelAsync(ct);
        var (amend3a, amend3b) = await _repo.GetCalibrationProfilesAsync(ct);
        return new TestRuntimeConfiguration(settings, model, amend3a, amend3b);
    }

    public async Task<IReadOnlyList<string>> StartAsync(
        TestRuntimeConfiguration configuration,
        CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            var errors = await _hardware.ApplySettingsAsync(
                configuration.Settings,
                configuration.Model.RotateVol,
                ct: ct);
            _engine.StartMonitor();
            _healthMonitor?.Start();
            _paused = false;
            return errors;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<TestRuntimeConfiguration> ResumeAsync(CancellationToken ct = default)
    {
        var configuration = await LoadConfigurationAsync(ct);
        await StartAsync(configuration, ct);
        return configuration;
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_healthMonitor != null)
                await _healthMonitor.StopAsync();
            await _engine.StopMonitorAsync();

            bool outputsUnsafe = _hardware.IO.IsConnected && !await _engine.StopOutputsAsync(ct);
            await _hardware.DisconnectAllAsync();
            _paused = true;

            if (outputsUnsafe)
                throw new HardwareSafetyException(
                    "HwErrOutputsUnsafe",
                    "The controller did not confirm that all outputs are OFF. Keep the bench powered down.");
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public bool IsPaused => _paused;

    public async ValueTask DisposeAsync() => await PauseAsync();
}
