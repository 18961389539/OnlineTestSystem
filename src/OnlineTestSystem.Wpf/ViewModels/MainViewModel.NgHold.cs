using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的「判定项 NG 停机待人工确认」部分（partial 拆分）。
/// 界面状态由引擎快照的 Phase 推导；两个确认动作只负责把操作员选择交给引擎的等待门闩，
/// 由引擎线程继续后续步骤或收尾落库，避免界面自行改动测试状态机。
/// </summary>
public partial class MainViewModel
{
    /// <summary>最近一帧快照的「NG 停机后是否还有剩余步骤」。</summary>
    private bool _canContinueAfterNgHold;

    /// <summary>测试中途判定 NG 已停机，正在等待操作员确认。</summary>
    public bool IsNgHoldPending => CurrentPhase == TestPhase.WaitingNgConfirm;

    /// <summary>NG 停机时仍存在未执行步骤，「继续剩余步骤」才可用。</summary>
    public bool CanContinueAfterNgHold => IsNgHoldPending && _canContinueAfterNgHold;

    [RelayCommand]
    private void ContinueAfterNgHold()
    {
        // 没有剩余步骤时「继续」没有意义（按钮也会禁用），守卫与按钮可用性同源。
        if (!CanContinueAfterNgHold) return;
        _engine.ContinueAfterNgHold();
    }

    [RelayCommand]
    private void EndTestAsNgAfterHold()
    {
        if (!IsNgHoldPending) return;
        _engine.EndTestAsNgAfterHold();
    }
}
