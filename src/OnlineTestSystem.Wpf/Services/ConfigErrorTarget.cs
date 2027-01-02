using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 页面分区键。<see cref="ConfigErrorTarget"/> 与界面上的
/// <c>SectionHighlighter.Key</c> 必须用同一套字符串，否则"前往修复"会跳到一个不存在的分区。
/// </summary>
public static class SectionKeys
{
    /// <summary>机种配方 · 卡片 1：名称、额定电压、标定档、条码与单位。</summary>
    public const string ModelBasic = "Model.Basic";

    /// <summary>机种配方 · 卡片 2：测试步骤、孔板、采样时长、分步限值。</summary>
    public const string ModelSteps = "Model.Steps";

    /// <summary>机种配方 · 卡片 3：口径与输出（直流阈值/倍率、兼容真空口径、报警时长）。</summary>
    public const string ModelOutput = "Model.Output";

    /// <summary>校准与调试 · 标定档与系数区。</summary>
    public const string CalibrationProfile = "Cal.Profile";

    /// <summary>系统设置 · 设备与连接：运行模式开关、环境策略与待机检测。</summary>
    public const string SystemMode = "Sys.Mode";

    /// <summary>系统设置 · 设备与连接：全局电压设置。</summary>
    public const string SystemVoltage = "Sys.Voltage";

    /// <summary>系统设置 · 设备与连接：串口配置与状态。</summary>
    public const string SystemPorts = "Sys.Ports";

    /// <summary>系统设置 · 设备与连接：IO 通道映射。</summary>
    public const string SystemIoMap = "Sys.IoMap";

    /// <summary>系统设置 · 界面与交互类别。</summary>
    public const string SystemAppearance = "Sys.Appearance";

    /// <summary>系统设置 · 标签与打印：报告抬头与追溯信息。</summary>
    public const string SystemReport = "Sys.Report";

    /// <summary>系统设置 · 标签与打印：标签打印机。</summary>
    public const string SystemPrinter = "Sys.Printer";

    /// <summary>系统设置 · 配置维护类别（配置包导入/导出入口）。</summary>
    public const string SystemPackage = "Sys.Package";

    /// <summary>主测试台 · 当前动作卡（配置阻断就显示在这里）。</summary>
    public const string BenchAction = "Bench.Action";
}

/// <summary>
/// 一条"配置错误 → 界面落点"的映射。
/// <para>
/// 为什么按<b>分区</b>而不是按字段定位：机种配方整页只有 4 个命名控件
/// （<c>ModelFilterBox</c> / <c>RecipeList</c> / <c>EditorScroll</c> / <c>ModelNameBox</c>），
/// 限值格子长在 <c>ItemsControl</c> 的模板里，没有稳定的控件名可寻址；
/// 而分区容器（3 张卡片）是固定存在的，定位准确且不依赖模板内部结构。
/// </para>
/// <para>
/// <see cref="Resolve"/> 对每个 <see cref="ConfigErrorCodes"/> 常量都必须返回非 null，
/// 这条契约由 <c>ConfigErrorTargetTests</c> 反射遍历守住。
/// </para>
/// </summary>
public sealed record ConfigErrorTarget(WorkbenchPage Page, string SectionKey, string? FieldHint = null)
{
    /// <summary>把异常翻译成落点。没有 <c>Code</c> 的旧抛出点返回 null（无从定位，界面只显示文案）。</summary>
    public static ConfigErrorTarget? Resolve(TestConfigurationException? ex)
    {
        if (ex is null || string.IsNullOrEmpty(ex.Code)) return null;

        // Args 约定：Args[0] = 配方名 / 档位名，Args[1] = 字段名（只有字段级异常才有）。
        string? field = ex.Args.Length > 1 ? ex.Args[1] as string : null;

        return ex.Code switch
        {
            ConfigErrorCodes.NoModel => Model(SectionKeys.ModelBasic),
            ConfigErrorCodes.NoSteps => Model(SectionKeys.ModelSteps),
            ConfigErrorCodes.InvalidField => Model(SectionForField(field), field),
            ConfigErrorCodes.ModelCalibrationKey => Model(SectionKeys.ModelBasic),
            ConfigErrorCodes.CalibrationSelectionUnknown => Model(SectionKeys.ModelBasic),
            ConfigErrorCodes.ActiveModelMissing => Model(SectionKeys.ModelBasic),
            ConfigErrorCodes.NoActiveModel => Model(SectionKeys.ModelBasic),

            ConfigErrorCodes.CalibrationCoefficient => Calibration(field),
            ConfigErrorCodes.ProfileNotFound => Calibration(field),
            ConfigErrorCodes.CalibrationProfilesMissing => Calibration(null),

            ConfigErrorCodes.EngineBusy => new ConfigErrorTarget(WorkbenchPage.TestBench, SectionKeys.BenchAction),

            // 配置包一族 + 默认环境：都只能由导入坏包或坏配置造成，修复入口是导入流程。
            ConfigErrorCodes.DefaultEnv => Package(),
            ConfigErrorCodes.Schema => Package(),
            ConfigErrorCodes.Version => Package(),
            ConfigErrorCodes.Empty => Package(),
            ConfigErrorCodes.DuplicateModel => Package(),
            ConfigErrorCodes.ModelName => Package(),
            ConfigErrorCodes.ModelLimits => Package(),
            ConfigErrorCodes.ModelTimes => Package(),
            ConfigErrorCodes.ModelHoles => Package(),
            ConfigErrorCodes.ModelOrificeThickness => Package(),
            ConfigErrorCodes.ModelVoltage => Package(),
            ConfigErrorCodes.LabelSize => Package(),
            ConfigErrorCodes.CalibrationKey => Package(),
            ConfigErrorCodes.CalibrationFactor => Package(),
            ConfigErrorCodes.EnvDefaults => Package(),
            ConfigErrorCodes.ModelVerdict => Package(),

            _ => null
        };
    }

    private static ConfigErrorTarget Model(string section, string? field = null)
        => new(WorkbenchPage.ModelSettings, section, field);

    private static ConfigErrorTarget Calibration(string? field)
        => new(WorkbenchPage.Calibration, SectionKeys.CalibrationProfile, field);

    private static ConfigErrorTarget Package()
        => new(WorkbenchPage.SystemSettings, SectionKeys.SystemPackage);

    /// <summary>
    /// 字段名 → 机种页分区。分步限值用 <c>Open.Power</c> 这种带点的形式，一律落到卡片 2；
    /// 采样时长与孔板虽然在 Core 里是独立字段，界面上长在步骤行里，也归卡片 2。
    /// </summary>
    private static string SectionForField(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return SectionKeys.ModelBasic;
        if (field.Contains('.', StringComparison.Ordinal)) return SectionKeys.ModelSteps;

        return field switch
        {
            nameof(VacuumModelSetting.ModelName) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.RotateVol) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.RatedVoltageMin) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.RatedVoltageMax) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.OrificePlateThicknessMm) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.CalibrationProfileKey) => SectionKeys.ModelBasic,
            nameof(VacuumModelSetting.LegacyDivideMaxHBy3) => SectionKeys.ModelOutput,
            _ => SectionKeys.ModelSteps
        };
    }
}
