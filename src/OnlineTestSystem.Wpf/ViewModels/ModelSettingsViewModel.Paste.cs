using System.Globalization;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的分步表批量录入部分（partial 拆分）。
/// <para>
/// 工艺单通常来自 Excel，工艺员不该为了 5×14 个数字反复「点格 → 全选 → 输入」。
/// 这里只负责「把矩阵写进行模型」，剪贴板与焦点定位留在页面 code-behind，
/// 保证核心映射可以被单测直接覆盖。
/// </para>
/// </summary>
public partial class ModelSettingsViewModel
{
    /// <summary>
    /// 分步限值表的列顺序，必须与页面数据模板里 TextBox 的视觉顺序一致：
    /// 时长、孔径、功率上下限、电流上下限、风量上下限、真空上下限、吸入功率上下限、吸入效率上下限。
    /// </summary>
    public const int StepTableColumnCount = 14;

    /// <summary>
    /// 从 <paramref name="startRow"/> / <paramref name="startColumn"/> 起填充一个文本矩阵。
    /// 只写已启用行；非法文本跳过；超出表格范围的部分计入跳过数。
    /// </summary>
    public (int Filled, int Skipped) ApplyLimitMatrix(
        ModelStepRow? startRow,
        int startColumn,
        IReadOnlyList<IReadOnlyList<string>> matrix)
    {
        if (startRow == null || matrix.Count == 0) return (0, 0);

        int startRowIndex = StepRows.IndexOf(startRow);
        if (startRowIndex < 0) return (0, 0);

        int filled = 0;
        int skipped = 0;

        for (int r = 0; r < matrix.Count; r++)
        {
            int rowIndex = startRowIndex + r;
            if (rowIndex >= StepRows.Count)
            {
                skipped += matrix[r].Count;
                continue;
            }

            var row = StepRows[rowIndex];
            if (!row.IsRowEditable)
            {
                skipped += matrix[r].Count;
                continue;
            }

            for (int c = 0; c < matrix[r].Count; c++)
            {
                int column = startColumn + c;
                if (column >= StepTableColumnCount || !TryApplyCell(row, column, matrix[r][c]))
                    skipped++;
                else
                    filled++;
            }
        }

        if (filled > 0) SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipePasteResult",
            "Pasted {0} cell(s); skipped {1}.",
            filled,
            skipped));
        return (filled, skipped);
    }

    private static bool TryApplyCell(ModelStepRow row, int column, string? raw)
    {
        string text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0) return false;
        if (!TryParseNumber(text, out double value) || !double.IsFinite(value)) return false;

        switch (column)
        {
            case 0:
                if (value < 1) return false;
                row.Time = (int)Math.Round(value, MidpointRounding.AwayFromZero);
                return true;
            case 1:
                if (!row.HasHole || value < 0) return false;
                row.Hole = value;
                return true;
            case 2: row.PowerLo = value; return true;
            case 3: row.PowerHi = value; return true;
            case 4: row.CurLo = value; return true;
            case 5: row.CurHi = value; return true;
            case 6: row.QLo = value; return true;
            case 7: row.QHi = value; return true;
            case 8: row.VacLo = value; return true;
            case 9: row.VacHi = value; return true;
            case 10: row.P2Lo = value; return true;
            case 11: row.P2Hi = value; return true;
            case 12: row.EfficLo = value; return true;
            case 13: row.EfficHi = value; return true;
            default: return false;
        }
    }

    /// <summary>与 RangeCell / NumericValidationRule 保持一致的解析口径。</summary>
    private static bool TryParseNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
