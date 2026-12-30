namespace OnlineTestSystem.Core.Models;

public readonly record struct ElectricReading(double Voltage, double Current, double Power, double Frequency);

/// <summary>数控型直流电源的通讯模式：Modbus RTU（寄存器）或 SCPI（文本指令）。</summary>
public enum PowerSupplyProtocol
{
    ModbusRtu = 0,
    Scpi = 1
}

/// <summary>
/// 产品供电类型（随配方保存）：交流供电对应映射中的 AcPower 通道，直流供电对应 DcPower 通道。
/// 两路输出软件互锁，任何时刻只允许接通其中一路。
/// </summary>
public enum PowerSupplyType
{
    Ac = 0,
    Dc = 1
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

/// <param name="Source">数据来源：Sensor / Default / Mock。随测试记录冻结，详情据此判断是否为实测值。</param>
public readonly record struct EnvironmentReading(
    double Temperature,
    double Humidity,
    double AtmosphericPressure,
    string Source = "Sensor",
    EnvironmentDataQuality Quality = EnvironmentDataQuality.Measured,
    string FallbackFields = "");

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
    InHg = 1156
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

public sealed record TestSnapshot
{
    public TestPhase Phase { get; init; } = TestPhase.Idle;
    public string StepMessage { get; init; } = "Waiting Test ……";
    public int ElapsedSeconds { get; init; }
    public DateTimeOffset? LiveElectricUpdatedAt { get; init; }
    public bool? IsLiveElectricAvailable { get; init; }
    /// <summary>
    /// 硬件输出是否已确认回到安全状态。测试或关机清理失败时为 false，
    /// 宿主必须保持重试锁存并提示现场人员，不能把它当作普通 NG。
    /// </summary>
    public bool? OutputsSafe { get; init; }

    /// <summary>当前测试步骤序号（1-based，0 表示未进入步骤）。</summary>
    public int StepIndex { get; init; }
    /// <summary>本次测试启用的总步骤数。</summary>
    public int TotalSteps { get; init; }
    /// <summary>当前步骤内的进度 0~1（稳定等待阶段）。</summary>
    public double StepProgress { get; init; }
    /// <summary>当前步骤稳定等待的剩余秒数。</summary>
    public int StepRemainingSeconds { get; init; }
    public bool IsWaitingPowerOff { get; init; }
    public ElectricReading LiveElectric { get; init; }
    public EnvironmentReading Environment { get; init; } = new(20.0, 60.0, 101.3);

    public MeasuredField OpenFlow { get; init; } = MeasuredField.Empty;
    public MeasuredField OpenPower { get; init; } = MeasuredField.Empty;
    public MeasuredField OpenCurrent { get; init; } = MeasuredField.Empty;
    public MeasuredField InletPower { get; init; } = MeasuredField.Empty;
    public MeasuredField InletEfficiency { get; init; } = MeasuredField.Empty;
    public MeasuredField MaxVacuum { get; init; } = MeasuredField.Empty;

    public JudgementStatus OverallStatus { get; init; } = JudgementStatus.NotTested;

    /// <summary>
    /// 本次测试所有步骤的逐项判定结果（含 OK 项）。总判定由这里聚合，
    /// 界面据此列出「哪一步哪一项超差」。
    /// </summary>
    public IReadOnlyList<StepJudgement> StepJudgements { get; init; } = Array.Empty<StepJudgement>();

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
}
