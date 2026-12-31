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
