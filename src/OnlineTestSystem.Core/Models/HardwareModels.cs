namespace OnlineTestSystem.Core.Models;

public readonly record struct ElectricReading(double Voltage, double Current, double Power, double Frequency);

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
    public string OverallDisplay => OverallStatus switch
    {
        JudgementStatus.Ok => "OK",
        JudgementStatus.Ng => "NG",
        _ => "—"
    };
}
