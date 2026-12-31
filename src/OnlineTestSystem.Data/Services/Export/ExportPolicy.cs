namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 大数据量导出的路径阈值与批量参数。阈值可结合目标工控机实测调整：
/// · ≤2000 条：保留 ClosedXML 模板导出（完整保留公式、打印区域与工作表结构）；
/// · 2001～20000 条：ClosedXML 模板 + 分批读取，限制瞬时记录内存；
/// · &gt;20000 条：OpenXmlWriter 流式写 xlsx，内存只与批次大小相关；
/// · 超过 Excel 单表行上限前改用 CSV，避免生成无法打开的超大工作簿。
/// </summary>
public static class ExportPolicy
{
    /// <summary>模板导出上限：超过后改走分批/流式路径。</summary>
    public const int TemplateMaxRecords = 2_000;

    /// <summary>ClosedXML 分批模板导出上限：超过后使用 OpenXmlWriter 流式写入。</summary>
    public const int ClosedXmlBatchMaxRecords = 20_000;

    /// <summary>单文件 xlsx 最大记录数：Excel 单工作表最多 1,048,576 行（含表头两行）。</summary>
    public const int MaxStreamingExcelRecords = 1_000_000;

    /// <summary>导出批大小（500～1000 条），默认 800。</summary>
    public const int BatchSize = 800;

    /// <summary>导出进度回调最小间隔（毫秒），避免高频 UI 通知拖慢导出。</summary>
    public const int ProgressIntervalMs = 120;
}
