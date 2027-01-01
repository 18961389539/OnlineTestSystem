using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>实际承担产品供电的设备类型。</summary>
public enum SupplyDeviceKind
{
    AcPowerSource = 0,
    DcPowerSupply = 1
}

public sealed record SupplyCheckResult(bool Ok, string? ErrorKey = null);

/// <summary>
/// 测试供电控制：按配方的供电类型（交流/直流）选择 PA63000 变频电源或数控直流电源，
/// 负责互锁、设定值下发、输出开关、闭环回读与电压容差监控。
/// <para>
/// 国标 / 欧标 / 美标对试验电源的要求一致：额定电压、额定频率全程保持窄容差。
/// 电压设定与电压容差来自配方；限流按设备类型取固定的硬件安全上限，不随配方配置。
/// </para>
/// </summary>
public sealed class SupplyController
{
    /// <summary>交流变频电源的安全限流上限（A）。</summary>
    public const double AcSafeCurrentLimitA = 30.0;
    /// <summary>数控直流电源的安全限流上限（A）。</summary>
    public const double DcSafeCurrentLimitA = 20.0;

    private readonly IPowerSupply? _psu;
    private readonly IAcPowerSource? _acSource;
    private readonly AppRuntimeSettings _settings;
    private readonly ISupplyPlanResolver _resolver;

    private SupplyPlan _plan = new();
    private double _voltageTolerancePct = 1.0;

    public SupplyController(
        IPowerSupply? psu,
        IAcPowerSource? acSource,
        AppRuntimeSettings settings,
        ISupplyPlanResolver? resolver = null)
    {
        _psu = psu;
        _acSource = acSource;
        _settings = settings;
        _resolver = resolver ?? SupplyPlanResolver.Default;
    }

    /// <summary>程控上电后的稳定等待；测试可调小。</summary>
    public TimeSpan StabilizeDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    public SupplyDeviceKind? ActiveDevice { get; private set; }
    public PowerSupplyType ActiveType { get; private set; } = PowerSupplyType.Ac;
    public double SetVoltage { get; private set; }
    public double SetFrequencyHz { get; private set; }
    public double? MeasuredVoltage { get; private set; }
    public double? MeasuredFrequencyHz { get; private set; }
    public double? MaxVoltageDeviationPct { get; private set; }
    public double? MaxFrequencyDeviationPct { get; private set; }
    public bool? WithinTolerance { get; private set; }
    public string SerialNumber { get; private set; } = string.Empty;

    public string DeviceName => ActiveDevice switch
    {
        SupplyDeviceKind.AcPowerSource => "PA63000",
        SupplyDeviceKind.DcPowerSupply => "PSU",
        _ => string.Empty
    };

    public bool IsProgrammable => ActiveDevice.HasValue;

    /// <summary>每次测试开始前清空上一台的遥测数据。</summary>
    public void ResetTelemetry()
    {
        MeasuredVoltage = null;
        MeasuredFrequencyHz = null;
        MaxVoltageDeviationPct = null;
        MaxFrequencyDeviationPct = null;
        WithinTolerance = null;
        SerialNumber = string.Empty;
        ActiveDevice = null;
    }

    private bool PsuAvailable => _psu != null && _psu.IsConnected && _settings.EnablePowerSupply;
    private bool AcAvailable => _acSource != null && _acSource.IsConnected && _settings.EnableAcPowerSource;

    /// <summary>
    /// 工位硬件可用性（启用开关来自运行设置，在线状态来自电源实例）。
    /// 引擎、界面与报告都以它为输入解析供电方案，避免各处各判一次「电源能不能用」。
    /// </summary>
    public HardwareAvailability Availability => new(
        SupplyPlanResolver.BenchModeOf(_settings),
        _settings.EnableAcPowerSource,
        _acSource?.IsConnected ?? false,
        _settings.EnablePowerSupply,
        _psu?.IsConnected ?? false);

    /// <summary>按当前配方解析供电方案（全系统统一入口）。</summary>
    public SupplyPlan ResolvePlan(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return _resolver.ResolveSupplyPlan(model, Availability);
    }

    /// <summary>
    /// 按供电类型解析本次应使用的程控电源。
    /// 返回 false 表示对应电源未启用或未连接，调用方必须中止测试。
    /// </summary>
    public bool TryResolveDevice(PowerSupplyType type, out SupplyDeviceKind device)
    {
        bool wantPsu = type == PowerSupplyType.Dc;
        device = wantPsu ? SupplyDeviceKind.DcPowerSupply : SupplyDeviceKind.AcPowerSource;
        return wantPsu ? PsuAvailable : AcAvailable;
    }

    /// <summary>当前配方所需的程控电源是否已启用并连接。</summary>
    public bool IsReady(VacuumModelSetting model)
        => ResolvePlan(model).IsAvailable;

    /// <summary>
    /// 按配方启动供电：先互锁断开两路程控电源输出，再下发设定值、开输出并回读确认容差。
    /// </summary>
    public Task<SupplyCheckResult> StartAsync(
        VacuumModelSetting model,
        CancellationToken ct = default)
        => StartAsync(model, ResolvePlan(model), ct);

    /// <summary>
    /// 按已解析的供电方案启动供电。供电类型、设备与设定值全部取自同一份方案，
    /// 引擎看到的与界面显示的、报告记录的必然一致。
    /// </summary>
    public async Task<SupplyCheckResult> StartAsync(
        VacuumModelSetting model,
        SupplyPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(plan);

        _plan = plan;
        _voltageTolerancePct = NormalizeTolerance(model.VoltageTolerancePct);

        ActiveType = plan.SupplyType;
        SetVoltage = plan.TestVoltage;
        SetFrequencyHz = plan.RatedFrequencyHz;
        MeasuredVoltage = null;
        MeasuredFrequencyHz = null;
        MaxVoltageDeviationPct = null;
        MaxFrequencyDeviationPct = null;
        WithinTolerance = null;

        // 继电器直供（无程控设备）同样不能由本控制器上电：明确报出原因，
        // 不能让 Device 为空时走到下面解引用出空引用异常。
        if (!plan.RequiresProgrammableDevice || !plan.IsAvailable)
            return new SupplyCheckResult(false, plan.ReasonCode == SupplyPlanReasonCodes.None
                ? "ErrSupplyNotReady"
                : plan.ReasonCode);

        var device = plan.Device!.Value;
        ActiveDevice = device;
        double safeCurrentLimit = SafeCurrentLimitA(plan.SupplyType);

        // 先确保两台电源输出全部断开（先断后合），再设定并上电
        if (!await EnsureAllOffAsync(ct))
            return new SupplyCheckResult(false, "ErrSupplyInterlock");

        if (device == SupplyDeviceKind.AcPowerSource)
        {
            if (!await ApplyAcSetpointsAsync(SetVoltage, plan.RatedFrequencyHz, safeCurrentLimit, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            SerialNumber = await TryReadSerialNumberAsync(ct);
            if (!await _acSource!.SetOutputAsync(true, ct))
                return new SupplyCheckResult(false, "ErrSupplyOutputOn");
        }
        else
        {
            if (!await ApplyDcSetpointsAsync(SetVoltage, safeCurrentLimit, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            if (!await _psu!.SetOutputAsync(true, ct))
                return new SupplyCheckResult(false, "ErrSupplyOutputOn");
        }

        if (StabilizeDelay > TimeSpan.Zero)
            await Task.Delay(StabilizeDelay, ct);

        var check = await CheckToleranceAsync(ct);
        if (!check.Ok) return check;
        return new SupplyCheckResult(true);
    }

    /// <summary>按生效供电类型取固定的硬件安全限流（A），不随配方配置。</summary>
    private static double SafeCurrentLimitA(PowerSupplyType type)
        => type == PowerSupplyType.Dc ? DcSafeCurrentLimitA : AcSafeCurrentLimitA;

    private async Task<bool> ApplyAcSetpointsAsync(double voltage, double frequency, double currentLimit, CancellationToken ct)
    {
        var ac = _acSource!;
        if (!await ac.SetFrequencyAsync(frequency, ct)) return false;
        if (!await ac.SetVoltageAsync(voltage, ct)) return false;
        if (!await ac.SetMaxCurrentAsync(currentLimit, ct)) return false;
        return true;
    }

    private async Task<bool> ApplyDcSetpointsAsync(double voltage, double currentLimit, CancellationToken ct)
    {
        var psu = _psu!;
        if (!await psu.SetVoltageAsync(voltage, ct)) return false;
        if (!await psu.SetCurrentAsync(currentLimit, ct)) return false;
        // 保护值留出余量：OVP = 1.1×设定电压 + 2V，OCP = 1.2×限流
        double ovp = voltage * 1.1 + 2.0;
        double ocp = currentLimit * 1.2;
        if (!await psu.SetProtectionAsync(ovp, ocp, ct)) return false;
        return true;
    }

    private async Task<string> TryReadSerialNumberAsync(CancellationToken ct)
    {
        try
        {
            uint? sn = await _acSource!.ReadSerialNumberAsync(ct);
            return sn.HasValue ? sn.Value.ToString() : string.Empty;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>读取当前供电设备并校验输出状态、故障位与电压/频率偏差。</summary>
    public async Task<SupplyCheckResult> CheckToleranceAsync(CancellationToken ct = default)
    {
        if (ActiveDevice == null) return new SupplyCheckResult(true);

        if (ActiveDevice == SupplyDeviceKind.AcPowerSource)
        {
            AcPowerReading? reading;
            try
            {
                reading = await _acSource!.ReadAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                reading = null;
            }

            if (!reading.HasValue) return Fail("ErrSupplyRead");
            var r = reading.Value;
            if (!r.IsOutputOn) return Fail("ErrSupplyDropped");
            if (r.IsCurrentOverload || r.IsPowerFault) return Fail("ErrSupplyFault");

            double vDev = DeviationPct(r.VoltageRms, SetVoltage);
            double fDev = DeviationPct(r.Frequency, SetFrequencyHz);
            UpdateTelemetry(r.VoltageRms, r.Frequency, vDev, fDev);

            if (vDev > _voltageTolerancePct) return Fail("ErrSupplyVoltageTolerance");
            return new SupplyCheckResult(true);
        }

        if (ActiveDevice == SupplyDeviceKind.DcPowerSupply)
        {
            PowerSupplyReading? reading;
            try
            {
                reading = await _psu!.ReadAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                reading = null;
            }

            if (!reading.HasValue) return Fail("ErrSupplyRead");
            var r = reading.Value;
            if (!r.IsOutputOn) return Fail("ErrSupplyDropped");
            if (r.IsFault || r.IsOverVoltage || r.IsOverCurrent || r.IsOverTemperature)
                return Fail("ErrSupplyFault");

            double vDev = DeviationPct(r.OutputVoltage, SetVoltage);
            UpdateTelemetry(r.OutputVoltage, null, vDev, null);

            if (vDev > _voltageTolerancePct) return Fail("ErrSupplyVoltageTolerance");
            return new SupplyCheckResult(true);
        }

        return new SupplyCheckResult(true);
    }

    private SupplyCheckResult Fail(string errorKey)
    {
        WithinTolerance = false;
        return new SupplyCheckResult(false, errorKey);
    }

    private void UpdateTelemetry(double voltage, double? frequency, double vDev, double? fDev)
    {
        MeasuredVoltage = voltage;
        MeasuredFrequencyHz = frequency;
        MaxVoltageDeviationPct = Math.Max(MaxVoltageDeviationPct ?? 0, vDev);
        if (fDev.HasValue)
            MaxFrequencyDeviationPct = Math.Max(MaxFrequencyDeviationPct ?? 0, fDev.Value);
        WithinTolerance = WithinTolerance != false;
    }

    private static double DeviationPct(double measured, double setpoint)
    {
        if (!double.IsFinite(measured) || !double.IsFinite(setpoint) || Math.Abs(setpoint) < 1e-9) return 0;
        return Math.Abs(measured - setpoint) / Math.Abs(setpoint) * 100.0;
    }

    private static double NormalizeTolerance(double value)
        => double.IsFinite(value) && value >= 0 ? value : 1.0;

    /// <summary>
    /// 关断两台程控电源输出并回读确认。
    /// 两台电源各走独立串口，并行关断/回读可以把停机等待从「两轮串口往返」压到「一轮」，
    /// 缩短暂停监控、切页和退出时的等待。
    /// </summary>
    public async Task<bool> EnsureAllOffAsync(CancellationToken ct = default)
    {
        bool[] results = await Task.WhenAll(TurnOffAcAsync(ct), TurnOffPsuAsync(ct)).ConfigureAwait(false);
        return results[0] && results[1];
    }

    private async Task<bool> TurnOffAcAsync(CancellationToken ct)
    {
        if (_acSource == null || !_acSource.IsConnected) return true;
        try
        {
            bool ok = await _acSource.SetOutputAsync(false, ct).ConfigureAwait(false);
            var r = await _acSource.ReadAsync(ct).ConfigureAwait(false);
            return ok && r.HasValue && !r.Value.IsOutputOn;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> TurnOffPsuAsync(CancellationToken ct)
    {
        if (_psu == null || !_psu.IsConnected) return true;
        try
        {
            bool ok = await _psu.SetOutputAsync(false, ct).ConfigureAwait(false);
            var r = await _psu.ReadAsync(ct).ConfigureAwait(false);
            return ok && r.HasValue && !r.Value.IsOutputOn;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 测试结束 / 中止 / 停机时切断供电：关程控电源输出并回读确认。
    /// 返回 false 表示至少一路未确认断开，调用方应按「输出状态未知」处理。
    /// </summary>
    public Task<bool> TurnOffAsync(CancellationToken ct = default) => EnsureAllOffAsync(ct);

    /// <summary>本次测试实际采用的供电方案（与界面显示、报告记录同源）。</summary>
    public SupplyPlan ActivePlan => _plan;

    /// <summary>把本次供电设定与闭环监控结果冻结成快照。</summary>
    public SupplySnapshot BuildSnapshot()
    {
        return new SupplySnapshot
        {
            Mode = "Programmable",
            SupplyType = _plan.SupplyType.ToString(),
            Device = DeviceName,
            SetVoltage = SetVoltage,
            SetFrequencyHz = SetFrequencyHz,
            MeasuredVoltage = MeasuredVoltage,
            MeasuredFrequencyHz = MeasuredFrequencyHz,
            MaxVoltageDeviationPct = MaxVoltageDeviationPct,
            MaxFrequencyDeviationPct = MaxFrequencyDeviationPct,
            WithinTolerance = WithinTolerance,
            BatterySubstitute = _plan.IsBatterySubstitute,
            SerialNumber = SerialNumber
        };
    }
}
