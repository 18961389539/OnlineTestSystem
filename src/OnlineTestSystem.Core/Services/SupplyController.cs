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
/// 测试供电控制（沿用旧版 AirPerformanceTestSystem 的电压处理逻辑）：
/// <list type="bullet">
/// <item>交流供电：HEC-1110（PA63000 协议）变频电源按全局试验电压、配方频率与配方限流程控输出，再经交流供电继电器送到产品；</item>
/// <item>直流供电：PSU 设定值 = 全局试验电压 + DCVCompensation（按 DCVDecimalPlaces 截断），
/// 并按配方限流下发电流上限后开输出，上电后的 &lt;1V 与电压偏差检查由引擎按旧版口径执行。</item>
/// </list>
/// </summary>
public sealed class SupplyController
{
    /// <summary>交流变频电源的安全限流上限（A）；保留常量兼容旧调用方。</summary>
    public const double AcSafeCurrentLimitA = SupplyTypeRules.AcCurrentLimitA;
    /// <summary>数控直流电源的安全限流上限（A）；保留常量兼容旧调用方。</summary>
    public const double DcSafeCurrentLimitA = SupplyTypeRules.DcCurrentLimitA;

    private readonly IPowerSupply? _psu;
    private readonly IAcPowerSource? _acSource;
    private readonly AppRuntimeSettings _settings;
    private readonly ISupplyPlanResolver _resolver;

    private SupplyPlan _plan = new();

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

    /// <summary>上电后的稳定等待；旧版由引擎统一等待 2 秒，这里保留属性兼容测试调用。</summary>
    public TimeSpan StabilizeDelay { get; set; } = TimeSpan.Zero;

    public SupplyDeviceKind? ActiveDevice { get; private set; }
    public PowerSupplyType ActiveType { get; private set; } = PowerSupplyType.Ac;

    /// <summary>试验电压（目标值，V）；对应旧版 VoltSpec。</summary>
    public double SetVoltage { get; private set; }

    /// <summary>直流电源实际下发的设定电压（试验电压 + 静态补偿，按小数位截断）。</summary>
    public double DcOutputSetpoint { get; private set; }

    public double SetFrequencyHz { get; private set; }
    /// <summary>本次下发的程控电源限流（A），来自配方（默认设备最大电流）。</summary>
    public double SetCurrentLimitA { get; private set; }
    public double? MeasuredVoltage { get; private set; }
    public double? MeasuredFrequencyHz { get; private set; }
    public double? MaxVoltageDeviationPct { get; private set; }
    public double? MaxFrequencyDeviationPct { get; private set; }
    public bool? WithinTolerance { get; private set; }
    public string SerialNumber { get; private set; } = string.Empty;

    public string DeviceName => ActiveDevice switch
    {
        SupplyDeviceKind.AcPowerSource => "HEC-1110",
        SupplyDeviceKind.DcPowerSupply => "PSU",
        _ => _plan.Mode == SupplyMode.Relay ? "Relay" : string.Empty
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
        SetCurrentLimitA = 0;
        ActiveDevice = null;
        DcOutputSetpoint = 0;
    }

    private bool PsuAvailable => _psu != null && _psu.IsConnected && _settings.EnablePowerSupply;
    private bool AcAvailable => _acSource != null && _acSource.IsConnected && _settings.EnableAcPowerSource;

    /// <summary>
    /// 工位硬件可用性（启用开关来自运行设置，在线状态来自电源实例）。
    /// </summary>
    public HardwareAvailability Availability => new(
        SupplyPlanResolver.BenchModeOf(_settings),
        _settings.EnableAcPowerSource,
        _acSource?.IsConnected ?? false,
        _settings.EnablePowerSupply,
        _psu?.IsConnected ?? false);

    /// <summary>按当前配方与全局试验电压解析供电方案（全系统统一入口）。</summary>
    public SupplyPlan ResolvePlan(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return _resolver.ResolveSupplyPlan(model, Availability, _settings.TestVoltage);
    }

    /// <summary>
    /// 按供电类型解析本次应使用的程控设备。
    /// 交流需要 HEC-1110 已启用且在线；直流需要 PSU 已启用且在线。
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
    /// 按配方启动供电：交流由 HEC-1110 下发频率/电压/限流并开输出；直流按
    /// 「试验电压 + DCVCompensation」下发 PSU 电压/限流并开输出。
    /// </summary>
    public Task<SupplyCheckResult> StartAsync(
        VacuumModelSetting model,
        CancellationToken ct = default)
        => StartAsync(model, ResolvePlan(model), ct);

    public async Task<SupplyCheckResult> StartAsync(
        VacuumModelSetting model,
        SupplyPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(plan);

        _plan = plan;
        ActiveType = plan.SupplyType;
        SetVoltage = plan.TestVoltage;
        SetFrequencyHz = plan.RatedFrequencyHz;
        SetCurrentLimitA = plan.CurrentLimitA;
        MeasuredVoltage = null;
        MeasuredFrequencyHz = null;
        MaxVoltageDeviationPct = null;
        MaxFrequencyDeviationPct = null;
        WithinTolerance = null;

        if (!plan.IsAvailable)
            return new SupplyCheckResult(false, plan.ReasonCode == SupplyPlanReasonCodes.None
                ? "ErrSupplyNotReady"
                : plan.ReasonCode);

        // 先确保两台程控电源输出全部断开（先断后合），再按供电类型动作。
        if (!await EnsureAllOffAsync(ct))
            return new SupplyCheckResult(false, "ErrSupplyInterlock");

        if (plan.SupplyType == PowerSupplyType.Ac)
        {
            if (!AcAvailable || _acSource == null)
            {
                ActiveDevice = null;
                return new SupplyCheckResult(false, SupplyPlanReasonCodes.AcSourceOffline);
            }

            ActiveDevice = SupplyDeviceKind.AcPowerSource;
            // 过流/故障标志自锁：开输出前先 CLEAR，避免带故障输出被折叠到低电压。
            if (!await _acSource.ClearFaultAsync(ct))
                return new SupplyCheckResult(false, "ErrSupplyFault");
            if (!await _acSource.SetFrequencyAsync(plan.RatedFrequencyHz, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            if (!await _acSource.SetVoltageAsync(plan.TestVoltage, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            if (!await _acSource.SetMaxCurrentAsync(plan.CurrentLimitA, ct))
                return new SupplyCheckResult(false, "ErrSupplySetpoint");
            if (!await _acSource.SetOutputAsync(true, ct))
                return new SupplyCheckResult(false, "ErrSupplyOutputOn");
            return new SupplyCheckResult(true);
        }

        if (!PsuAvailable || _psu == null)
        {
            ActiveDevice = null;
            return new SupplyCheckResult(false, SupplyPlanReasonCodes.DcSupplyOffline);
        }

        ActiveDevice = SupplyDeviceKind.DcPowerSupply;
        DcOutputSetpoint = ComputeDcOutputVoltage(plan.TestVoltage, _settings);
        if (!await _psu.SetVoltageAsync(DcOutputSetpoint, ct))
            return new SupplyCheckResult(false, "ErrSupplySetpoint");
        if (!await _psu.SetCurrentAsync(plan.CurrentLimitA, ct))
            return new SupplyCheckResult(false, "ErrSupplySetpoint");
        if (!await _psu.SetOutputAsync(true, ct))
            return new SupplyCheckResult(false, "ErrSupplyOutputOn");
        return new SupplyCheckResult(true);
    }

    /// <summary>
    /// 旧版直流设定电压口径：试验电压 + DCVCompensation，按 DCVDecimalPlaces 截断
    /// （对应旧程序 (ushort)(fV * 10^小数位) 的截断行为）。
    /// </summary>
    public static double ComputeDcOutputVoltage(double testVoltage, AppRuntimeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int places = Math.Clamp(settings.DcVoltageDecimalPlaces, 0, 6);
        decimal raw = (decimal)(testVoltage + settings.DcVoltageCompensation);
        decimal factor = (decimal)Math.Pow(10, places);
        return (double)(Math.Truncate(raw * factor) / factor);
    }

    /// <summary>
    /// 记录一次电表实测电压；仅用于快照/报告追溯，不作为失败判定依据（旧版口径）。
    /// </summary>
    public void RecordMeterVoltage(double voltage)
    {
        if (!double.IsFinite(voltage)) return;
        MeasuredVoltage = voltage;
        if (Math.Abs(SetVoltage) > 1e-9)
        {
            double deviation = Math.Abs(voltage - SetVoltage) / Math.Abs(SetVoltage) * 100.0;
            MaxVoltageDeviationPct = Math.Max(MaxVoltageDeviationPct ?? 0, deviation);
        }
    }

    /// <summary>
    /// 读回当前供电设备状态并计算偏差（保留给诊断/兼容调用；测试流程不再用它中止测试）。
    /// </summary>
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
            RecordMeterVoltage(r.VoltageRms);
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
            RecordMeterVoltage(r.OutputVoltage);
            return new SupplyCheckResult(true);
        }

        return new SupplyCheckResult(true);
    }

    private SupplyCheckResult Fail(string errorKey)
    {
        WithinTolerance = false;
        return new SupplyCheckResult(false, errorKey);
    }

    /// <summary>
    /// 关断两台程控电源输出并回读确认；IO 供电继电器由引擎一并断开。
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
    /// </summary>
    public Task<bool> TurnOffAsync(CancellationToken ct = default) => EnsureAllOffAsync(ct);

    /// <summary>本次测试实际采用的供电方案（与界面显示、报告记录同源）。</summary>
    public SupplyPlan ActivePlan => _plan;

    /// <summary>把本次供电设定与电压读数冻结成快照。</summary>
    public SupplySnapshot BuildSnapshot()
    {
        return new SupplySnapshot
        {
            Mode = _plan.Mode.ToString(),
            SupplyType = _plan.SupplyType.ToString(),
            Device = DeviceName,
            SetVoltage = SetVoltage,
            SetFrequencyHz = SetFrequencyHz,
            SetCurrentLimitA = SetCurrentLimitA,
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
