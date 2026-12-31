namespace OnlineTestSystem.Data.Services;

/// <summary>导出范围内实际出现的标准分组，用于决定是否需要 IEC / ASTM / 混合工作表。</summary>
public readonly record struct ExportStandardScope(bool HasMetric, bool HasUs)
{
    public static ExportStandardScope MetricOnly => new(true, false);
    public static ExportStandardScope UsOnly => new(false, true);
    public static ExportStandardScope Mixed => new(true, true);
}
