using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Controls;

public partial class RangeInputBox : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(RangeInputBox), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LowerTextProperty = DependencyProperty.Register(
        nameof(LowerText), typeof(string), typeof(RangeInputBox),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnRangeValueChanged));

    public static readonly DependencyProperty UpperTextProperty = DependencyProperty.Register(
        nameof(UpperText), typeof(string), typeof(RangeInputBox),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnRangeValueChanged));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(RangeInputBox), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty HasRangeErrorProperty = DependencyProperty.Register(
        nameof(HasRangeError), typeof(bool), typeof(RangeInputBox), new PropertyMetadata(false));

    public static readonly DependencyProperty RangeErrorTextProperty = DependencyProperty.Register(
        nameof(RangeErrorText), typeof(string), typeof(RangeInputBox), new PropertyMetadata(string.Empty));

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

    public bool HasRangeError
    {
        get => (bool)GetValue(HasRangeErrorProperty);
        set => SetValue(HasRangeErrorProperty, value);
    }

    public string RangeErrorText
    {
        get => (string)GetValue(RangeErrorTextProperty);
        set => SetValue(RangeErrorTextProperty, value);
    }

    private static void OnRangeValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => (d as RangeInputBox)?.UpdateRangeState();

    private void UpdateRangeState()
    {
        string lower = (LowerText ?? string.Empty).Trim();
        string upper = (UpperText ?? string.Empty).Trim();
        if (lower.Length == 0 || upper.Length == 0)
        {
            SetRangeError(false, string.Empty);
            return;
        }

        if (!TryParseNumber(lower, out double lo) || !TryParseNumber(upper, out double hi))
        {
            SetRangeError(true, Loc.T("ValRangeNumeric", "请输入有效数字。"));
            return;
        }

        SetRangeError(lo > hi, Loc.T("ValRangeOrder", "下限不能大于上限。"));
    }

    public void FocusFirstInvalidBox()
    {
        string lower = (LowerText ?? string.Empty).Trim();
        var target = lower.Length == 0 || !TryParseNumber(lower, out _)
            ? LowerBox
            : UpperBox;
        target.Focus();
        target.SelectAll();
    }

    private static bool TryParseNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private void SetRangeError(bool hasError, string message)
    {
        HasRangeError = hasError;
        RangeErrorText = message;
        RangeError.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;

        foreach (var box in new[] { LowerBox, UpperBox })
        {
            if (hasError)
            {
                // 用资源引用而不是把旧主题画刷赋成本地值：换肤时错误描边也跟着变。
                box.SetResourceReference(Control.BorderBrushProperty, "Brush.Fail");
                box.BorderThickness = new Thickness(1.5);
                box.ToolTip = message;
            }
            else
            {
                box.ClearValue(Control.BorderBrushProperty);
                box.ClearValue(Control.BorderThicknessProperty);
                box.ToolTip = null;
            }
        }
    }
}
