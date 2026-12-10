using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class CalibrationDebugPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public CalibrationDebugPageView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 仅供测试：只绑校准卡片。调试区的 ViewModel 要 HardwareManager，
    /// 为验证"非法系数拦不拦得住"去构造它没有意义，也会碰到串口相关状态。
    /// </summary>
    public void BindCalibrationForTests(CalibrationViewModel calibVm) => CalibrationCard.DataContext = calibVm;

    public void BindViewModels(CalibrationViewModel calibVm, DeviceDebugViewModel debugVm)
    {
        CalibrationCard.DataContext = calibVm;
        DebugHost.DataContext = debugVm;

        debugVm.ConfirmChannelChangeHandler = (channel, on) =>
            Dispatcher.InvokeAsync(() =>
            {
                string label = Application.Current?.TryFindResource($"LblCh{channel}") as string ?? $"Channel {channel}";
                string action = Application.Current?.TryFindResource(on ? "BtnOpen" : "BtnClose") as string ?? (on ? "ON" : "OFF");
                string body = Loc.T("MsgDebugChannelBody", "Confirm: {0} (channel {1}) - {2}? This will drive the output physically.");
                string title = Loc.T("MsgDebugChannelTitle", "Confirm channel action");
                return UiNotifier.ShowDialog(
                    Window.GetWindow(this),
                    string.Format(body, label, channel, action),
                    title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
            }).Task;
    }

    private void OnSaveCalibrationClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(SaveCalibrationAsync, Loc.T("ActSaveCalibration", "Saving calibration"));

    private async Task SaveCalibrationAsync()
    {
        if (CalibrationCard.DataContext is not CalibrationViewModel calibVm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        // 红框只是提示，真正拦住脏数据的是这里：等系数输入框都失焦再判。
        // 不拦的话，非法输入不会写回属性（ValidationStep=RawProposedValue），
        // ViewModel 里还是上一份合法值，保存会“成功”地写回旧数字。
        if (!EnsureInputsValid(out string message))
        {
            UiNotifier.Warning(message);
            return;
        }

        await calibVm.ConfirmCommand.ExecuteAsync(null);
        UiNotifier.Success(calibVm.StatusMessage);
    }

    /// <summary>
    /// 标定系数 / 标准电压全部必须大于 0，一条不满足就拦下并聚焦到具体那个框。
    /// 与机种配方页共用 <see cref="InputValidationScanner"/>，判定口径完全一致。
    /// 单独公开是为了让页面测试不点保存也能验证拦截逻辑。
    /// </summary>
    public bool EnsureInputsValid(out string message)
    {
        if (!InputValidationScanner.TryFindInvalidInput(CalibrationCard, out var invalid, out string? fieldLabel))
        {
            message = string.Empty;
            return true;
        }

        InputValidationScanner.FocusInvalidInput(invalid);
        message = string.IsNullOrWhiteSpace(fieldLabel)
            ? Loc.T("MsgCalibrationInputInvalid",
                "Fix the highlighted numeric fields before saving the calibration.")
            : Loc.F("MsgCalibrationFieldInvalid",
                "Check '{0}': the value must be a number greater than 0.", fieldLabel);
        return false;
    }
}
