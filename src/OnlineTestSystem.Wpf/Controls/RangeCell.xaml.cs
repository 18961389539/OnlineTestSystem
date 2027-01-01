using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 表格内的紧凑「下限 / 上限」单元格。
///
/// 与 <see cref="RangeInputBox"/> 的区别：没有独立标签列、高度更矮，供「一行一步」的
/// 限值表使用；上限与下限上下堆叠而不是横向排列，6 列才能在默认窗口一屏看全。
///
/// <para>
/// <b>为什么要有 <see cref="LowerEdit"/>/<see cref="UpperEdit"/> 这层本地编辑态：</b>
/// <see cref="LowerText"/>/<see cref="UpperText"/> 是 <c>string</c> DP，而外层把它们绑到
/// <c>double</c> 的 VM 属性（如 <c>ModelStepRow.PowerLo</c>），且输入框是
/// <c>UpdateSourceTrigger=PropertyChanged</c>。每次击键都会走
/// 「TextBox → DP(string) → VM(double) → 通知 → DP(string) → TextBox」这条回环，
/// VM 侧把 double 重新格式化（<c>2.</c> → <c>2</c>、<c>2.50</c> → <c>2.5</c>）后写回输入框，
/// 用户的中间态就被吞掉了——典型症状是永远输不出 1.5 这类带小数的限值。
/// </para>
/// <para>
/// 所以输入框只绑本地编辑态，由 code-behind 做单向同步：
/// 用户输入的原始串原样写回 <see cref="LowerText"/>/<see cref="UpperText"/>；
/// 外部值变化时，只有「数值语义」确实不同才覆盖输入框，
/// 语义相同（<c>2.</c> 与 <c>2</c>）就保留用户的原始文本。
/// </para>
/// </summary>
public partial class RangeCell : UserControl
{
    public static readonly DependencyProperty LowerTextProperty = DependencyProperty.Register(
        nameof(LowerText), typeof(string), typeof(RangeCell),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnLowerTextChanged));

    public static readonly DependencyProperty UpperTextProperty = DependencyProperty.Register(
        nameof(UpperText), typeof(string), typeof(RangeCell),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnUpperTextChanged));

    /// <summary>
    /// 该格限值是否「只测不判」。为 true 时整格弱化显示（仍可编辑），
    /// 提醒用户填的值不会参与 OK/NG 汇总。
    /// </summary>
    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(
        nameof(IsMuted), typeof(bool), typeof(RangeCell), new PropertyMetadata(false, OnIsMutedChanged));

    /// <summary>上下限输入框高度，供配方页在紧凑/舒适密度之间切换。</summary>
    public static readonly DependencyProperty InputHeightProperty = DependencyProperty.Register(
        nameof(InputHeight), typeof(double), typeof(RangeCell), new PropertyMetadata(24d));

    /// <summary>下限输入框的本地编辑态，只由本控件维护，不对外承载语义。</summary>
    public static readonly DependencyProperty LowerEditProperty = DependencyProperty.Register(
        nameof(LowerEdit), typeof(string), typeof(RangeCell),
        new PropertyMetadata(string.Empty, OnLowerEditChanged));

    /// <summary>上限输入框的本地编辑态，只由本控件维护，不对外承载语义。</summary>
    public static readonly DependencyProperty UpperEditProperty = DependencyProperty.Register(
        nameof(UpperEdit), typeof(string), typeof(RangeCell),
        new PropertyMetadata(string.Empty, OnUpperEditChanged));

    private static readonly DependencyPropertyKey HasRangeErrorPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasRangeError), typeof(bool), typeof(RangeCell), new PropertyMetadata(false));

    public static readonly DependencyProperty HasRangeErrorProperty = HasRangeErrorPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey RangeErrorTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(RangeErrorText), typeof(string), typeof(RangeCell), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RangeErrorTextProperty = RangeErrorTextPropertyKey.DependencyProperty;

    /// <summary>
    /// 判定中但上下限都是 0：很可能是「没填」而不是「真的要求恒为 0」。
    /// 只做黄色虚线提示，不参与 HasRangeError，也不阻断保存。
    /// </summary>
    private static readonly DependencyPropertyKey IsZeroRangePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsZeroRange), typeof(bool), typeof(RangeCell), new PropertyMetadata(false));

    public static readonly DependencyProperty IsZeroRangeProperty = IsZeroRangePropertyKey.DependencyProperty;

    /// <summary>外部回写与用户输入会互相触发，用它阻断同步回环。</summary>
    private bool _syncing;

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

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public double InputHeight
    {
        get => (double)GetValue(InputHeightProperty);
        set => SetValue(InputHeightProperty, value);
    }

    public string LowerEdit
    {
        get => (string)GetValue(LowerEditProperty);
        set => SetValue(LowerEditProperty, value);
    }

    public string UpperEdit
    {
        get => (string)GetValue(UpperEditProperty);
        set => SetValue(UpperEditProperty, value);
    }

    /// <summary>下限大于上限（或有一端不是有效数字）时为 true，供页面定位首个错误格。</summary>
    public bool HasRangeError => (bool)GetValue(HasRangeErrorProperty);

    public string RangeErrorText => (string)GetValue(RangeErrorTextProperty);

    /// <summary>参与判定且上下限均为 0，界面用黄色虚线框提示确认。</summary>
    public bool IsZeroRange => (bool)GetValue(IsZeroRangeProperty);

    private static void OnLowerTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var cell = (RangeCell)d;
        cell.PullExternalIntoEdit((string)e.NewValue, isLower: true);
        cell.UpdateRangeState();
    }

    private static void OnUpperTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var cell = (RangeCell)d;
        cell.PullExternalIntoEdit((string)e.NewValue, isLower: false);
        cell.UpdateRangeState();
    }

    private static void OnLowerEditChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var cell = (RangeCell)d;
        cell.PushEditToExternal((string)e.NewValue, isLower: true);
        cell.UpdateRangeState();
    }

    private static void OnUpperEditChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var cell = (RangeCell)d;
        cell.PushEditToExternal((string)e.NewValue, isLower: false);
        cell.UpdateRangeState();
    }

    /// <summary>
    /// 判定开关变化会改变这一格是否参与 OK/NG：勾上时若存在倒挂必须立刻重新标红，
    /// 取消勾选时则把红框收掉——否则会出现「红框亮着但保存不拦」的第二套口径。
    /// </summary>
    private static void OnIsMutedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((RangeCell)d).UpdateRangeState();

    /// <summary>外部（VM）值变了：数值语义不同才覆盖输入框，避免吞掉用户的中间态。</summary>
    private void PullExternalIntoEdit(string? external, bool isLower)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            string incoming = external ?? string.Empty;
            string current = isLower ? LowerEdit : UpperEdit;

            bool sameValue = TryParseNumber(current, out double edited)
                             && TryParseNumber(incoming, out double next)
                             && edited.Equals(next);
            if (sameValue) return;

            if (isLower) LowerEdit = incoming;
            else UpperEdit = incoming;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>用户输入：原始串原样写回外部，保留 "2." / "2.50" 这类格式。</summary>
    private void PushEditToExternal(string? edited, bool isLower)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            string text = edited ?? string.Empty;
            if (isLower) LowerText = text;
            else UpperText = text;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>
    /// 重算「下限 &gt; 上限」状态。与 <see cref="RangeInputBox"/> 口径一致：
    /// 任一端为空不报错（留待必填校验），解析不了或下限大于上限才标红。
    /// </summary>
    private void UpdateRangeState()
    {
        SetValue(IsZeroRangePropertyKey, false);

        // 只测不判的格：数值不参与判定，倒挂也不该阻断保存，更不该亮红框。
        // 这里和 ViewModel 的 HasInvalidRange() 保持同一口径：没勾判定就不设约束。
        if (IsMuted)
        {
            ApplyRangeError(false, string.Empty);
            return;
        }

        string lower = LowerText?.Trim() ?? string.Empty;
        string upper = UpperText?.Trim() ?? string.Empty;

        if (lower.Length == 0 || upper.Length == 0)
        {
            ApplyRangeError(false, string.Empty);
            return;
        }

        if (!TryParseNumber(lower, out double lo) || !TryParseNumber(upper, out double hi))
        {
            ApplyRangeError(true, Loc.T("ValRangeNumeric", "Enter a valid number."));
            return;
        }

        SetValue(IsZeroRangePropertyKey, lo == 0 && hi == 0);
        ApplyRangeError(lo > hi, Loc.T("ValRangeOrder", "Lower limit cannot exceed upper limit."));
    }

    private void ApplyRangeError(bool hasError, string message)
    {
        SetValue(HasRangeErrorPropertyKey, hasError);
        SetValue(RangeErrorTextPropertyKey, message);

        foreach (var box in new[] { LowerBox, UpperBox })
        {
            if (box == null) continue;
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

    /// <summary>把焦点送到出错的输入框并全选，方便直接改。</summary>
    public void FocusFirstInvalidBox()
    {
        string lower = LowerText?.Trim() ?? string.Empty;
        var target = lower.Length == 0 || !TryParseNumber(lower, out _) ? LowerBox : UpperBox;
        if (target == null) return;
        target.Focus();
        target.SelectAll();
    }

    /// <summary>与 <see cref="NumericValidationRule"/> 保持一致的解析口径：当前区域性优先，不变文化兜底。</summary>
    private static bool TryParseNumber(string? text, out double value)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            value = 0;
            return false;
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
               || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
