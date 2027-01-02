namespace OnlineTestSystem.Core.Models;

public readonly record struct ElectricReading(double Voltage, double Current, double Power, double Frequency);

/// <summary>
/// 手动测试模式下手动输入的电参数（对应旧版 frmElecInput）：
/// 只输入电压、电流、功率因数，输入功率按 V × I × PF 计算，频率不输入（固定为 0）。
/// </summary>
public readonly record struct ManualElectricInput(double Voltage, double Current, double PowerFactor)
{
    public double Power => Voltage * Current * PowerFactor;
    public ElectricReading ToReading() => new(Voltage, Current, Power, 0);
}

/// <summary>数控型直流电源的通讯模式：Modbus RTU（寄存器）或 SCPI（文本指令）。</summary>
public enum PowerSupplyProtocol
{
    ModbusRtu = 0,
    Scpi = 1
}

/// <summary>
/// 产品供电类型（随配方保存）：交流供电走 PA63000 变频电源，直流供电走数控直流电源。
/// </summary>
public enum PowerSupplyType
{
    Ac = 0,
    Dc = 1
}

/// <summary>
/// 供电类型的产品级口径（唯一出处）。
/// 电池供电产品按直流/满电口径测试，因此无论配方里写的是交流还是直流，
/// 生效的供电类型一律是直流；其余产品沿用配方配置的供电类型。
/// </summary>
public static class SupplyTypeRules
{
    /// <summary>生效供电类型：电池产品强制直流。</summary>
    public static PowerSupplyType EffectiveSupplyType(bool isBatteryProduct, PowerSupplyType configured)
        => isBatteryProduct ? PowerSupplyType.Dc : configured;

    /// <summary>数控直流电源设备最大电流（A）。</summary>
    public const double DcCurrentLimitA = 20;

    /// <summary>HEC-1110（PA63000 协议）变频电源设备最大电流（A）。</summary>
    public const double AcCurrentLimitA = 30;

    /// <summary>按生效供电类型取设备最大电流（A），也是配方未填限流时的默认值。</summary>
    public static double DefaultCurrentLimitA(PowerSupplyType effectiveType)
        => effectiveType == PowerSupplyType.Dc ? DcCurrentLimitA : AcCurrentLimitA;
}

/// <summary>
/// 直流电源一次读取结果。Modbus RTU 模式下状态位来自 1007 寄存器；
/// SCPI 模式下只能读到输出开关与 CV/CC，保护/故障标志保持 false。
/// </summary>
public readonly record struct PowerSupplyReading(
    double OutputVoltage,
    double OutputCurrent,
    bool IsOutputOn,
    bool IsConstantCurrent,
    bool IsConstantVoltage,
    bool IsOverTemperature,
    bool IsOverCurrent,
    bool IsOverVoltage,
    bool IsFault);

/// <summary>
/// PA63000 系列变频电源一次读取结果：测量量（RMS/峰值/功率/功率因数/频率）与输出状态位。
/// 测量量已按手册单位换算：电压 V、电流 A、功率 W/VA、频率 Hz、功率因数 0~1。
/// </summary>
public readonly record struct AcPowerReading(
    double VoltageRms,
    double CurrentRms,
    double VoltagePeak,
    double CurrentPeak,
    double ApparentPower,
    double ActivePower,
    double PowerFactor,
    double Frequency,
    bool IsOutputOn,
    bool IsCurrentOverload,
    bool IsPowerFault,
    bool IsHighRange);

/// <summary>IO 模块通道工作模式（手册 2.5 保持寄存器 0x0096 起，每通道一个寄存器）。</summary>
public enum IoChannelMode
{
    Normal = 0,     // 普通工作模式
    Link = 1,       // 联动模式
    Jog = 2,        // 点动模式（翻转）
    Cycle = 3,      // 开关循环模式
    AutoReset = 4   // 自动复位模式
}

public enum EnvironmentDataQuality
{
    Measured,
    Mock,
    Mixed,
    Default,
    Invalid
}

/// <summary>
/// 环境数据处理策略。现仅保留生产模式（按配方环境要求决定是否允许测试）；
/// 历史持久化值 Strict=0 / Engineering=2 / Simulation=3 均已废弃，读取时统一按生产模式归一化。
/// 保留枚举而不是裸字符串，只为让旧库与旧配置包中的字段可以照常反序列化。
/// </summary>
public enum EnvironmentPolicy
{
    /// <summary>生产：按配方环境要求决定是否允许继续（唯一有效策略）。</summary>
    Production = 1
}

/// <summary>生产模式下配方对环境数据的要求。</summary>
public enum EnvironmentRequirement
{
    /// <summary>允许默认值继续；记录/报告标记使用了默认值。</summary>
    AllowFallback = 0,
    /// <summary>必须由传感器实测且数据有效，不允许任何默认值。</summary>
    RequireMeasured = 1,
    /// <summary>必须由传感器实测，且三项均落在配方允许范围内。</summary>
    RequireInRange = 2
}

/// <summary>
/// 环境数据替代原因码。质量等级回答「数据有多可信」，原因码回答「为什么替代」——
/// 传感器断开与实际环境超限必须能区分，否则现场会把真实超限误判成硬件故障。
/// </summary>
public static class EnvironmentReasonCodes
{
    public const string None = "";
    /// <summary>配方未启用环境仪表（EnvironmentRequirementMode = AllowFallback），或现场没有配置传感器。</summary>
    public const string SensorNotConfigured = "SensorNotConfigured";
    /// <summary>已启用传感器但未连接（掉线/未上电）。</summary>
    public const string SensorDisconnected = "SensorDisconnected";
    /// <summary>通讯超时、CRC 错误或解析失败。</summary>
    public const string SensorReadFailed = "SensorReadFailed";
    /// <summary>传感器返回的数据帧自身标记为无效。</summary>
    public const string SensorInvalid = "SensorInvalid";
    /// <summary>实测值存在但超出配方允许范围（实际环境超限）。</summary>
    public const string OutOfRange = "OutOfRange";
    /// <summary>部分字段有效、部分字段被默认值替代。</summary>
    public const string PartialFallback = "PartialFallback";
    /// <summary>Mock 硬件仿真数据。</summary>
    public const string MockMode = "MockMode";
}

/// <summary>
/// 环境参数允许范围（温度 °C / 湿度 %RH / 大气压 kPa）。
/// 随配方保存并冻结到记录快照，不同测试方法可配置不同范围。
/// </summary>
public readonly record struct EnvironmentRange(
    double TemperatureMinC,
    double TemperatureMaxC,
    double HumidityMinRh,
    double HumidityMaxRh,
    double PressureMinKpa,
    double PressureMaxKpa)
{
    /// <summary>历史默认范围，与改造前硬编码值一致（温度 5~35、湿度 10~80、气压 95~107）。</summary>
    public static EnvironmentRange Default => new(5, 35, 10, 80, 95, 107);

    public bool IsValid
        => double.IsFinite(TemperatureMinC) && double.IsFinite(TemperatureMaxC)
           && double.IsFinite(HumidityMinRh) && double.IsFinite(HumidityMaxRh)
           && double.IsFinite(PressureMinKpa) && double.IsFinite(PressureMaxKpa)
           && TemperatureMinC < TemperatureMaxC
           && HumidityMinRh < HumidityMaxRh
           && PressureMinKpa < PressureMaxKpa;

    public bool Contains(double temperatureC, double humidityRh, double pressureKpa)
        => double.IsFinite(temperatureC) && temperatureC >= TemperatureMinC && temperatureC <= TemperatureMaxC
           && double.IsFinite(humidityRh) && humidityRh >= HumidityMinRh && humidityRh <= HumidityMaxRh
           && double.IsFinite(pressureKpa) && pressureKpa >= PressureMinKpa && pressureKpa <= PressureMaxKpa;
}

/// <param name="Source">数据来源：Sensor / Default / Mixed / Mock。随测试记录冻结，详情据此判断是否为实测值。</param>
/// <param name="RawTemperature">原始测量值（无效或未读数时为 NaN）；用于区分「传感器断开」与「实际超限」。</param>
/// <param name="FallbackReason">替代原因码，见 <see cref="EnvironmentReasonCodes"/>。</param>
/// <param name="SensorId">传感器编号/串口名，随记录冻结便于追溯到具体设备。</param>
/// <param name="SampledAt">本次环境数据的采集时间。</param>
/// <param name="MeetsRequirement">是否满足当前配方的环境要求；null = 未按配方校验。</param>
/// <param name="Policy">实际生效的处理策略（<see cref="EnvironmentPolicy"/> 名称）。</param>
public readonly record struct EnvironmentReading(
    double Temperature,
    double Humidity,
    double AtmosphericPressure,
    string Source = "Sensor",
    EnvironmentDataQuality Quality = EnvironmentDataQuality.Measured,
    string FallbackFields = "",
    double RawTemperature = double.NaN,
    double RawHumidity = double.NaN,
    double RawPressureKpa = double.NaN,
    string FallbackReason = "",
    string SensorId = "",
    DateTimeOffset? SampledAt = null,
    bool? MeetsRequirement = null,
    string Policy = "");

public enum PressureUnit
{
    KPa = 1133,
    Pa = 1130,
    MPa = 1132,
    Bar = 1137,
    Mbar = 1138,
    Psi = 1141,
    KgfCm2 = 1145,
    InH2O = 1147,
    MmH2O = 1150,
    InHg = 1156,
    /// <summary>mmHg@0°C（CONST218A SCPI 单位 id 1158）。</summary>
    MmHg = 1158
}

public enum TestStepItem
{
    OpenTest = 1,
    EtaTest1 = 2,
    EtaTest2 = 3,
    EtaTest3 = 4,
    VacTest = 5
}

public enum TestPhase
{
    Idle,
    WaitingStart,
    StartingStep,
    WaitingStabilize,
    Sampling,
    SwitchingStep,
    /// <summary>步骤判定项 NG 后已停机，等待操作员确认继续剩余步骤或结束判 NG。</summary>
    WaitingNgConfirm,
    Finalizing,
    Completed,
    Failed,
    Unsafe
}

public enum JudgementStatus
{
    NotTested,
    Ok,
    Ng
}

public sealed class MeasuredField
{
    /// <summary>未测量时显示单个破折号；与行首状态符号组合后不再出现"— --"这种双占位。</summary>
    public string DisplayValue { get; init; } = "—";
    public double RawValue { get; init; }
    public JudgementStatus Status { get; init; } = JudgementStatus.NotTested;

    public static MeasuredField Empty => new();

    public static MeasuredField FromValue(double value, JudgementStatus status)
    {
        var rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return new MeasuredField
        {
            RawValue = value,
            DisplayValue = rounded.ToString("0.00"),
            Status = status
        };
    }
}

/// <summary>
/// 单个步骤内某一项指标的判定结果。
/// 自 v3 起每个步骤用自己的限值判定六项指标，界面需要按项展示「哪一步的哪一项超差」，
/// 只靠六行汇总字段无法表达（例如效率 2 的功率超差在汇总里没有落点）。
/// </summary>
public sealed record StepJudgement(
    string Step,
    string ItemKey,
    double Value,
    double Lo,
    double Hi,
    JudgementStatus Status)
{
    public bool IsNg => Status == JudgementStatus.Ng;
}

/// <summary>
/// 单个步骤实际测得的某一项数值（不区分是否参与判定）。
/// 仅测量模式或某步骤把所有判定项都关掉时不会产生 <see cref="StepJudgement"/>，
/// 但测量区仍需要展示实测值，因此单独记录一份「只测不判」的原始结果。
/// </summary>
public sealed record StepMeasurement(
    string Step,
    string ItemKey,
    double Value);

/// <summary>判定项标识，与界面资源键一一对应。</summary>
public static class JudgeItemKeys
{
    public const string Power = "Power";
    public const string Current = "Current";
    public const string Flow = "Flow";
    public const string Vacuum = "Vacuum";
    public const string InletPower = "InletPower";
    public const string InletEfficiency = "InletEfficiency";
}

/// <summary>
/// 单个测试步骤的耗时明细（引擎随快照发布，供主页「耗时明细」实时展示）：
/// 计划时长来自配方，ElapsedMs 为已完成/进行中步骤的实际耗时，稳定模式用于识别自适应提前完成或超时。
/// </summary>
public readonly record struct StepTimingInfo(
    string Step,
    int Order,
    int PlannedSeconds,
    long StartOffsetMs,
    long ElapsedMs,
    bool IsActive,
    bool IsCompleted,
    string StabilityMode,
    bool StabilityTimedOut);

public sealed record TestSnapshot
{
    public TestPhase Phase { get; init; } = TestPhase.Idle;
    public string StepMessage { get; init; } = "Waiting Test ……";
    public int ElapsedSeconds { get; init; }
    /// <summary>本次测试开始以来的毫秒级耗时（测试进行中/完成态用于耗时明细；老快照或测试桩可为 0）。</summary>
    public long ElapsedMilliseconds { get; init; }
    /// <summary>本次测试各步骤的计划与实际耗时明细；未开始测试时为空。</summary>
    public IReadOnlyList<StepTimingInfo> StepTimings { get; init; } = Array.Empty<StepTimingInfo>();
    /// <summary>
    /// 发布该快照时的实时信号版本号。界面据此判断结构快照与高频实时帧的新旧，
    /// 避免较旧的实时帧覆盖较新的结构快照。
    /// </summary>
    public long LiveRevision { get; init; }
    public DateTimeOffset? LiveElectricUpdatedAt { get; init; }
    public bool? IsLiveElectricAvailable { get; init; }
    /// <summary>
    /// 硬件输出是否已确认回到安全状态。测试或关机清理失败时为 false，
    /// 宿主必须保持重试锁存并提示现场人员，不能把它当作普通 NG。
    /// </summary>
    public bool? OutputsSafe { get; init; }

    /// <summary>
    /// 急停输入当前是否处于按下（有效）状态。为 true 时禁止启动新测试；
    /// 输入复位后自动恢复为 false（不自动续测）。
    /// </summary>
    public bool IsEmergencyStopActive { get; init; }

    /// <summary>当前测试步骤序号（1-based，0 表示未进入步骤）。</summary>
    public int StepIndex { get; init; }
    /// <summary>本次测试启用的总步骤数。</summary>
    public int TotalSteps { get; init; }
    /// <summary>当前步骤内的进度 0~1（稳定等待阶段）。</summary>
    public double StepProgress { get; init; }
    /// <summary>当前步骤稳定等待的剩余秒数。</summary>
    public int StepRemainingSeconds { get; init; }
    public bool IsWaitingPowerOff { get; init; }
    /// <summary>NG 停机等待人工确认时：是否还有未执行的步骤可继续（供界面决定「继续剩余步骤」是否可用）。</summary>
    public bool CanContinueAfterNgHold { get; init; }
    /// <summary>最近一步稳定判断模式：FixedWait / AdaptiveStable / AdaptiveTimeoutUnstable。</summary>
    public string StabilityStatus { get; init; } = string.Empty;
    /// <summary>最近一步自适应稳定判断是否超时未稳定。</summary>
    public bool StabilityTimedOut { get; init; }
    /// <summary>最近一次启动被拒绝的明确原因（已本地化）；空串表示未拒绝或已恢复。</summary>
    public string StartBlockReason { get; init; } = string.Empty;
    /// <summary>最近一次启动被拒绝的原因码（见 <c>StartBlockCodes</c>），供日志与测试断言。</summary>
    public string StartBlockReasonCode { get; init; } = string.Empty;
    public ElectricReading LiveElectric { get; init; }
    /// <summary>当前步骤实时风量（按当前配方风量单位，已按本步骤既定口径计算）；未采到压力时为 null。</summary>
    public double? LiveFlow { get; init; }
    /// <summary>当前步骤实时真空度（按当前配方真空度单位，已做密度/电压修正）；未采到压力时为 null。</summary>
    public double? LiveVacuum { get; init; }
    public EnvironmentReading Environment { get; init; } = new(20.0, 60.0, 101.3);

    public MeasuredField OpenFlow { get; init; } = MeasuredField.Empty;
    public MeasuredField OpenPower { get; init; } = MeasuredField.Empty;
    public MeasuredField OpenCurrent { get; init; } = MeasuredField.Empty;
    public MeasuredField InletPower { get; init; } = MeasuredField.Empty;
    public MeasuredField InletEfficiency { get; init; } = MeasuredField.Empty;
    public MeasuredField MaxVacuum { get; init; } = MeasuredField.Empty;

    public JudgementStatus OverallStatus { get; init; } = JudgementStatus.NotTested;

    /// <summary>本次测试终态（v3.8）；默认 NotTested，测试完成后由终态裁决器写入。</summary>
    public TestVerdict TestVerdict { get; init; } = TestVerdict.NotTested;

    /// <summary>终态原因码（见 <see cref="TestVerdictReasonCodes"/>）。</summary>
    public string VerdictReasonCode { get; init; } = string.Empty;

    /// <summary>判定覆盖度统计；未完成判定时仍保留现场状态，便于界面解释。</summary>
    public TestVerdictStatistics? VerdictStatistics { get; init; }

    /// <summary>
    /// 本次测试所有步骤的逐项判定结果（含 OK 项）。总判定由这里聚合，
    /// 界面据此列出「哪一步哪一项超差」。
    /// </summary>
    public IReadOnlyList<StepJudgement> StepJudgements { get; init; } = Array.Empty<StepJudgement>();

    /// <summary>
    /// 本次测试已执行步骤逐项测得的原始数值（含未参与判定的指标）。
    /// 供测量区在「仅测量」模式下展示实测值；参与判定的指标仍以 <see cref="StepJudgements"/> 为准。
    /// </summary>
    public IReadOnlyList<StepMeasurement> StepMeasurements { get; init; } = Array.Empty<StepMeasurement>();

    /// <summary>
    /// 产生当前「吸入功率 / 吸入效率」显示值的效率步骤（Eta1/Eta2/Eta3）。
    /// 三档限值不同，界面必须知道该用哪一档的上下限来对照显示。
    /// </summary>
    public string InletLimitStep { get; init; } = string.Empty;

    public string OverallDisplay => OverallStatus switch
    {
        JudgementStatus.Ok => "OK",
        JudgementStatus.Ng => "NG",
        _ => "—"
    };

    // ── 放行四维状态（与测量显示解耦；ReleaseDecision 只来自 IProductReleasePolicy）──

    /// <summary>测试有效性：有效 / 无效 / 待复核。</summary>
    public TestValidity TestValidity { get; init; } = TestValidity.PendingReview;

    /// <summary>数据保存：待保存 / 已保存 / 保存失败。</summary>
    public DataSaveStatus SaveStatus { get; init; } = DataSaveStatus.Pending;

    /// <summary>设备状态：正常 / 输出未知 / 故障（参与放行判定）。</summary>
    public ReleaseDeviceStatus DeviceStatus { get; init; } = ReleaseDeviceStatus.Normal;

    /// <summary>产品放行：禁止放行 / 允许放行 / 待人工处理。默认禁止放行（fail-closed）。</summary>
    public ReleaseDecision ReleaseDecision { get; init; } = ReleaseDecision.Forbidden;

    /// <summary>放行结论原因码（见 <see cref="ReleaseReasonCodes"/>）。</summary>
    public string ReleaseReasonCode { get; init; } = ReleaseReasonCodes.MeasurementNotJudged;
}

/// <summary>
/// 高频实时信号：电表读数、测试计时、电表可用性与当前步骤实时风量/真空度（电表约 250ms 一拍，
/// 采样阶段随压力读数同步更新）。
/// 与低频结构快照 <see cref="TestSnapshot"/> 分开发布，避免每拍复制整份快照记录，
/// 也避免界面每拍重算与实时量无关的判定、流程和环境状态。
/// <para>Flow / Vacuum 为当前配方显示单位下的值；本拍未读取压力（待机、固定稳定等待）时为 null。</para>
/// </summary>
public readonly record struct LiveSnapshot(
    ElectricReading Electric,
    DateTimeOffset? UpdatedAt,
    int ElapsedSeconds,
    bool? IsAvailable,
    long Revision,
    double? Flow = null,
    double? Vacuum = null);

/// <summary>仪表内压力模块清零（CONST218A: <c>PRESsure:ZERO</c>）的结果分类。</summary>
public enum PressureZeroOutcome
{
    /// <summary>清零指令已执行，且仪表错误队列确认为无错误。</summary>
    Success,
    NotConnected,
    /// <summary>仪表不支持（固件过旧）或表压类型不是表压（如绝压表在大气下清零无意义）。</summary>
    Unsupported,
    /// <summary>仪表报错（错误队列非 0）。</summary>
    DeviceError,
    /// <summary>串口无应答。</summary>
    CommunicationError
}

/// <summary>压力表零点清零结果（见 <see cref="Interfaces.IPressureMeter.ZeroModuleAsync"/>）。</summary>
public sealed record PressureZeroResult(PressureZeroOutcome Outcome, string Message = "")
{
    public bool Succeeded => Outcome == PressureZeroOutcome.Success;

    public static PressureZeroResult Success(string message = "")
        => new(PressureZeroOutcome.Success, message);
}
