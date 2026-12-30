namespace OnlineTestSystem.Core.Models;

/// <summary>一次测试运行的索引与摘要。原始采样明细保存在压缩归档中，数据库保存索引与摘要。</summary>
public class TestRun
{
    public string RecId { get; set; } = string.Empty;
    public string Sn { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public int LineNum { get; set; }
    public string TestValue { get; set; } = string.Empty;
    public string Standard { get; set; } = string.Empty;
    public string OperatorUserName { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
    public long DurationMs { get; set; }
    public int StepCount { get; set; }
    public int SampleCount { get; set; }
    public int AbnormalSampleCount { get; set; }
    public bool StabilityTimedOut { get; set; }
    public string ArchivePath { get; set; } = string.Empty;
    public string ArchiveSha256 { get; set; } = string.Empty;
    public long ArchiveBytes { get; set; }
    public string SummaryJson { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>单个步骤的执行摘要：耗时、稳定判断模式与耗时、异常样本数。</summary>
public class TestStepRecord
{
    public long Id { get; set; }
    public string RunRecId { get; set; } = string.Empty;
    public string Step { get; set; } = string.Empty;
    public int StepOrder { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
    public long DurationMs { get; set; }
    public string StabilityMode { get; set; } = string.Empty;
    public long StabilityElapsedMs { get; set; }
    public bool StabilityStable { get; set; }
    public bool StabilityTimedOut { get; set; }
    public int SampleCount { get; set; }
    public int AbnormalSampleCount { get; set; }
    public string SummaryJson { get; set; } = string.Empty;
}

/// <summary>原始采样点：稳定等待与正式采样全过程。</summary>
public class TestSample
{
    public long Id { get; set; }
    public string RunRecId { get; set; } = string.Empty;
    public string Step { get; set; } = string.Empty;
    public int Sequence { get; set; }
    public string Stage { get; set; } = "Formal";
    public long ElapsedMs { get; set; }
    public double? VoltageV { get; set; }
    public double? CurrentA { get; set; }
    public double? PowerW { get; set; }
    public double? FrequencyHz { get; set; }
    public double? RawPressureKpa { get; set; }
    public double? VacuumKpa { get; set; }
    public double? FlowLps { get; set; }
    public double? InletPowerW { get; set; }
    public double? InletEfficiencyPct { get; set; }
    public double? AmbientTempC { get; set; }
    public double? AmbientHumidityRh { get; set; }
    public double? AmbientPressureKpa { get; set; }
    public string Quality { get; set; } = "Ok";
    public string QualityReason { get; set; } = string.Empty;
    public bool Discarded { get; set; }
    public string DiscardReason { get; set; } = string.Empty;

    // ── 数据质量处理层产出（v3.9）：原始值保留在上方原始列，这里保存处理后值 ──
    /// <summary>处理后电压（V），保留 3 位小数由界面格式化。</summary>
    public double? ProcessedVoltageV { get; set; }
    public double? ProcessedCurrentA { get; set; }
    public double? ProcessedPowerW { get; set; }
    public double? ProcessedFrequencyHz { get; set; }
    /// <summary>处理后压力（kPa，未经关阀系数的原始压力）。</summary>
    public double? ProcessedPressureKpa { get; set; }
    /// <summary>处理后真空度（kPa，已应用关阀系数）。</summary>
    public double? ProcessedVacuumKpa { get; set; }
    public double? ProcessedFlowLps { get; set; }
    public double? ProcessedInletEfficiencyPct { get; set; }
    /// <summary>数据质量问题标志（DataQualityIssueFlags 名称，多个用逗号分隔）。</summary>
    public string DataQualityFlags { get; set; } = string.Empty;
    public DateTime SampledAt { get; set; } = DateTime.Now;
}

/// <summary>设备动作与数据质量事件（气缸/孔板/供电动作、超时、异常样本原因）。</summary>
public class TestEvent
{
    public long Id { get; set; }
    public string RunRecId { get; set; } = string.Empty;
    public string Step { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public bool Success { get; set; } = true;
    public DateTime OccurredAt { get; set; } = DateTime.Now;
}

/// <summary>计算参数快照：标定档、环境、补偿前后原始量、公式版本。</summary>
public class TestCalculationSnapshot
{
    public long Id { get; set; }
    public string RunRecId { get; set; } = string.Empty;
    public string CalibrationProfile { get; set; } = string.Empty;
    public string CalibrationVersion { get; set; } = string.Empty;
    public double? ReferenceVoltage { get; set; }
    public double? MeasuredVoltage { get; set; }
    public string FormulaVersion { get; set; } = string.Empty;
    public string EnvironmentJson { get; set; } = string.Empty;
    public string RawSampleJson { get; set; } = string.Empty;
    public string CalibratedResultJson { get; set; } = string.Empty;
    /// <summary>数据质量处理层算法参数、方法与逐信号结果（JSON，随测试记录追溯）。</summary>
    public string DataQualityJson { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>设备快照：供电设备/设定值/标定档/IO 映射等。</summary>
public class TestDeviceSnapshot
{
    public long Id { get; set; }
    public string RunRecId { get; set; } = string.Empty;
    public string SupplyMode { get; set; } = string.Empty;
    public string SupplyDevice { get; set; } = string.Empty;
    public double SetVoltage { get; set; }
    public double SetFrequencyHz { get; set; }
    public double? MeasuredVoltage { get; set; }
    public string SerialNumber { get; set; } = string.Empty;
    public string CalibrationProfile { get; set; } = string.Empty;
    public string IoChannelMapJson { get; set; } = string.Empty;
    public string ExtraJson { get; set; } = string.Empty;
    public DateTime CapturedAt { get; set; } = DateTime.Now;
}

/// <summary>一次测试的完整原始数据包（归档文件内容）。</summary>
public sealed class TestRunData
{
    public TestRun Run { get; set; } = new();
    public List<TestStepRecord> Steps { get; set; } = new();
    public List<TestSample> Samples { get; set; } = new();
    public List<TestEvent> Events { get; set; } = new();
    public TestCalculationSnapshot? Calculation { get; set; }
    public TestDeviceSnapshot? Device { get; set; }
    /// <summary>数据质量处理报告：算法参数、正式方法、逐步骤结果与报警。</summary>
    public DataQualityReport? DataQuality { get; set; }
}

/// <summary>曲线查询结果中的一个点。</summary>
public sealed record TestCurvePoint(
    string Step,
    string Stage,
    int Sequence,
    long ElapsedMs,
    double? VoltageV,
    double? CurrentA,
    double? PowerW,
    double? FrequencyHz,
    double? VacuumKpa,
    double? FlowLps,
    double? InletEfficiencyPct,
    string Quality,
    string QualityReason)
{
    public bool IsAbnormal => !string.Equals(Quality, "Ok", StringComparison.OrdinalIgnoreCase);
}

/// <summary>两个步骤的稳定性/耗时对比。</summary>
public sealed record TestStepComparison(
    string Step,
    long? DurationMsA,
    long? DurationMsB,
    long? StabilityElapsedMsA,
    long? StabilityElapsedMsB,
    string StabilityModeA,
    string StabilityModeB,
    int AbnormalSamplesA,
    int AbnormalSamplesB);

/// <summary>两次测试曲线对比结果。</summary>
public sealed record TestRunComparison(
    string RecIdA,
    string RecIdB,
    string ResultA,
    string ResultB,
    string SnA,
    string SnB,
    int SampleCountA,
    int SampleCountB,
    int AbnormalSamplesA,
    int AbnormalSamplesB,
    double? MeanVoltageA,
    double? MeanVoltageB,
    double? MeanPowerA,
    double? MeanPowerB,
    double? MeanVacuumA,
    double? MeanVacuumB,
    double? MaxVoltageDeltaV,
    double? MaxPowerDeltaW,
    double? MaxVacuumDeltaKpa,
    IReadOnlyList<TestStepComparison> Steps);
