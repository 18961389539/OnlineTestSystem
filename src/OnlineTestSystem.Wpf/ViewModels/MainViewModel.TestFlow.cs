using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的测试完成与补存部分（partial 拆分，主文件为 MainViewModel.cs）。
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// 自动 SPC 预警扫描的节流窗口。每台测试完成都会触发一次，而一次扫描要拉近 7 天记录、
    /// 逐机型逐测量项重建控制线；生产节拍快时逐台全量扫会反复占用数据库和 CPU。
    /// 同一机型在窗口内只扫一次，窗口内再来的触发直接跳过（下一次会带上最新记录）；
    /// 手动「立即扫描」在质量页走 EvaluateAsync，不受这里节流影响。
    /// </summary>
    private static readonly TimeSpan AlertScanMinInterval = TimeSpan.FromSeconds(60);

    private readonly object _alertScanGate = new();
    private readonly Dictionary<string, AlertScanState> _alertScans = new(StringComparer.OrdinalIgnoreCase);

    private sealed class AlertScanState
    {
        public bool InFlight;
        public DateTime LastStartedUtc;
    }

    private async Task OnTestCompletedAsync(TestRecord record)
    {
        if (IsMockMode)
        {
            _recordSaveResults[record.RecId] = DataSaveStatus.Pending;
            // Mock 模式绝不写测试记录与产量统计：
            // 否则产线忘记关模拟，操作工点一下就能「测」出 OK/NG 并污染真实数据与良率。
            Log.Warning("Mock mode active: TestRecord {RecId} NOT persisted (result={Result})", record.RecId, record.TestValue);
            Application.Current?.Dispatcher.Invoke(() =>
            {
                LastBarcode = record.Sn;
                UpdateLastTestFromRecord(record);
                BarcodeInput = string.Empty;
                _completionStepMessage = Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Mock;
                // 模拟台架测试完成后自动断电归位，方便下一次演示
                _hw.MockState.CleanerPoweredOn = false;
                IsMockPoweredOn = false;
                UiNotifier.Info(Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved"));
            });
            return;
        }

        Application.Current?.Dispatcher.Invoke(() =>
            ResultPersistenceStatus = ResultSaveState.Pending);
        var outcome = await _results.SaveAsync(record, _activeShiftSerialNumber ?? SerialNumber);
        // 真实落库结果立即登记，供引擎在回调结束后交给 IProductReleasePolicy 评估是否放行。
        _recordSaveResults[record.RecId] = outcome.Persisted ? DataSaveStatus.Saved : DataSaveStatus.Failed;
        if (outcome.Persisted && outcome.Statistics != null)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ApplyStats(outcome.Statistics);
                LastBarcode = record.Sn;
                UpdateLastTestFromRecord(record);
                BarcodeInput = string.Empty;
                _completionStepMessage = Loc.T("MsgDataSaveOk", "Data Save OK");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Saved;
                UiNotifier.Success($"{record.Sn} · {record.TestValue}");
                TryAutoPrintLabel(record);
            });

            // 本次写成功说明库很可能已恢复：顺手把之前积压的记录补掉。
            TrackBackgroundTask(ReplayPendingRecordsAsync());

            // 主动预警：记录落库后做一次（幂等的）SPC 扫描，发现新的异常就提醒，不阻塞测试流程。
            TrackBackgroundTask(ScanQualityAlertsAsync(record.ModelName));
        }
        else
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                // 保存故障独立于实时流程提示，后续测试成功也不能掩盖之前未保存的记录。
                RecordSaveError = outcome.PendingCount > 0
                    ? Loc.F(
                        "MsgRecordQueued",
                        "Record {0} | Barcode: {1} | Measurement: {2} could not be saved and is queued for retry ({3} pending).",
                        record.RecId, record.Sn, record.TestValue, outcome.PendingCount)
                    : Loc.F(
                        "MsgRecordSaveFailed",
                        "Last unsaved record: {0} | Barcode: {1} | Measurement: {2}. Save failed. Contact an administrator and check the logs.",
                        record.RecId, record.Sn, record.TestValue);
                _completionStepMessage = Loc.T("MsgDataSaveFail", "Data Save Fail");
                StepMessage = _completionStepMessage;
                ResultPersistenceStatus = ResultSaveState.Failed;
                // 落库失败会进待补存队列：就绪灯的「待处理队列」立刻要变
                RefreshPendingCount();
                RefreshReadiness();
            });

            // 库写失败且待补存文件也没落成：此时结果没有任何可靠落点。
            // 必须把异常抛回 TestEngine，让 ResultPending Journal 保留完整结果快照，
            // 下一次启动由 ResultRecoveryService 重新入队，而不是把这条记录静默丢掉。
            if (outcome.PendingCount == 0)
                throw new InvalidOperationException(
                    $"TestRecord {record.RecId} could not be saved and could not be queued for retry.");
        }
    }

    /// <summary>
    /// 测试落库后触发一次主动质量预警扫描（仅覆盖近 7 天与当前机型）。
    /// 扫描是幂等的，只有真正新开/复现的预警才提示，避免每条记录都弹提示。
    /// 按机型节流：同机型最多每 60 秒扫一次，且同一时刻只允许一个扫描在跑。
    /// </summary>
    private async Task ScanQualityAlertsAsync(string? modelName)
    {
        if (!TryBeginAlertScan(modelName)) return;

        try
        {
            var query = new QualityQuery(
                From: DateTime.Today.AddDays(-6),
                To: DateTime.Today,
                ModelName: string.IsNullOrWhiteSpace(modelName) ? null : modelName,
                LineNum: null,
                GroupBy: QualityGroupBy.Day);

            var result = await _results.ScanQualityAlertsAsync(query);
            if (result == null || !result.HasNew) return;

            var summary = await _results.GetAlertSummaryAsync();
            if (summary == null) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            // 用 InvokeAsync 而不是同步 Invoke：测试完成的后台任务不该被 UI 线程的
            // 一次布局/对话框阻塞住（Invoke 在 UI 忙时会一直等）。
            await dispatcher.InvokeAsync(() =>
            {
                if (summary.OpenCritical > 0)
                    UiNotifier.Warning(Loc.F("QaAlertNewCritical",
                        "Quality alert: {0} new issue(s) detected, {1} critical. Check the Quality page.",
                        result.Created, summary.OpenCritical));
                else
                    UiNotifier.Info(Loc.F("QaAlertNew",
                        "Quality alert: {0} new watch item(s) detected.", result.Created));
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Auto quality alert scan failed");
        }
        finally
        {
            EndAlertScan(modelName);
        }
    }

    private bool TryBeginAlertScan(string? modelName)
    {
        string key = modelName?.Trim() ?? string.Empty;
        var now = DateTime.UtcNow;
        lock (_alertScanGate)
        {
            if (!_alertScans.TryGetValue(key, out var state))
            {
                state = new AlertScanState();
                _alertScans[key] = state;
            }
            if (state.InFlight) return false;
            if (state.LastStartedUtc != default && now - state.LastStartedUtc < AlertScanMinInterval) return false;
            state.InFlight = true;
            state.LastStartedUtc = now;
            return true;
        }
    }

    private void EndAlertScan(string? modelName)
    {
        string key = modelName?.Trim() ?? string.Empty;
        lock (_alertScanGate)
        {
            if (_alertScans.TryGetValue(key, out var state)) state.InFlight = false;
        }
    }

    /// <summary>确认扫码或输入条码：清理首尾空白并标记为可被下一次扫码直接替换。</summary>
    public bool ConfirmBarcodeInput()
    {
        if (IsTesting) return false;
        string trimmed = BarcodeInput.Trim();
        if (trimmed.Length == 0)
        {
            BarcodeInput = string.Empty;
            IsBarcodeConfirmed = false;
            return false;
        }

        if (!string.Equals(BarcodeInput, trimmed, StringComparison.Ordinal))
            BarcodeInput = trimmed;

        IsBarcodeConfirmed = true;
        return true;
    }

    [RelayCommand]
    private void ClearBarcode()
    {
        if (IsTesting) return;
        BarcodeInput = string.Empty;
        IsBarcodeConfirmed = false;
    }

    [RelayCommand]
    private async Task RetryPendingSaveAsync()
    {
        await ReplayPendingRecordsAsync();
        // 若当前测试台产品之前因保存失败未放行，补存落库后按统一策略重新评估（不会豁免其他禁止项）。
        await TryReleaseCurrentAfterSaveRetryAsync();
        if (!HasRecordSaveError)
        {
            if (ResultPersistenceStatus == ResultSaveState.Failed)
                ResultPersistenceStatus = ResultSaveState.Saved;
            UiNotifier.Success(Loc.T("MsgPendingSavedSuccess", "Pending test records were saved."));
        }
        else
        {
            UiNotifier.Warning(RecordSaveError);
        }
    }

    /// <summary>补存队列重放。用信号量避免启动补存与测试成功后的补存同时跑。</summary>
    private async Task ReplayPendingRecordsAsync()
    {
        if (!_pendingReplayGate.Wait(0)) return;

        try
        {
            var result = await _results.ReplayAsync();
            RefreshPendingCount();
            RefreshReadiness();

            if (result.Saved > 0)
            {
                Log.Information("Replayed {Saved} pending test record(s); {Remaining} remaining",
                    result.Saved, result.Remaining);

                var stats = await _repo.GetShiftStatisticsAsync();
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    ApplyStats(stats);
                    if (result.Remaining == 0) RecordSaveError = string.Empty;
                });
            }
            else if (result.Error != null)
            {
                Log.Warning(result.Error, "Pending test record replay failed; {Remaining} record(s) left",
                    result.Remaining);
            }

            if (result.Remaining > 0)
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    RecordSaveError = Loc.F(
                        "MsgRecordQueuePending",
                        "{0} test result(s) are waiting to be saved. They will be retried automatically.",
                        result.Remaining);
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Pending test record replay failed");
        }
        finally
        {
            _pendingReplayGate.Release();
        }
    }

    /// <summary>
    /// 自动打印标签：未配置打印机时静默跳过——产线不能因为没配打印机就在每台产品后弹框。
    /// 打印在独立 STA 线程执行，打印机脱机也不会阻塞下一次测试。
    /// </summary>
    private void TryAutoPrintLabel(TestRecord record)
    {
        // 自动打印与标签尺寸都随配方走：不同机型可以用不同规格的标签。
        if (!ActiveModel.AutoPrintLabel) return;

        // 演练不打印：标签是有物理成本的，而且贴上机台就成了"看起来真的测过"的证据
        if (Training.IsActive)
        {
            Log.Information("Auto print skipped: training session active");
            return;
        }
        if (string.IsNullOrWhiteSpace(RuntimeSettings.LabelPrinterName)) return;

        bool queued = _results.QueueLabel(
            record,
            LabelOptions.From(RuntimeSettings.LabelPrinterName, ActiveModel.LabelWidthMm, ActiveModel.LabelHeightMm),
            error => Log.Warning("Auto label print failed for {RecId}: {Error}", record.RecId, error));
        if (!queued) return;

        if (_audit != null)
            TrackBackgroundTask(_audit.LogAsync(AuditActions.PrintLabel, record.RecId,
                detail: $"{record.Sn} · {record.ModelName} · {record.TestValue}"));
    }

    [RelayCommand]
    private async Task ResetStatsAsync()
    {
        if (IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgResetBlockedTesting", "测试进行中，无法清零统计。"));
            return;
        }

        // 清零整班产量不可撤销：必须由视图层完成二次确认 + 权限校验。
        // 未注入处理器时（如单测）保持原行为，不阻断自动化流程。
        if (ConfirmResetHandler != null && !await ConfirmResetHandler())
            return;

        var before = await _repo.GetShiftStatisticsAsync();
        var stats = await _repo.ResetShiftStatisticsAsync();
        ApplyStats(stats);

        if (_audit != null)
            await _audit.LogAsync(AuditActions.ResetShiftStatistics, "shift_statistics", before: before, after: stats);
    }

    public Task SaveSerialNumberAsync()
        => _repo.SaveShiftSerialNumberAsync(SerialNumber);
}
