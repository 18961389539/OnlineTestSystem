using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>实际承担产品供电的设备类型。</summary>
public enum SupplyDeviceKind
{
    Relay = 0,
    AcPowerSource = 1,
    DcPowerSupply = 2
}

public sealed record SupplyCheckResult(bool Ok, string? ErrorKey = null);

/// <summary>
/// 测试供电控制：按配方的供电类型（交流/直流）与供电方式（自动/强制程控/强制继电器）
/// 选择 PA63000 变频电源、数控直流电源或 IO 继电器，负责互锁、设定值下发、
/// 输出开关、闭环回读与容差监控。
/// <para>
/// 国标 / 欧标 / 美标对试验电源的要求一致：额定电压、额定频率、全程保持窄容差。
/// 因此设定值与容差全部来自配方，而不是写死在控制器里。
/// </para>
/// </summary>
public sealed class SupplyController
{
    private readonly IIOController _io;
    private readonly IPowerSupply? _psu;
    private readonly IAcPowerSource? _acSource;
    private readonly IoChannelMapping _map;
    private readonly AppRuntimeSettings _settings;

    private VacuumModelSetting _model = new();
    private double _voltageTolerancePct = 1.0;
    private double _frequencyTolerancePct = 1.0;

    public SupplyController(
        IIOController io,
        IPowerSupply? psu,
        IAcPowerSource? acSource,
        IoChannelMapping map,
        AppRuntimeSettings settings)
    {
        _io = io;
        _psu = psu;
        _acSource = acSource;
        _map = map;
        _settings = settings;
    }

    /// <summary>程控上电后的稳定等待；测试可调小。</summary>
    public TimeSpan StabilizeDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    public SupplyDeviceKind ActiveDevice { get; private set; } = SupplyDeviceKind.Relay;
    public PowerSupplyType ActiveType { get; private set; } = PowerSupplyType.Ac;
    public double SetVoltage { get; private set; }
    public double SetFrequencyHz { get; private set; }
    public double SetCurrentLimitA { get; private set; }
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
        _ => "IO"
    };

    public bool IsProgrammable => ActiveDevice is SupplyDeviceKind.AcPowerSource or SupplyDeviceKind.DcPowerSupply;

    /// <summary>每次测试开始前清空上一台的遥测数据。</summary>
    public void ResetTelemetry()
    {
        MeasuredVoltage = null;
        MeasuredFrequencyHz = null;
        MaxVoltageDeviationPct = null;
        MaxFrequencyDeviationPct = null;
        WithinTolerance = null;
        SerialNumber = string.Empty;
        ActiveDevice = SupplyDeviceKind.Relay;
    }

    private bool PsuAvailable => _psu != null && _psu.IsConnected && _settings.EnablePowerSupply;
    private bool AcAvailable => _acSource != null && _acSource.IsConnected && _settings.EnableAcPowerSource;

    /// <summary>
    /// 直流机型走程控直流电源时，产品端电压就是电源设定值，不能再套用旧工位的串联 ×2 换算；
    /// 走继电器或未接入电源时保持历史口径。
    /// </summary>
    public bool UsesProgrammableDc(VacuumModelSetting model)
        => model.EffectivePowerSupplyType == PowerSupplyType.Dc
           && TryResolveDevice(model.EffectivePowerSupplyType, model.SupplyMode, out var device)
           && device == SupplyDeviceKind.DcPowerSupply;

    /// <summary>本次测试是否会由程控电源供电（决定是否需要手动请求启动，而不是靠电流触发）。</summary>
    public bool IsProgrammableMode(VacuumModelSetting model)
        => TryResolveDevice(model.EffectivePowerSupplyType, model.SupplyMode, out var device)
           && device is SupplyDeviceKind.AcPowerSource or SupplyDeviceKind.DcPowerSupply;

    /// <summary>
    /// 按供电方式解析本次应使用的供电设备。
    /// 返回 false 表示配方强制程控供电但对应电源未启用/未连接，调用方必须中止测试而不是静默回退。
    /// </summary>
    public bool TryResolveDevice(PowerSupplyType type, SupplyMode mode, out SupplyDeviceKind device)
    {
        bool wantPsu = type == PowerSupplyType.Dc;
        bool available = wantPsu ? PsuAvailable : AcAvailable;

        if (mode == SupplyMode.Relay)
        {
            device = SupplyDeviceKind.Relay;
            return true;
        }

        if (available)
        {
            device = wantPsu ? SupplyDeviceKind.DcPowerSupply : SupplyDeviceKind.AcPowerSource;
            return true;
        }

        if (mode == SupplyMode.Programmable)
        {
            device = wantPsu ? SupplyDeviceKind.DcPowerSupply : SupplyDeviceKind.AcPowerSource;
            return false;
        }

        device = SupplyDeviceKind.Relay;
        return true;
    }

    /// <summary>
    /// 按配方启动供电：先互锁断开另一路，再下发设定值、开输出并回读确认容差。
    /// 继电器模式沿用既有 IO 选通逻辑，不产生闭环遥测。
    /// </summary>
    public async Task<SupplyCheckResult> StartAsync(
        VacuumModelSetting model,
        CancellationToken ct = default)
    {
        _model = model;
        _voltageTolerancePct = NormalizeTolerance(model.VoltageTolerancePct);
        _frequencyTolerancePct = NormalizeTolerance(model.FrequencyTolerancePct);

        ActiveType = model.EffectivePowerSupplyType;
        SetVoltage = model.EffectiveTestVoltage;
        SetFrequencyHz = model.RatedFrequencyHz;
        SetCurrentLimitA = model.EffectiveCurrentLimitA;
        MeasuredVoltage = null;
        MeasuredFrequencyHz = null;
        MaxVoltageDeviationPct = null;
        MaxFrequencyDeviationPct = null;
        WithinTolerance = null;

        if (!TryResolveDevice(model.EffectivePowerSupplyType, model.SupplyMode, out var device))
            return new SupplyCheckResult(false, "ErrSupplyNotReady");

        ActiveDevice = device;

        if (device == SupplyDeviceKind.Relay)
        {
            bool ok = await IoSupplyControl.SelectAsync(_io, _map, model.EffectivePowerSupplyType, ct);
            return ok ? new SupplyCheckResult(true) : new SupplyCheckResult(false, "ErrSupplySelect");
        }

        // 程控供电：先确保两台电源与 IO 两路供电全部断开（先断后合），再设定并上电
        if (!await EnsureAllOffAsync(ct))
            return new SupplyCheckResult(false, "ErrSupplyInterlock");

        if (device == SupplyDeviceKind.AcPowerSource)
        {
            if (!await ApplyAcSetpointsAsync(SetVoltage, model.RatedFrequencyHz, model.EffectiveCurrentLimitA, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            SerialNumber = await TryReadSerialNumberAsync(ct);
            if (!await _acSource!.SetOutputAsync(true, ct))
                return new SupplyCheckResult(false, "ErrSupplyOutputOn");
        }
        else
        {
            if (!await ApplyDcSetpointsAsync(SetVoltage, model.EffectiveCurrentLimitA, ct))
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

    /// <summary>
    /// 读取当前供电设备并校验输出状态、故障位与电压/频率偏差。
    /// 继电器模式没有回读能力，直接返回 OK。
    /// </summary>
    public async Task<SupplyCheckResult> CheckToleranceAsync(CancellationToken ct = default)
    {
        if (!IsProgrammable) return new SupplyCheckResult(true);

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
            if (fDev > _frequencyTolerancePct) return Fail("ErrSupplyFrequencyTolerance");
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

    /// <summary>关断所有可能存在的供电输出（两台程控电源 + IO 两路继电器）并回读确认。</summary>
    public async Task<bool> EnsureAllOffAsync(CancellationToken ct = default)
    {
        bool ok = await IoSupplyControl.TurnOffBothAsync(_io, _map, ct);

        if (_acSource != null && _acSource.IsConnected)
        {
            try
            {
                ok &= await _acSource.SetOutputAsync(false, ct);
                var r = await _acSource.ReadAsync(ct);
                ok &= r.HasValue && !r.Value.IsOutputOn;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                ok = false;
            }
        }

        if (_psu != null && _psu.IsConnected)
        {
            try
            {
                ok &= await _psu.SetOutputAsync(false, ct);
                var r = await _psu.ReadAsync(ct);
                ok &= r.HasValue && !r.Value.IsOutputOn;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                ok = false;
            }
        }

        return ok;
    }

    /// <summary>
    /// 测试结束 / 中止 / 停机时切断供电：先关程控电源输出并回读确认，再断 IO 两路供电。
    /// 返回 false 表示至少一路未确认断开，调用方应按「输出状态未知」处理。
    /// </summary>
    public async Task<bool> TurnOffAsync(CancellationToken ct = default)
    {
        bool ok = true;

        if (_acSource != null && _acSource.IsConnected)
        {
            try
            {
                ok &= await _acSource.SetOutputAsync(false, ct);
                var r = await _acSource.ReadAsync(ct);
                ok &= r.HasValue && !r.Value.IsOutputOn;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                ok = false;
            }
        }

        if (_psu != null && _psu.IsConnected)
        {
            try
            {
                ok &= await _psu.SetOutputAsync(false, ct);
                var r = await _psu.ReadAsync(ct);
                ok &= r.HasValue && !r.Value.IsOutputOn;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                ok = false;
            }
        }

        ok &= await IoSupplyControl.TurnOffBothAsync(_io, _map, ct);
        return ok;
    }

    /// <summary>把本次供电设定与闭环监控结果冻结成快照。</summary>
    public SupplySnapshot BuildSnapshot()
    {
        bool programmable = ActiveDevice is SupplyDeviceKind.AcPowerSource or SupplyDeviceKind.DcPowerSupply;
        return new SupplySnapshot
        {
            Mode = programmable ? "Programmable" : "Relay",
            Device = DeviceName,
            SetVoltage = SetVoltage,
            SetFrequencyHz = SetFrequencyHz,
            SetCurrentLimitA = SetCurrentLimitA,
            MeasuredVoltage = MeasuredVoltage,
            MeasuredFrequencyHz = MeasuredFrequencyHz,
            MaxVoltageDeviationPct = MaxVoltageDeviationPct,
            MaxFrequencyDeviationPct = MaxFrequencyDeviationPct,
            WithinTolerance = programmable ? WithinTolerance : null,
            BatterySubstitute = _model.IsBatteryProduct && ActiveDevice == SupplyDeviceKind.DcPowerSupply,
            SerialNumber = SerialNumber
        };
    }
}
