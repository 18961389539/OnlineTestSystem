using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

using OnlineTestSystem.Wpf.Shortcuts;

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
                string label = _vm.GetChannelLabel(channel);
                string action = Application.Current?.TryFindResource(on ? "BtnOpen" : "BtnClose") as string ?? (on ? "ON" : "OFF");
                string body = Loc.T("MsgDebugChannelBody", "Confirm: {0} (channel {1}) - {2}? This will drive the output physically.");
                string title = Loc.T("MsgDebugChannelTitle", "Confirm channel action");
                return UiNotifier.ShowDialog(
                    this,
                    string.Format(body, label, channel, action),
                    title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
            }).Task;

        vm.ConfirmSupplyOutputHandler = _ =>
            Dispatcher.InvokeAsync(() =>
            {
                string body = Loc.T("MsgDebugSupplyConfirmBody",
                    "Confirm: turn ON the programmable supply output? This will energize the product.");
                string title = Loc.T("MsgDebugSupplyConfirmTitle", "Confirm supply output");
                return UiNotifier.ShowDialog(
                    this,
                    body,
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
        bool cylinderOn = _vm.IsCylinderChannelOn();
        bool supplyOn = _vm.IsSupplyOutputOn;
        if (!cylinderOn && !supplyOn)
            return;

        bool supplyOnly = supplyOn && !cylinderOn;
        var result = UiNotifier.ShowDialog(
            this,
            Loc.T(supplyOnly ? "MsgDebugSupplyExitBody" : "MsgDebugExitBody",
                supplyOnly
                    ? "Programmable supply output is still ON. Turn it off before leaving this window."
                    : "Cylinder channel is still ON. Make sure the bench is safe before leaving this window."),
            Loc.T(supplyOnly ? "MsgDebugSupplyExitTitle" : "MsgDebugExitTitle",
                supplyOnly ? "Supply output still on" : "Cylinder still on"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) e.Cancel = true;
    }

    /// <summary>Esc 关闭窗口（替代原“返回”按钮）。</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) return;
        e.Handled = true;
        Close();
    }
}
