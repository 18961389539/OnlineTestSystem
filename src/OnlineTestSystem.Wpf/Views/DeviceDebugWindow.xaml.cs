using System.Windows;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class DeviceDebugWindow : Window
{
    private readonly DeviceDebugViewModel _vm;

    public DeviceDebugWindow(DeviceDebugViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;

        vm.ConfirmChannelChangeHandler = (channel, on) =>
            Dispatcher.InvokeAsync(() =>
            {
                string label = Application.Current?.TryFindResource($"LblCh{channel}") as string ?? $"Channel {channel}";
                string action = Application.Current?.TryFindResource(on ? "BtnOpen" : "BtnClose") as string ?? (on ? "ON" : "OFF");
                string body = Loc.T("MsgDebugChannelBody", "Confirm: {0} (channel {1}) - {2}? This will drive the output physically.");
                string title = Loc.T("MsgDebugChannelTitle", "Confirm channel action");
                return MessageBox.Show(
                    string.Format(body, label, channel, action),
                    title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
            }).Task;

        Closing += OnWindowClosing;
        Loaded += async (_, _) => await vm.InitializeAsync();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.Channel1State != DebugChannelState.On && _vm.Channel2State != DebugChannelState.On)
            return;

        var result = MessageBox.Show(
            Loc.T("MsgDebugExitBody", "Cylinder channel is still ON. Make sure the bench is safe before leaving this window."),
            Loc.T("MsgDebugExitTitle", "Cylinder still on"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) e.Cancel = true;
    }

    private void OnReturnClick(object sender, RoutedEventArgs e) => Close();
}
