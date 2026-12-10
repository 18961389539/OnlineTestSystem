using System.Windows;
using System.Windows.Controls;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 表格内的紧凑「下限 ~ 上限」单元格。
///
/// 与 <see cref="RangeInputBox"/> 的区别：没有独立标签列、高度更矮，供「一行一步」的
/// 限值表使用；<see cref="IsApplicable"/> 为 false 时整格显示破折号，
/// 表示该步骤不产生这项测量值（例如全闭的风量）。
/// </summary>
public partial class RangeCell : UserControl
{
    public static readonly DependencyProperty LowerTextProperty = DependencyProperty.Register(
        nameof(LowerText), typeof(string), typeof(RangeCell),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty UpperTextProperty = DependencyProperty.Register(
        nameof(UpperText), typeof(string), typeof(RangeCell),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsApplicableProperty = DependencyProperty.Register(
        nameof(IsApplicable), typeof(bool), typeof(RangeCell), new PropertyMetadata(true));

    public RangeCell()
    {
        InitializeComponent();
    }

    public string LowerText
    {
        get => (string)GetValue(LowerTextProperty);
        set => SetValue(LowerTextProperty, value);
    }

    public string UpperText
    {
        get => (string)GetValue(UpperTextProperty);
        set => SetValue(UpperTextProperty, value);
    }

    public bool IsApplicable
    {
        get => (bool)GetValue(IsApplicableProperty);
        set => SetValue(IsApplicableProperty, value);
    }
}
