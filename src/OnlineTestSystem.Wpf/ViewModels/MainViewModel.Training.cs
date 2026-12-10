using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的培训演练部分（partial 拆分，主文件为 MainViewModel.cs）。
/// <para>
/// 演练的实现方式刻意"借用"既有路径：把设置里的 <c>UseMockHardware</c> 在<b>内存中</c>改成 true，
/// 再走一次正常的「重建配置 + 重连硬件」流程。这样演练与真实运行共用同一条代码路径，
/// 不会出现"演练能跑、上了产线不能跑"的分叉；也不需要为演练写第二套硬件切换。
/// </para>
/// <para>
/// 不写库是关键：退出演练时重新从数据库读一次设置，真实模式自然就回来了。
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>演练会话状态。界面直接绑定它（横幅、剧本卡）。</summary>
    public TrainingSession Training { get; } = new();

    /// <summary>
    /// 入口是否可用：需要「培训演练」权限（仅管理员）、当前没有在测、且尚未处于演练中。
    /// 测试进行中不允许切模式——中途把硬件换成 Mock 会让上一条真实测试的读数变成伪造的。
    /// </summary>
    public bool CanStartTraining => !Training.IsActive && !IsTesting && HasRolePermission(AppPermission.TrainingMode);

    /// <summary>演练横幅上的「退出演练」是否可用。</summary>
    public bool CanExitTraining => Training.IsActive && !IsTesting;

    /// <summary>进入演练：先置位，再重建配置与硬件，使 Mock 真正生效（而不是只改界面标志）。</summary>
    public async Task<bool> EnterTrainingAsync()
    {
        if (!CanStartTraining) return false;

        Training.Enter();
        NotifyTrainingStateChanged();
        Log.Warning("Training session started by {User}", SessionUserText);

        await ResyncHardwareModeAsync();

        // 「这一段时间没有真实产出」必须留证据：否则日后对账没人解释得清产量缺口。
        if (_audit != null)
        {
            await _audit.LogAsync(
                AuditActions.StartTrainingSession,
                "training_session",
                detail: Loc.T("AuditTrainingStarted", "Training session started - hardware switched to mock, results are not stored."));
        }

        return true;
    }

    /// <summary>退出演练：恢复到数据库里的真实设置。</summary>
    public async Task ExitTrainingAsync()
    {
        if (!CanExitTraining) return;

        Training.Exit();
        NotifyTrainingStateChanged();
        Log.Information("Training session ended");

        await ResyncHardwareModeAsync();

        if (_audit != null)
        {
            await _audit.LogAsync(
                AuditActions.EndTrainingSession,
                "training_session",
                detail: Loc.T("AuditTrainingEnded", "Training session ended - hardware restored to the saved configuration."));
        }
    }

    /// <summary>
    /// 按当前 <see cref="RuntimeSettings"/> 重新接一遍硬件。进入与退出演练都走它：
    /// Mock 与否只体现在 <c>HardwareManager.ApplySettingsAsync</c> 的入参上，
    /// 光改界面标志是骗自己的。
    /// </summary>
    private async Task ResyncHardwareModeAsync()
    {
        await _runtime.PauseAsync();

        // ReloadConfigurationAsync 里会在演练期间把 UseMockHardware 覆盖成 true
        await ReloadConfigurationAsync();

        var errors = await _runtime.StartAsync(
            new TestRuntimeConfiguration(RuntimeSettings, ActiveModel, _amend3a, _amend3b));

        IsLiveElectricAvailable = null;
        LastMeterUpdateText = Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateHardwareWarning(errors);
        RefreshReadiness();
    }

    private void NotifyTrainingStateChanged()
    {
        OnPropertyChanged(nameof(CanStartTraining));
        OnPropertyChanged(nameof(CanExitTraining));
    }
}
