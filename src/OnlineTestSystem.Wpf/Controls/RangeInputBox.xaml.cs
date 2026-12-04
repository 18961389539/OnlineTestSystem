using System.Windows;
using System.Windows.Controls;

namespace OnlineTestSystem.Wpf.Controls;

public partial class RangeInputBox : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(RangeInputBox), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LowerTextProperty = DependencyProperty.Register(
        nameof(LowerText), typeof(string), typeof(RangeInputBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty UpperTextProperty = DependencyProperty.Register(
        nameof(UpperText), typeof(string), typeof(RangeInputBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(RangeInputBox), new PropertyMetadata(string.Empty));

    public RangeInputBox()
    {
        InitializeComponent();
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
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

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }
}
