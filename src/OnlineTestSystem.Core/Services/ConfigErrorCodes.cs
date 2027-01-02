namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 配置 / 工位异常码的唯一清单。
/// <para>
/// 抛出点只允许引用这里的常量，不允许再写字面量：界面侧
/// <c>ConfigErrorTarget.Resolve</c> 依赖这组码把用户送到出错的页面分区，
/// 而 <c>ConfigErrorTargetTests</c> 会反射遍历 <see cref="All"/> 断言每个码都有落点。
/// 因此新增一个抛出点 = 加常量 + 补映射，漏一步测试立刻失败。
/// </para>
/// <para>
/// 分两组：<b>运行时阻断</b>由 <see cref="TestConfigurationException"/> 抛出（会暂停生产），
/// <b>配置包校验</b>由 <c>ConfigValidationIssue</c> 收集（只阻止导入）。
/// 两组的文案键与码同名，所以常量名与码必须一一对应。
/// </para>
/// </summary>
public static class ConfigErrorCodes
{
    // ===== 运行时阻断：TestConfigurationException =====

    /// <summary>当前配方没有名称。</summary>
    public const string NoModel = "CfgErrNoModel";

    /// <summary>配方没有启用任何测试步骤。</summary>
    public const string NoSteps = "CfgErrNoSteps";

    /// <summary>字段级非法：Args = [配方名, 字段名]，字段名可能是 <c>Open.Power</c> 这类分步限值。</summary>
    public const string InvalidField = "CfgErrInvalidField";

    /// <summary>配方绑定的标定档不存在。</summary>
    public const string ModelCalibrationKey = "CfgErrModelCalibrationKey";

    /// <summary>默认温湿压越出物理区间。</summary>
    public const string DefaultEnv = "CfgErrDefaultEnv";

    /// <summary>标定系数非法。</summary>
    public const string CalibrationCoefficient = "CfgErrCalibrationCoefficient";

    /// <summary>按实测电压选不到标定档。</summary>
    public const string ProfileNotFound = "CfgErrProfileNotFound";

    /// <summary>电压无效且无法确定标定档（未显式绑定）。</summary>
    public const string CalibrationSelectionUnknown = "CfgErrCalibrationSelectionUnknown";

    /// <summary>测试进行中拒绝换配方。</summary>
    public const string EngineBusy = "CfgErrEngineBusy";

    /// <summary>数据库里没有启用中的配方。</summary>
    public const string ActiveModelMissing = "CfgErrActiveModelMissing";

    /// <summary>两套标定档缺失。</summary>
    public const string CalibrationProfilesMissing = "CfgErrCalibrationProfilesMissing";

    /// <summary>运行时配置里没有当前配方。</summary>
    public const string NoActiveModel = "CfgErrNoActiveModel";

    // ===== 配置包校验：ConfigValidationIssue =====

    /// <summary>不是本程序的配置包。</summary>
    public const string Schema = "CfgErrSchema";

    /// <summary>配置包版本不受支持。</summary>
    public const string Version = "CfgErrVersion";

    /// <summary>配置包里既没有配方也没有标定。</summary>
    public const string Empty = "CfgErrEmpty";

    /// <summary>配置包内配方重名。</summary>
    public const string DuplicateModel = "CfgErrDuplicateModel";

    /// <summary>配方名为空。</summary>
    public const string ModelName = "CfgErrModelName";

    /// <summary>配方限值下限大于上限。</summary>
    public const string ModelLimits = "CfgErrModelLimits";

    /// <summary>配方测试时长或报警时长非法。</summary>
    public const string ModelTimes = "CfgErrModelTimes";

    /// <summary>配方孔板孔径非法。</summary>
    public const string ModelHoles = "CfgErrModelHoles";

    /// <summary>配方孔板厚度非法。</summary>
    public const string ModelOrificeThickness = "CfgErrModelOrificeThickness";

    /// <summary>配方额定电压非法。</summary>
    public const string ModelVoltage = "CfgErrModelVoltage";

    /// <summary>标签尺寸越界。</summary>
    public const string LabelSize = "CfgErrLabelSize";

    /// <summary>配置包引用了不存在的标定档。</summary>
    public const string CalibrationKey = "CfgErrCalibrationKey";

    /// <summary>配置包里的标定系数非法。</summary>
    public const string CalibrationFactor = "CfgErrCalibrationFactor";

    /// <summary>配置包里的默认环境值越界。</summary>
    public const string EnvDefaults = "CfgErrEnvDefaults";

    /// <summary>配方判定项或测试终态配置非法（例如非仅测量模式却没有判定项）。</summary>
    public const string ModelVerdict = "CfgErrModelVerdict";

    /// <summary>全部码。反射遍历用，新增常量必须同时加进来。</summary>
    public static IReadOnlyList<string> All { get; } = typeof(ConfigErrorCodes)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .OrderBy(c => c, StringComparer.Ordinal)
        .ToArray();
}
