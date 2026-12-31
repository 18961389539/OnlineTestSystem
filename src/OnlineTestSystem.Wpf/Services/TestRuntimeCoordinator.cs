using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using Serilog;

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
        CancellationToken ct = default,
        bool runStartupZeroCalibration = false,
        Action<string>? report = null)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            var errors = await _hardware.ApplySettingsAsync(
                configuration.Settings,
                configuration.Model.RotateVol,
                ct: ct);

            // 启动零点准备必须在 StartMonitor 之前完成：四路堵孔气缸缩回通大气 → 仪表内清零，
            // 避免监控循环先跑起来时气缸还停在上一状态。失败不抛异常、不阻断启动。
            if (runStartupZeroCalibration)
                LastStartupZeroCalibration = await RunStartupZeroCalibrationAsync(configuration, report, ct);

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

    /// <summary>最近一次启动零点校准的结果；未启用启动校准（恢复监控/配置修复重连）时为 null。</summary>
    public StartupZeroCalibrationResult? LastStartupZeroCalibration { get; private set; }

    /// <summary>
    /// 程序启动时的零点准备：四路堵孔气缸全部缩回（所有孔通大气）→ 等读数稳定在大气基准 →
    /// 下发 CONST218A 仪表内清零（PRESsure:ZERO）→ 回读确认读到 0 附近。
    /// 不抛异常、不阻断启动：失败只记录日志并返回结果，由调用方在界面提示；
    /// 设备未连接、读数不稳定、稳定但不在大气、指令报错时都不会下发清零指令。
    /// </summary>
    private async Task<StartupZeroCalibrationResult> RunStartupZeroCalibrationAsync(
        TestRuntimeConfiguration configuration,
        Action<string>? report,
        CancellationToken ct)
    {
        var io = _hardware.IO;
        var pressure = _hardware.Pressure;
        if (!io.IsConnected || !pressure.IsConnected)
        {
            // 离线原因已由 ApplySettingsAsync 的 errors 给出，这里只记录跳过，不重复报警。
            var skippedResult = StartupZeroCalibrationResult.Skipped(
                $"Startup zero calibration skipped: IO connected={io.IsConnected}, pressure connected={pressure.IsConnected}.");
            Log.Information("[StartupZero] {Message}", skippedResult.Message);
            return skippedResult;
        }

        var service = new StartupZeroCalibrationService();
        var mapping = IoChannelMapping.FromJson(configuration.Settings.IoChannelMapJson);
        StartupZeroCalibrationResult result = await service.RunAsync(
            io,
            pressure,
            mapping,
            phase => report?.Invoke(StartupZeroPhaseText(phase)),
            message => Log.Information("[StartupZero] {Message}", message),
            ct);

        if (result.Succeeded)
            Log.Information("[StartupZero] {Message}", result.Message);
        else if (result.Outcome == StartupZeroCalibrationOutcome.Failed)
            Log.Warning("[StartupZero] {Message}", result.Message);

        return result;
    }

    private static string StartupZeroPhaseText(StartupZeroCalibrationPhase phase) => phase switch
    {
        StartupZeroCalibrationPhase.RetractingCylinders =>
            Loc.T("SplashRetractCylinders", "Retracting hole-blocking cylinders..."),
        StartupZeroCalibrationPhase.WaitingAtmosphere =>
            Loc.T("SplashWaitAtmosphere", "Waiting for pressure to settle at atmosphere..."),
        StartupZeroCalibrationPhase.Zeroing =>
            Loc.T("SplashZeroCalibration", "Zeroing pressure gauge..."),
        _ => Loc.T("SplashVerifyZeroCalibration", "Verifying gauge zero...")
    };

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
