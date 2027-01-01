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
/// 测试完成时冻结的展示快照：只用于异步刷新界面，不参与落库与放行判定。
/// 携带 RecId / Sn 供批次校验和「只在条码仍是本台产品时清空」判断。
/// </summary>
public sealed record TestCompletedUiSnapshot(
    string RecId,
    string Sn,
    string Result,
    int OkCount,
    int NgCount,
    double Yield);

/// <summary>
/// MainViewModel 的测试完成与补存部分（partial 拆分，主文件为 MainViewModel.cs）。
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// 测试批次号：每次开测与每次完成递增。延迟执行的完成态 UI 更新只有在批次号未变时才应用，
    /// 防止上一台产品的迟到更新覆盖下一台产品的结果或清空下一台已经扫描的条码。
    /// </summary>
    private long _testUiBatchId;

    /// <summary>
    /// 业务侧保存失败标记：不依赖 UI 线程更新，供下一台开测守卫（AugmentStartContext）立即读取。
    /// 真正的错误文案仍走异步 UI 刷新，但业务判断不能等界面排空。
    /// </summary>
    private volatile bool _saveFailurePending;

    private int _saveFailureRevision;
    private int _appliedSaveFailureRevision;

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

    internal async Task OnTestCompletedAsync(TestRecord record)
    {
        // 每台产品完成都开启新的 UI 批次：更早排队的完成态更新会被丢弃。
        long batchId = Interlocked.Increment(ref _testUiBatchId);
        var snapshot = new TestCompletedUiSnapshot(
            record.RecId, record.Sn, record.TestValue, 0, 0, 0);

        if (IsMockMode)
        {
            SetRecordSaveStatus(record.RecId, DataSaveStatus.Pending);
            // Mock 模式绝不写测试记录与产量统计：
            // 否则产线忘记关模拟，操作工点一下就能「测」出 OK/NG 并污染真实数据与良率。
            Log.Warning("Mock mode active: TestRecord {RecId} NOT persisted (result={Result})", record.RecId, record.TestValue);
            // 模拟台架测试完成后自动断电归位，方便下一次演示。
            // 硬件状态属于业务流程，先于 UI 更新完成；其余展示走异步发布。
            _hw.MockState.CleanerPoweredOn = false;
            PublishCompletionUi(batchId, () => ApplyMockCompletionUi(snapshot, record));
            return;
        }

        // 「保存中」只是展示状态，异步刷新，不阻塞主记录落库。
        PublishCompletionUi(batchId, () => ResultPersistenceStatus = ResultSaveState.Pending);

        var outcome = await _results.SaveAsync(record, _activeShiftSerialNumber ?? SerialNumber);
        // 真实落库结果立即登记，供引擎在回调结束后交给 IProductReleasePolicy 评估是否放行。
        SetRecordSaveStatus(record.RecId, outcome.Persisted ? DataSaveStatus.Saved : DataSaveStatus.Failed);

        if (outcome.Persisted && outcome.Statistics != null)
        {
            var statistics = outcome.Statistics;
            var savedSnapshot = snapshot with
            {
                OkCount = statistics.OkNum,
                NgCount = statistics.NgNum,
                Yield = statistics.OkPercent
            };

            // 标签打印不依赖 UI 线程：落库成功后立即入队一次，再进入放行判断，
            // 避免 UI 阻塞导致漏打/晚打，也不放在按批次丢弃的展示更新里。
            try
            {
                TryAutoPrintLabel(record);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to queue auto label print for {RecId}", record.RecId);
            }

            PublishCompletionUi(
                batchId,
                () => ApplySavedCompletionUi(savedSnapshot, record, statistics.SerialNumber));

            // 本次写成功说明库很可能已恢复：顺手把之前积压的记录补掉。
            TrackBackgroundTask(ReplayPendingRecordsAsync());

            // 主动预警：记录落库后做一次（幂等的）SPC 扫描，发现新的异常就提醒，不阻塞测试流程。
            TrackBackgroundTask(ScanQualityAlertsAsync(record.ModelName));
        }
        else
        {
            // 业务侧失败标记同步置位，下一台开测守卫无需等待 UI 刷新即可看到。
            _saveFailurePending = true;
            int failureRevision = Interlocked.Increment(ref _saveFailureRevision);
            PublishSaveFailureUi(
                batchId, failureRevision, record.RecId, record.Sn, record.TestValue, outcome.PendingCount);

            // 库写失败且待补存文件也没落成：此时结果没有任何可靠落点。
            // 必须把异常抛回 TestEngine，让 ResultPending Journal 保留完整结果快照，
            // 下一次启动由 ResultRecoveryService 重新入队，而不是把这条记录静默丢掉。
            if (outcome.PendingCount == 0)
                throw new InvalidOperationException(
                    $"TestRecord {record.RecId} could not be saved and could not be queued for retry.");
        }
    }

    /// <summary>异步发布当前测试批次的展示更新；批次已过期则整段丢弃，避免旧结果覆盖新结果。</summary>
    private void PublishCompletionUi(long batchId, Action apply)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;

        try
        {
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (Volatile.Read(ref _testUiBatchId) != batchId) return;
                    apply();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to apply test completion UI update");
                }
            }));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to queue test completion UI update");
        }
    }

    private void ApplyMockCompletionUi(TestCompletedUiSnapshot snapshot, TestRecord record)
    {
        LastBarcode = snapshot.Sn;
        UpdateLastTestFromRecord(record);
        ClearBarcodeAfterCompletion(snapshot);
        _completionStepMessage = Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved");
        StepMessage = _completionStepMessage;
        ResultPersistenceStatus = ResultSaveState.Mock;
        IsMockPoweredOn = _hw.MockState.CleanerPoweredOn;
        UiNotifier.Info(Loc.T("MsgMockNotSaved", "MOCK MODE - result NOT saved"));
    }

    private void ApplySavedCompletionUi(
        TestCompletedUiSnapshot snapshot, TestRecord record, string serialNumber)
    {
        ApplyCompletionStats(snapshot, serialNumber);
        LastBarcode = snapshot.Sn;
        UpdateLastTestFromRecord(record);
        ClearBarcodeAfterCompletion(snapshot);
        _completionStepMessage = Loc.T("MsgDataSaveOk", "Data Save OK");
        StepMessage = _completionStepMessage;
        ResultPersistenceStatus = ResultSaveState.Saved;
        UiNotifier.Success($"{snapshot.Sn} · {snapshot.Result}");
    }

    private void ApplyCompletionStats(TestCompletedUiSnapshot snapshot, string serialNumber)
    {
        if (!string.IsNullOrEmpty(serialNumber))
            SerialNumber = serialNumber;
        int total = snapshot.OkCount + snapshot.NgCount;
        TotalNum = total.ToString();
        OkNum = snapshot.OkCount.ToString();
        NgNum = snapshot.NgCount.ToString();
        OkPercent = total > 0 ? $"{snapshot.Yield}%" : "—";
        UseBarcode = ActiveModel.UseBarcode;
    }

    /// <summary>
    /// 只有输入框里仍是刚完成这台产品的条码时才清空；操作员已经扫描下一台条码时必须保留。
    /// </summary>
    private void ClearBarcodeAfterCompletion(TestCompletedUiSnapshot snapshot)
    {
        string current = BarcodeInput?.Trim() ?? string.Empty;
        if (current.Length == 0)
        {
            if (!string.Equals(BarcodeInput, string.Empty, StringComparison.Ordinal))
                BarcodeInput = string.Empty;
            return;
        }

        string completed = snapshot.Sn?.Trim() ?? string.Empty;
        if (completed.Length > 0 && string.Equals(current, completed, StringComparison.Ordinal))
            BarcodeInput = string.Empty;
    }

    /// <summary>
    /// 发布保存失败展示：持久告警（RecordSaveError）与就绪灯不受测试批次影响，必须保留；
    /// 当前流程的提示类状态按批次应用，避免旧失败提示盖住新一台的测试状态。
    /// </summary>
    private void PublishSaveFailureUi(
        long batchId, int failureRevision, string recId, string sn, string result, int pendingCount)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;

        try
        {
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    // 保存故障独立于实时流程提示，后续测试成功也不能掩盖之前未保存的记录。
                    if (failureRevision >= Volatile.Read(ref _appliedSaveFailureRevision))
                    {
                        Volatile.Write(ref _appliedSaveFailureRevision, failureRevision);
                        RecordSaveError = pendingCount > 0
                            ? Loc.F(
                                "MsgRecordQueued",
                                "Record {0} | Barcode: {1} | Measurement: {2} could not be saved and is queued for retry ({3} pending).",
                                recId, sn, result, pendingCount)
                            : Loc.F(
                                "MsgRecordSaveFailed",
                                "Last unsaved record: {0} | Barcode: {1} | Measurement: {2}. Save failed. Contact an administrator and check the logs.",
                                recId, sn, result);
                    }

                    // 落库失败会进待补存队列：就绪灯的「待处理队列」立刻要变
                    RefreshPendingCount();
                    RefreshReadiness();

                    if (Volatile.Read(ref _testUiBatchId) != batchId) return;
                    _completionStepMessage = Loc.T("MsgDataSaveFail", "Data Save Fail");
                    StepMessage = _completionStepMessage;
                    ResultPersistenceStatus = ResultSaveState.Failed;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to apply save failure UI state");
                }
            }));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to queue save failure UI state");
        }
    }

    /// <summary>
    /// 测试落库后触发一次主动质量预警扫描（仅覆盖近 7 天与当前机型）。
    /// 扫描是幂等的，只有真正新开/复现的预警才提示，避免每条记录都弹提示。
    /// 按机型节流：同机型最多每 60 秒扫一次，且同一时刻只允许一个扫描在跑。
    /// </summary>
    private async Task ScanQualityAlertsAsync(string? modelName)
    {
        // 原始数据后台积压较高时先保住主记录与明细写入，自动 SPC 扫描（非必要统计）暂缓。
        if (_engine.ShouldDeferNonEssentialTasks)
        {
            Log.Debug("Quality alert scan deferred: raw data backlog is high");
            return;
        }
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

        // 扫码/录入的 SN 合格且工位处于可启动状态时，自动走统一启动入口开测（与「开始测试」按钮/F9 同一路径）；
        // 但启用“待机产品接入检测自动开测”后，扫码只登记并确认 SN，需等检测到产品插入（ZWD415 电流）再自动开测。
        // SN 不合格时不尝试启动，由条码状态与动作卡提示重新扫码。
        bool waitForProductInsertion = RuntimeSettings.EnableStandbyProductDetection && !IsManualTestMode;
        if (UseBarcode && CanStartTest && !waitForProductInsertion)
            RequestStart();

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
            _saveFailurePending = false;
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
            if (result.Saved > 0 && result.Remaining == 0)
                _saveFailurePending = false;
            if (result.Remaining > 0)
                _saveFailurePending = true;

            if (result.Saved > 0)
            {
                Log.Information("Replayed {Saved} pending test record(s); {Remaining} remaining",
                    result.Saved, result.Remaining);

                var stats = await _repo.GetShiftStatisticsAsync();
                await InvokeOnUiAsync(() =>
                {
                    RefreshPendingCount();
                    RefreshReadiness();
                    ApplyStats(stats);
                    if (result.Remaining == 0) RecordSaveError = string.Empty;
                    if (result.Remaining > 0)
                    {
                        RecordSaveError = Loc.F(
                            "MsgRecordQueuePending",
                            "{0} test result(s) are waiting to be saved. They will be retried automatically.",
                            result.Remaining);
                    }
                });
            }
            else
            {
                if (result.Error != null)
                {
                    Log.Warning(result.Error, "Pending test record replay failed; {Remaining} record(s) left",
                        result.Remaining);
                }

                await InvokeOnUiAsync(() =>
                {
                    RefreshPendingCount();
                    RefreshReadiness();
                    if (result.Remaining > 0)
                    {
                        RecordSaveError = Loc.F(
                            "MsgRecordQueuePending",
                            "{0} test result(s) are waiting to be saved. They will be retried automatically.",
                            result.Remaining);
                    }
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

    /// <summary>在 UI 线程执行展示更新并等待完成；无 Application 时（部分单测）安全跳过。</summary>
    private static Task InvokeOnUiAsync(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return Task.CompletedTask;
        return dispatcher.InvokeAsync(action).Task;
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

    private void OnRawDataPersistenceFailed(string message)
    {
        _saveFailurePending = true;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        try
        {
            dispatcher.BeginInvoke(new Action(() =>
            {
                RecordSaveError = Loc.F(
                    "MsgRawDataPersistenceFailed",
                    "Raw data save failed: {0}. Data is retained for recovery.",
                    message);
                RefreshPendingCount();
                RefreshReadiness();
            }));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to queue raw-data persistence failure UI");
        }
    }
}
