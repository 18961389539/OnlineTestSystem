using System.Windows;
using System.Windows.Controls;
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
        await calibVm.ConfirmCommand.ExecuteAsync(null);
        UiNotifier.Success(calibVm.StatusMessage);
    }
}
