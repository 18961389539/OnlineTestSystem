using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.Services;

public sealed record TestResultSaveOutcome(
    bool Persisted,
    ShiftStatistics? Statistics,
    int PendingCount,
    Exception? Error);

/// <summary>
/// 测试结果提交、失败队列、补存、质量扫描和打印都在这里，避免 MainViewModel
/// 同时承担测试 UI 状态与结果基础设施编排。
/// </summary>
public sealed class TestResultCoordinator
{
    private readonly OnlineTestRepository _repo;
    private readonly PendingTestRecordStore? _pendingStore;
    private readonly LabelPrintService? _labelPrinter;
    private readonly QualityAlertService? _alerts;

    public TestResultCoordinator(
        OnlineTestRepository repo,
        PendingTestRecordStore? pendingStore = null,
        LabelPrintService? labelPrinter = null,
        QualityAlertService? alerts = null)
    {
        _repo = repo;
        _pendingStore = pendingStore;
        _labelPrinter = labelPrinter;
        _alerts = alerts;
    }

    public async Task<TestResultSaveOutcome> SaveAsync(
        TestRecord record,
        string shiftSerialNumber,
        CancellationToken ct = default)
    {
        try
        {
            await _repo.SaveShiftSerialNumberAsync(shiftSerialNumber, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to persist shift SN before saving TestRecord {RecId}", record.RecId);
        }

        try
        {
            var statistics = await _repo.RecordTestResultAndUpdateStatsAsync(record, ct);
            return new TestResultSaveOutcome(true, statistics, 0, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to persist TestRecord {RecId} (barcode {Barcode})", record.RecId, record.Sn);
            int pending = await TryEnqueueAsync(record, ct);
            return new TestResultSaveOutcome(false, null, pending, ex);
        }
    }

    public async Task<PendingReplayResult> ReplayAsync(CancellationToken ct = default)
    {
        if (_pendingStore == null)
            return new PendingReplayResult(0, 0, null);

        return await _pendingStore.ReplayAsync(
            record => _repo.RecordTestResultAndUpdateStatsAsync(record, ct),
            ct);
    }

    /// <summary>测试落库后的自动扫描：只要计数，不需要把预警列表拉回界面。</summary>
    public async Task<QualityAlertScanCounts?> ScanQualityAlertsAsync(
        QualityQuery query,
        CancellationToken ct = default)
        => _alerts == null ? null : await _alerts.ScanAsync(query, ct: ct);

    public async Task<QualityAlertSummary?> GetAlertSummaryAsync(CancellationToken ct = default)
        => _alerts == null ? null : await _alerts.GetSummaryAsync(ct);

    public bool QueueLabel(TestRecord record, LabelOptions options, Action<string> onError)
    {
        if (_labelPrinter == null) return false;
        _labelPrinter.PrintInBackground(record, options, onError);
        return true;
    }

    private async Task<int> TryEnqueueAsync(TestRecord record, CancellationToken ct)
    {
        if (_pendingStore == null) return 0;
        try
        {
            await _pendingStore.EnqueueAsync(record, ct);
            return _pendingStore.Count();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to queue TestRecord {RecId} for retry", record.RecId);
            return 0;
        }
    }
}
