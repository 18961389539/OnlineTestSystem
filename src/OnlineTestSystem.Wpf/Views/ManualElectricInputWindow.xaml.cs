using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 旧版 frmElecInput 的 WPF 版本：手动测试模式下输入电压、电流、功率因数，
/// 按 V × I × PF 计算输入功率；频率不输入（与旧版一致，固定为 0）。
/// </summary>
public partial class ManualElectricInputWindow : Window
{
    public ManualElectricInput Input { get; private set; }

    public ManualElectricInputWindow(double initialPowerFactor = 1.0)
    {
        InitializeComponent();
        PowerFactorBox.Text = initialPowerFactor.ToString("0.####", CultureInfo.InvariantCulture);
        Loaded += (_, _) =>
        {
            VoltageBox.Focus();
            UpdatePowerPreview();
        };
    }

    private void OnValueChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtError == null || TxtPower == null) return;
        TxtError.Visibility = Visibility.Collapsed;
        UpdatePowerPreview();
    }

    private void UpdatePowerPreview()
    {
        if (VoltageBox == null || CurrentBox == null || PowerFactorBox == null || TxtPower == null) return;
        TxtPower.Text = TryParseValues(
            VoltageBox.Text, CurrentBox.Text, PowerFactorBox.Text, out var input, out _)
            ? input.Power.ToString("0.00", CultureInfo.InvariantCulture)
            : "--";
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (!TryParseValues(VoltageBox.Text, CurrentBox.Text, PowerFactorBox.Text, out var input, out _))
        {
            TxtError.Visibility = Visibility.Visible;
            if (string.IsNullOrWhiteSpace(VoltageBox.Text)) VoltageBox.Focus();
            else if (string.IsNullOrWhiteSpace(CurrentBox.Text)) CurrentBox.Focus();
            else PowerFactorBox.Focus();
            return;
        }

        Input = input;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// 解析并校验三个输入项：电压必须大于 0，电流与功率因数不得为负。
    /// 同时兼容小数点与当前区域格式，避免不同区域设置下无法输入小数。
    /// </summary>
    public static bool TryParseValues(
        string? voltageText,
        string? currentText,
        string? powerFactorText,
        out ManualElectricInput input,
        out string error)
    {
        input = default;
        error = string.Empty;

        if (!TryParseNumber(voltageText, out double voltage) || voltage <= 0)
        {
            error = "Voltage";
            return false;
        }
        if (!TryParseNumber(currentText, out double current) || current < 0)
        {
            error = "Current";
            return false;
        }
        if (!TryParseNumber(powerFactorText, out double powerFactor) || powerFactor < 0)
        {
            error = "PowerFactor";
            return false;
        }

        input = new ManualElectricInput(voltage, current, powerFactor);
        return true;
    }

    private static bool TryParseNumber(string? text, out double value)
    {
        string raw = text?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            value = 0;
            return false;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value))
        {
            return true;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
            && double.IsFinite(value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}
