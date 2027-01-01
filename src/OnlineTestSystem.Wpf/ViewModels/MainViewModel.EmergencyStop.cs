using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的急停提示部分（partial 拆分）：
/// 订阅引擎急停状态翻转，在界面显示常驻告警条 + 一次性提示，并把状态并入主操作卡。
/// </summary>
public partial class MainViewModel
{
    /// <summary>急停输入当前是否处于按下（有效）状态；为 true 时顶部显示急停告警条并禁止开测。</summary>
    [ObservableProperty] private bool _isEmergencyStopActive;

    partial void OnIsEmergencyStopActiveChanged(bool value) => NotifyOperatorStateChanged();

    /// <summary>由引擎后台急停轮询线程触发；统一切回 UI 线程更新界面与提示。</summary>
    private void OnEmergencyStopChanged(bool active)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
        {
            // 无界面宿主（单测）直接更新状态，不弹提示。
            IsEmergencyStopActive = active;
            return;
        }

        dispatcher.BeginInvoke(new Action(() =>
        {
            IsEmergencyStopActive = active;
            if (active)
            {
                App.PlayResultSound(false);
                UiNotifier.Error(Loc.T("MsgEmergencyStopPressed",
                    "Emergency stop pressed! Test stopped and outputs cut. Clear the fault and reset the emergency stop button."));
            }
            else
            {
                UiNotifier.Info(Loc.T("MsgEmergencyStopReset",
                    "Emergency stop button reset. You can start the test again."));
            }
        }));
    }
}
