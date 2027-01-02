namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试有效性（第二维）：与「测量判定 OK/NG」相互独立。
/// NG 产品的测试本身可以是有效的；反之测出 OK 也可能因为模拟、条码取消或输出异常而无效/待复核。
/// </summary>
public enum TestValidity
{
    /// <summary>有效</summary>
    Valid = 0,
    /// <summary>无效</summary>
    Invalid = 1,
    /// <summary>待复核</summary>
    PendingReview = 2
}

/// <summary>数据保存状态（第三维）：待保存、已保存、保存失败。</summary>
public enum DataSaveStatus
{
    /// <summary>待保存</summary>
    Pending = 0,
    /// <summary>已保存</summary>
    Saved = 1,
    /// <summary>保存失败</summary>
    Failed = 2
}

/// <summary>
/// 产品放行结果（第四维）：禁止放行、允许放行、待人工处理。
/// 只有 <see cref="Allowed"/> 才允许点亮绿灯、置位 PLC 放行信号、上传 MES 合格结果。
/// </summary>
public enum ReleaseDecision
{
    /// <summary>禁止放行</summary>
    Forbidden = 0,
    /// <summary>允许放行</summary>
    Allowed = 1,
    /// <summary>待人工处理</summary>
    ManualReview = 2
}

public static class ReleaseDecisionExtensions
{
    public static bool IsReleaseAllowed(this ReleaseDecision decision)
        => decision == ReleaseDecision.Allowed;
}

/// <summary>参与放行判定的设备状态。</summary>
public enum ReleaseDeviceStatus
{
    /// <summary>正常</summary>
    Normal = 0,
    /// <summary>输出未知（例如测试结束输出关闭失败、放行继电器写入失败）</summary>
    OutputUnknown = 1,
    /// <summary>设备故障/离线</summary>
    Fault = 2
}

/// <summary>
/// 统一放行策略的输入快照：四个独立维度 + 门禁事实（模拟、条码确认、标定有效期）。
/// </summary>
public sealed record TestOutcome
{
    /// <summary>测量判定：Ok / Ng / NotTested（未判定）。</summary>
    public JudgementStatus Measurement { get; init; } = JudgementStatus.NotTested;

    /// <summary>测试有效性：有效 / 无效 / 待复核。</summary>
    public TestValidity Validity { get; init; } = TestValidity.PendingReview;

    /// <summary>数据保存：待保存 / 已保存 / 保存失败。</summary>
    public DataSaveStatus SaveStatus { get; init; } = DataSaveStatus.Pending;

    /// <summary>设备状态：正常 / 输出未知 / 故障。</summary>
    public ReleaseDeviceStatus DeviceStatus { get; init; } = ReleaseDeviceStatus.Normal;

    /// <summary>是否模拟测试（Mock 硬件 / 培训演练 / 仿真数据）。</summary>
    public bool IsSimulation { get; init; }

    /// <summary>条码是否已确认（不启用条码时为 true）。</summary>
    public bool BarcodeConfirmed { get; init; } = true;

    /// <summary>是否发生过条码取消（优先级高于其他状态，永远禁止正式放行）。</summary>
    public bool BarcodeCancelled { get; init; }

    /// <summary>本次使用的标定档是否已过期（ValidUntil 早于今天）。</summary>
    public bool CalibrationExpired { get; init; }

    /// <summary>现场是否配置了「允许使用过期标定」（默认 false：过期即禁止放行）。</summary>
    public bool AllowExpiredCalibration { get; init; }
}

/// <summary>放行决策及原因码，供界面解释「为什么允许/禁止放行」。</summary>
public sealed record ReleaseEvaluation(ReleaseDecision Decision, string ReasonCode);

/// <summary>放行禁止/允许原因码（策略层与 UI 共用，UI 按码做本地化）。</summary>
public static class ReleaseReasonCodes
{
    public const string Allowed = "ReleaseAllowed";
    public const string MeasurementNg = "MeasurementNg";
    public const string MeasurementNotJudged = "MeasurementNotJudged";
    public const string DeviceNotNormal = "DeviceNotNormal";
    public const string SimulationTest = "SimulationTest";
    public const string BarcodeCancelled = "BarcodeCancelled";
    public const string BarcodeNotConfirmed = "BarcodeNotConfirmed";
    public const string CalibrationExpired = "CalibrationExpired";
    public const string LicenseInvalid = "LicenseInvalid";
    public const string TestInvalid = "TestInvalid";
    public const string ValidityPendingReview = "ValidityPendingReview";
    public const string SaveFailed = "SaveFailed";
    public const string SavePending = "SavePending";
    public const string ReleaseOutputFailed = "ReleaseOutputFailed";
    public const string CustomPolicy = "CustomPolicy";
}

/// <summary>
/// PLC 放行信号端口。由宿主按现场 PLC 协议实现并注入；
/// 只有统一放行策略判定为 <see cref="ReleaseDecision.Allowed"/> 时才会收到 <c>releaseAllowed: true</c>。
/// </summary>
public interface IPlcReleaseSignal
{
    Task<bool> SetReleaseAsync(bool releaseAllowed, CancellationToken ct = default);
}

/// <summary>
/// MES 合格结果上传端口。由宿主注入；
/// 只有统一放行策略判定为 <see cref="ReleaseDecision.Allowed"/> 且记录已保存时才会调用。
/// </summary>
public interface IMesQualifiedUpload
{
    Task UploadQualifiedAsync(TestRecord record, CancellationToken ct = default);
}
