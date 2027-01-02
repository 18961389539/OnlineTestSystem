using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的产品放行四维状态部分（partial 拆分）。
/// 四个维度独立展示、独立更新：测量判定、测试有效性、数据保存、产品放行。
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// 保存状态只属于「当前测试上下文」：引擎仅在测试收尾与手动补存后的重新放行时查询当前记录。
    /// 用不可变单槽整体替换，不再按 RecId 累积条目（长期运行内存恒定），
    /// 读取无需加锁，也不会出现提前删除导致的查询为 null。
    /// </summary>
    private sealed record RecordSaveStatusEntry(string RecId, DataSaveStatus Status);

    private RecordSaveStatusEntry? _currentRecordSaveStatus;

    internal void SetRecordSaveStatus(string recId, DataSaveStatus status)
        => Volatile.Write(ref _currentRecordSaveStatus, new RecordSaveStatusEntry(recId, status));

    internal DataSaveStatus? GetRecordSaveStatus(string recId)
    {
        var entry = Volatile.Read(ref _currentRecordSaveStatus);
        return entry is not null && string.Equals(entry.RecId, recId, StringComparison.Ordinal)
            ? entry.Status
            : null;
    }

    /// <summary>
    /// 补存成功后把当前记录提升为已保存；若上下文已被下一台测试替换或清空则不做任何事，
    /// 避免上一台产品的补存结果覆盖新产品的保存状态。
    /// </summary>
    private void PromoteCurrentRecordSaveStatus(string recId)
    {
        var entry = Volatile.Read(ref _currentRecordSaveStatus);
        if (entry is null || !string.Equals(entry.RecId, recId, StringComparison.Ordinal))
            return;
        Volatile.Write(ref _currentRecordSaveStatus, entry with { Status = DataSaveStatus.Saved });
    }

    /// <summary>新测试开始时释放上一台测试上下文；历史记录无需保留。</summary>
    internal void ClearRecordSaveStatus()
        => Volatile.Write(ref _currentRecordSaveStatus, null);

    [ObservableProperty] private TestValidity _testValidityStatus = TestValidity.PendingReview;
    [ObservableProperty] private ReleaseDecision _productReleaseDecision = ReleaseDecision.Forbidden;
    [ObservableProperty] private ReleaseDeviceStatus _productDeviceStatus = ReleaseDeviceStatus.Normal;
    [ObservableProperty] private string _releaseReasonCode = ReleaseReasonCodes.MeasurementNotJudged;

    /// <summary>与测试引擎共用同一个放行策略实例，保证界面说明与物理放行完全一致。</summary>
    public IProductReleasePolicy ReleasePolicy => _engine.ReleasePolicy;

    /// <summary>是否允许使用过期标定（默认 false；来自 appsettings.json 的 Release:AllowExpiredCalibration）。</summary>
    public bool AllowExpiredCalibration
    {
        get => _engine.AllowExpiredCalibration;
        set => _engine.AllowExpiredCalibration = value;
    }

    public string MeasurementJudgementText => OverallStatus switch
    {
        JudgementStatus.Ok => "OK",
        JudgementStatus.Ng => "NG",
        _ => Loc.T("ReleaseMeasureNotJudged", "未判定")
    };

    public string TestValidityText => TestValidityStatus switch
    {
        TestValidity.Valid => Loc.T("ReleaseValidityValid", "有效"),
        TestValidity.Invalid => Loc.T("ReleaseValidityInvalid", "无效"),
        _ => Loc.T("ReleaseValidityPending", "待复核")
    };

    public string DataSaveStatusText => ResultPersistenceStatus switch
    {
        ResultSaveState.Saved => Loc.T("ReleaseSaveSaved", "已保存"),
        ResultSaveState.Failed => Loc.T("ReleaseSaveFailed", "保存失败"),
        _ => Loc.T("ReleaseSavePending", "待保存")
    };

    public string ProductDeviceStatusText => ProductDeviceStatus switch
    {
        ReleaseDeviceStatus.Normal => Loc.T("ReleaseDeviceNormal", "正常"),
        ReleaseDeviceStatus.OutputUnknown => Loc.T("ReleaseDeviceOutputUnknown", "输出未知"),
        _ => Loc.T("ReleaseDeviceFault", "异常")
    };

    public string ProductReleaseText => ProductReleaseDecision switch
    {
        ReleaseDecision.Allowed => Loc.T("ReleaseDecisionAllowed", "允许放行"),
        ReleaseDecision.ManualReview => Loc.T("ReleaseDecisionManual", "待人工处理"),
        _ => Loc.T("ReleaseDecisionForbidden", "禁止放行")
    };

    public bool IsProductReleased => ProductReleaseDecision == ReleaseDecision.Allowed;

    public string ReleaseReasonText => DescribeReleaseReason(ReleaseReasonCode);

    private static string DescribeReleaseReason(string reasonCode) => reasonCode switch
    {
        ReleaseReasonCodes.Allowed => Loc.T("ReleaseReasonAllowed", "测量合格、数据已保存且设备正常，允许放行。"),
        ReleaseReasonCodes.MeasurementNg => Loc.T("ReleaseReasonMeasurementNg", "测量判定 NG，禁止放行。"),
        ReleaseReasonCodes.MeasurementNotJudged => Loc.T("ReleaseReasonMeasurementNotJudged", "测量尚未完成判定，禁止放行。"),
        ReleaseReasonCodes.DeviceNotNormal => Loc.T("ReleaseReasonDeviceNotNormal", "设备输出状态未知或异常，禁止放行。"),
        ReleaseReasonCodes.SimulationTest => Loc.T("ReleaseReasonSimulationTest", "模拟测试结果不作为正式合格品放行。"),
        ReleaseReasonCodes.BarcodeCancelled => Loc.T("ReleaseReasonBarcodeCancelled", "条码确认已取消，禁止放行。"),
        ReleaseReasonCodes.BarcodeNotConfirmed => Loc.T("ReleaseReasonBarcodeNotConfirmed", "条码尚未确认，禁止放行。"),
        ReleaseReasonCodes.CalibrationExpired => Loc.T("ReleaseReasonCalibrationExpired", "标定已过期且未允许使用过期标定，禁止放行。"),
        ReleaseReasonCodes.TestInvalid => Loc.T("ReleaseReasonTestInvalid", "本次测试有效性为无效，禁止放行。"),
        ReleaseReasonCodes.ValidityPendingReview => Loc.T("ReleaseReasonValidityPendingReview", "测试有效性待复核，需人工处理后才可放行。"),
        ReleaseReasonCodes.SaveFailed => Loc.T("ReleaseReasonSaveFailed", "数据保存失败，禁止放行；可重试保存。"),
        ReleaseReasonCodes.SavePending => Loc.T("ReleaseReasonSavePending", "数据尚未保存成功，禁止放行。"),
        ReleaseReasonCodes.ReleaseOutputFailed => Loc.T("ReleaseReasonReleaseOutputFailed", "放行输出（绿灯/PLC）写入未确认，已撤回放行并禁止放行。"),
        ReleaseReasonCodes.LicenseInvalid => Loc.T("ReleaseReasonLicenseInvalid", "授权校验未通过，禁止放行。"),
        _ => string.Empty
    };

    partial void OnTestValidityStatusChanged(TestValidity value)
        => OnPropertyChanged(nameof(TestValidityText));

    partial void OnProductReleaseDecisionChanged(ReleaseDecision value)
    {
        OnPropertyChanged(nameof(ProductReleaseText));
        OnPropertyChanged(nameof(IsProductReleased));
        NotifyOperatorStateChanged();
    }

    partial void OnProductDeviceStatusChanged(ReleaseDeviceStatus value)
        => OnPropertyChanged(nameof(ProductDeviceStatusText));

    partial void OnReleaseReasonCodeChanged(string value)
        => OnPropertyChanged(nameof(ReleaseReasonText));

    private void ApplyReleaseSnapshot(TestSnapshot snap)
    {
        TestValidityStatus = snap.TestValidity;
        ProductReleaseDecision = snap.ReleaseDecision;
        ProductDeviceStatus = snap.DeviceStatus;
        ReleaseReasonCode = snap.ReleaseReasonCode;

        // 两个派生文案只在底层状态真的变化时通知，避免每帧重复触发绑定刷新。
        if (_lastReleaseOverallStatus != snap.OverallStatus
            || _lastReleaseSaveState != ResultPersistenceStatus)
        {
            _lastReleaseOverallStatus = snap.OverallStatus;
            _lastReleaseSaveState = ResultPersistenceStatus;
            OnPropertyChanged(nameof(MeasurementJudgementText));
            OnPropertyChanged(nameof(DataSaveStatusText));
        }
    }

    private void RefreshReleaseLocalization()
    {
        OnPropertyChanged(nameof(MeasurementJudgementText));
        OnPropertyChanged(nameof(TestValidityText));
        OnPropertyChanged(nameof(DataSaveStatusText));
        OnPropertyChanged(nameof(ProductDeviceStatusText));
        OnPropertyChanged(nameof(ProductReleaseText));
        OnPropertyChanged(nameof(ReleaseReasonText));
        OnPropertyChanged(nameof(IsProductReleased));
    }

    /// <summary>
    /// 手动补存成功后，对仍停留在测试台上的当前产品重新走统一放行策略。
    /// 只有引擎确认该产品保存状态已变为 Saved 且其他维度均满足时才可能放行。
    /// </summary>
    private async Task TryReleaseCurrentAfterSaveRetryAsync()
    {
        try
        {
            var record = _engine.CurrentOutcomeRecord;
            if (record == null || _engine.CurrentOutcome.Measurement != JudgementStatus.Ok)
                return;
            if (_engine.CurrentOutcome.SaveStatus == DataSaveStatus.Saved)
                return;

            var persisted = await _repo.QueryRecordsAsync(
                HistoryQueryType.ByRecId, record.RecId, null, null);
            if (!persisted.Any(r => string.Equals(r.RecId, record.RecId, StringComparison.Ordinal)))
                return;

            // 查询期间可能已开下一台：当前放行目标变了就不再回写旧记录状态。
            if (!ReferenceEquals(_engine.CurrentOutcomeRecord, record))
                return;

            PromoteCurrentRecordSaveStatus(record.RecId);
            await _engine.ReevaluateCurrentReleaseAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Re-evaluating product release after save retry failed");
        }
    }
}
