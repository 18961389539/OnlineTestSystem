using System.Windows;
using System.Windows.Controls;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 测量项分组内的自适应面板：按 <see cref="Columns"/> 等宽分列，列间留 <see cref="ColumnGap"/>。
/// 单列时与纵向 StackPanel 表现一致；多列时保持行优先顺序，行高取该行最高项。
/// </summary>
public sealed class MeasurementItemsPanel : Panel
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(MeasurementItemsPanel),
        new FrameworkPropertyMetadata(1,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty ColumnGapProperty = DependencyProperty.Register(
        nameof(ColumnGap), typeof(double), typeof(MeasurementItemsPanel),
        new FrameworkPropertyMetadata(8.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public int Columns
    {
        get => Math.Max(1, (int)GetValue(ColumnsProperty));
        set => SetValue(ColumnsProperty, Math.Max(1, value));
    }

    public double ColumnGap
    {
        get => Math.Max(0, (double)GetValue(ColumnGapProperty));
        set => SetValue(ColumnGapProperty, Math.Max(0, value));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return new Size(0, 0);

        int columns = Math.Max(1, Math.Min(Columns, count));
        double gap = ColumnGap;
        double totalGap = gap * (columns - 1);
        bool finiteWidth = !double.IsInfinity(availableSize.Width);
        double columnWidth = finiteWidth
            ? Math.Max(0, (availableSize.Width - totalGap) / columns)
            : double.PositiveInfinity;

        double totalHeight = 0;
        double maxRowWidth = 0;

        for (int rowStart = 0; rowStart < count; rowStart += columns)
        {
            double rowHeight = 0;
            double rowWidth = 0;
            int rowCount = Math.Min(columns, count - rowStart);
            for (int column = 0; column < rowCount; column++)
            {
                UIElement child = InternalChildren[rowStart + column];
                child.Measure(finiteWidth
                    ? new Size(columnWidth, availableSize.Height)
                    : new Size(double.PositiveInfinity, availableSize.Height));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                rowWidth += child.DesiredSize.Width;
            }

            totalHeight += rowHeight;
            if (!finiteWidth)
                maxRowWidth = Math.Max(maxRowWidth, rowWidth + gap * (rowCount - 1));
        }

        return new Size(finiteWidth ? availableSize.Width : maxRowWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return finalSize;

        int columns = Math.Max(1, Math.Min(Columns, count));
        double gap = ColumnGap;
        double columnWidth = Math.Max(0, (finalSize.Width - gap * (columns - 1)) / columns);

        double y = 0;
        for (int rowStart = 0; rowStart < count; rowStart += columns)
        {
            int rowCount = Math.Min(columns, count - rowStart);
            double rowHeight = 0;
            for (int column = 0; column < rowCount; column++)
                rowHeight = Math.Max(rowHeight, InternalChildren[rowStart + column].DesiredSize.Height);

            for (int column = 0; column < rowCount; column++)
            {
                UIElement child = InternalChildren[rowStart + column];
                double x = column * (columnWidth + gap);
                double height = Math.Min(rowHeight, child.DesiredSize.Height);
                child.Arrange(new Rect(x, y, columnWidth, height));
            }

            y += rowHeight;
        }

        return finalSize;
    }
}
