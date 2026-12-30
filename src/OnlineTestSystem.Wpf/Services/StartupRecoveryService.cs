using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>启动恢复报告：结果补存事实 + 磁盘保障状态。</summary>
public sealed record StartupRecoveryReport(
    ResultRecoveryReport Results,
    DiskSpaceAssessment DiskSpace);

/// <summary>
/// 启动恢复编排：在硬件连接之前执行，保证任何恢复动作都不触碰设备。
///
/// 顺序：先补存结果，再评估磁盘，最后把「未完成测试」作为事实交给界面提示。
/// 这里刻意不调用 HardwareManager / TestEngine：断电后的气缸与供电状态未知，
/// 自动复位可能让夹具在无人确认时动作，属于安全红线。
/// </summary>
public sealed class StartupRecoveryService
{
    private readonly ResultRecoveryService _results;
    private readonly DiskSpaceGuard _disk;

    public StartupRecoveryService(ResultRecoveryService results, DiskSpaceGuard disk)
    {
        _results = results;
        _disk = disk;
    }

    public async Task<StartupRecoveryReport> RunAsync(CancellationToken ct = default)
    {
        ResultRecoveryReport results;
        try
        {
            results = await _results.RecoverAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Startup result recovery failed");
            results = new ResultRecoveryReport(
                PendingSaved: 0,
                PendingRemaining: 0,
                PendingError: ex.Message,
                JournalRecordsRecovered: 0,
                JournalAlreadyPersisted: 0,
                IncompleteTests: Array.Empty<Core.Services.TestRunJournalEntry>(),
                ResultPendingTests: Array.Empty<Core.Services.TestRunJournalEntry>(),
                Error: ex.Message);
        }

        // DriveInfo 是同步调用；放在启动阶段执行一次，不进入测试循环。
        return new StartupRecoveryReport(results, _disk.Assess());
    }
}