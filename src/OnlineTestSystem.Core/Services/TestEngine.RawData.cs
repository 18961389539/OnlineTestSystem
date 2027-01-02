using System.Collections.Concurrent;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试原始数据记录（partial 拆分）：全过程采样点、步骤摘要、设备动作事件、
/// 计算参数与设备快照。测量完成时冻结快照并交给后台队列写归档/入表，
/// 不再阻塞主记录落库与放行收口；Journal 保存原始数据快照作为崩溃兜底。
/// </summary>
public sealed partial class TestEngine
{
    private TestRunData _currentRunData = new();
    private TestRunRawDataQueue? _rawDataQueue;
    private RawDataSpoolStore? _rawDataSpool;
    private readonly ConcurrentDictionary<string, bool> _rawJobMayComplete = new(StringComparer.Ordinal);

    /// <summary>原始数据归档存储；宿主可覆盖目录。</summary>
    public TestRunArchiveStore ArchiveStore { get; set; } = new();

    /// <summary>原始数据磁盘兜底存储（Journal 写失败或未配置 Journal 时使用）。</summary>
    public RawDataSpoolStore RawDataSpool
    {
        get => _rawDataSpool ??= new RawDataSpoolStore();
        set => _rawDataSpool = value;
    }

    /// <summary>最近一次完成测试的完整原始数据（含归档路径与摘要）。</summary>
    public TestRunData? LastTestRunData { get; private set; }

    /// <summary>当前尚未完成的原始数据后台任务数（含内存队列与磁盘待处理）。</summary>
    public int PendingRawDataJobCount => _rawDataQueue?.PendingCount ?? 0;

    /// <summary>原始数据积压达到 9 条及以上时为 true，宿主据此暂缓自动 SPC 等非必要统计任务。</summary>
    public bool ShouldDeferNonEssentialTasks => _rawDataQueue?.ShouldDeferNonEssentialTasks == true;

    /// <summary>关闭时未能处理完、已写回磁盘等待恢复的原始数据任务。</summary>
    public IReadOnlyList<RawDataJob> UnfinishedRawDataJobs => _rawDataQueue?.UnfinishedJobs ?? Array.Empty<RawDataJob>();

    /// <summary>当前尚未完成的原始数据任务快照（诊断/关闭提示）。</summary>
    public IReadOnlyList<RawDataJob> GetPendingRawDataJobs()
        => _rawDataQueue?.GetPendingJobs() ?? Array.Empty<RawDataJob>();

    /// <summary>原始数据无法可靠落盘/入队时的明确告警（后台线程触发，宿主负责切回 UI 线程）。</summary>
    public event Action<string>? RawDataPersistenceFailed;

    /// <summary>测试原始数据完成事件；宿主用于把索引/摘要/明细写入数据库。</summary>
    public event Func<TestRunData, Task>? TestRunCompletedAsync;

    /// <summary>
    /// 等待后台原始数据持久化队列（归档写盘 + 明细入表）全部结束。
    /// 仅测试与停机路径使用；正常测试收尾不等它。
    /// </summary>
    public async Task FlushRawDataAsync(CancellationToken ct = default)
    {
        TestRunRawDataQueue? queue = _rawDataQueue;
        if (queue != null) await queue.DrainAsync(ct).ConfigureAwait(false);
    }

    private void BeginTestRunData(string recId, string barcode, DateTime startedAtUtc, EnvironmentReading env)
    {
        _currentRunData = new TestRunData
        {
            Run = new TestRun
            {
                RecId = recId,
                Sn = barcode,
                ModelName = _model.ModelName,
                LineNum = _model.LineNum,
                Standard = TestStandardCatalog.CodeOf(_model.Standard),
                OperatorUserName = CurrentOperatorUserName,
                StartedAt = startedAtUtc.ToLocalTime(),
                CreatedAt = DateTime.Now
            }
        };
    }

    private void RecordTestEvent(string category, string action, string detail, bool success = true)
    {
        if (_currentRunData?.Run == null) return;
        _currentRunData.Events.Add(new TestEvent
        {
            Step = _currentStepId,
            ElapsedMs = (long)Math.Max(0, (DateTime.UtcNow - _currentTestStartedUtc).TotalMilliseconds),
            Category = category,
            Action = action,
            Detail = detail,
            Success = success,
            OccurredAt = DateTime.Now
        });
    }

    private TestSample? RecordTestSample(
        string stage,
        int sequence,
        long elapsedMs,
        double? voltage,
        double? current,
        double? power,
        double? frequency,
        double? rawPressureKpa,
        double? vacuumKpa,
        double? flowLps,
        double? inletPowerW,
        double? inletEfficiencyPct,
        string quality = "Ok",
        string? qualityReason = null,
        bool discarded = false,
        string? discardReason = null)
    {
        if (_currentRunData?.Run == null) return null;
        var sample = new TestSample
        {
            Step = _currentStepId,
            Stage = stage,
            Sequence = sequence,
            ElapsedMs = elapsedMs,
            VoltageV = voltage,
            CurrentA = current,
            PowerW = power,
            FrequencyHz = frequency,
            RawPressureKpa = rawPressureKpa,
            VacuumKpa = vacuumKpa,
            FlowLps = flowLps,
            InletPowerW = inletPowerW,
            InletEfficiencyPct = inletEfficiencyPct,
            AmbientTempC = _activeEnvironment.Temperature,
            AmbientHumidityRh = _activeEnvironment.Humidity,
            AmbientPressureKpa = _activeEnvironment.AtmosphericPressure,
            Quality = quality,
            QualityReason = qualityReason ?? string.Empty,
            Discarded = discarded,
            DiscardReason = discardReason ?? string.Empty,
            SampledAt = DateTime.Now
        };
        _currentRunData.Samples.Add(sample);
        return sample;
    }

    private IEnumerable<string> BuildMeasuredItemKeys(IEnumerable<string> executedSteps)
    {
        var keys = new List<string>();
        bool isUs = _model.Standard == TestStandard.US;
        foreach (string step in executedSteps.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            switch (step.ToUpperInvariant())
            {
                case "OPEN":
                    keys.AddRange(new[] { "Q", "OpenPower", "OpenCurrent", "OpenVacuum", "OpenP2", "OpenEta" });
                    break;
                case "ETA1":
                    keys.AddRange(new[] { "P2", "Eta", "TestEta", "Eta1Current", "Eta1Power", "Eta1Flow", "Eta1Vacuum" });
                    if (isUs) keys.Add("AirWatts");
                    break;
                case "ETA2":
                case "ETA3":
                    keys.AddRange(new[] { "P2", "Eta" });
                    if (isUs) keys.Add("AirWatts");
                    break;
                case "VAC":
                    keys.AddRange(new[] { "Vacuum", "VacPower", "VacCurrent", "VacQ", "VacP2", "VacEta" });
                    break;
            }
        }
        return keys.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private void CaptureTestDeviceSnapshot(CalibrationProfile calibration, CalibrationSelection selection)
    {
        if (_currentRunData?.Run == null) return;
        var supply = _supply.BuildSnapshot();
        _currentRunData.Device = new TestDeviceSnapshot
        {
            SupplyMode = "Programmable",
            SupplyDevice = supply.Device,
            SetVoltage = supply.SetVoltage,
            SetFrequencyHz = supply.SetFrequencyHz,
            MeasuredVoltage = supply.MeasuredVoltage,
            SerialNumber = supply.SerialNumber,
            CalibrationProfile = calibration.ProfileKey,
            IoChannelMapJson = _settings.IoChannelMapJson,
            ExtraJson = JsonSerializer.Serialize(new
            {
                selection.ProfileKey,
                selection.SelectionReason,
                selection.ReferenceVoltage,
                selection.MeasuredVoltage,
                selection.CalibrationVersion,
                supply.WithinTolerance,
                supply.BatterySubstitute
            }),
            CapturedAt = DateTime.Now
        };
    }

    private void RecordTestStep(
        string step, int order, DateTime startedUtc, DateTime endedUtc, StepStabilityResult? stability)
    {
        if (_currentRunData?.Run == null) return;
        var samples = _currentRunData.Samples
            .Where(x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _currentRunData.Steps.Add(new TestStepRecord
        {
            Step = step,
            StepOrder = order,
            StartedAt = startedUtc.ToLocalTime(),
            EndedAt = endedUtc.ToLocalTime(),
            DurationMs = (long)Math.Max(0, (endedUtc - startedUtc).TotalMilliseconds),
            StabilityMode = stability?.Mode ?? string.Empty,
            StabilityElapsedMs = stability?.ElapsedMs ?? 0,
            StabilityStable = stability?.IsStable ?? false,
            StabilityTimedOut = stability?.TimedOut ?? false,
            SampleCount = samples.Count,
            AbnormalSampleCount = samples.Count(x =>
                !string.Equals(x.Quality, "Ok", StringComparison.OrdinalIgnoreCase)),
            SummaryJson = stability == null ? string.Empty : JsonSerializer.Serialize(stability)
        });
    }

    private static double? FiniteOrNull(double value)
        => double.IsFinite(value) ? value : null;

    private static double? FiniteOrNull(double? value)
        => value.HasValue && double.IsFinite(value.Value) ? value.Value : null;

    private void BuildTestCalculationSnapshot(
        TestRecord record, CalibrationProfile calibration, CalibrationSelection selection, EnvironmentReading env)
    {
        if (_currentRunData?.Run == null) return;
        _currentRunData.Calculation = new TestCalculationSnapshot
        {
            CalibrationProfile = calibration.ProfileKey,
            CalibrationVersion = selection.CalibrationVersion,
            ReferenceVoltage = selection.ReferenceVoltage,
            MeasuredVoltage = selection.MeasuredVoltage,
            FormulaVersion = $"IEC/ASTM-{record.Standard}",
            EnvironmentJson = JsonSerializer.Serialize(new
            {
                env.Temperature,
                env.Humidity,
                env.AtmosphericPressure,
                env.Source,
                env.Quality,
                env.FallbackFields,
                RawTemperature = FiniteOrNull(env.RawTemperature),
                RawHumidity = FiniteOrNull(env.RawHumidity),
                RawPressureKpa = FiniteOrNull(env.RawPressureKpa),
                env.FallbackReason,
                env.SensorId,
                env.SampledAt,
                env.MeetsRequirement,
                env.Policy
            }),
            RawSampleJson = JsonSerializer.Serialize(LastRawSample),
            DataQualityJson = DataQualityReportJson.Serialize(_currentDataQuality),
            // 数值快照一律写 JSON 数值；非有限值（NaN/Infinity）写 null 表示数据无效，
            // 既不静默转成 0，也不让 System.Text.Json 抛异常中断整次测试收尾。
            CalibratedResultJson = JsonSerializer.Serialize(new
            {
                TestQ = FiniteOrNull(record.TestQ),
                TestOpenPower = FiniteOrNull(record.TestOpenPower),
                TestOpenCurrent = FiniteOrNull(record.TestOpenCurrent),
                TestOpenVac = FiniteOrNull(record.TestOpenVac),
                TestOpenP2 = FiniteOrNull(record.TestOpenP2),
                TestOpenEta = FiniteOrNull(record.TestOpenEta),
                TestP2 = FiniteOrNull(record.TestP2),
                TestEta = FiniteOrNull(record.TestEta),
                TestP22 = FiniteOrNull(record.TestP22),
                TestEta2 = FiniteOrNull(record.TestEta2),
                TestP3 = FiniteOrNull(record.TestP3),
                TestEta3 = FiniteOrNull(record.TestEta3),
                ExportP = FiniteOrNull(record.ExportP),
                MaxP2Cal = FiniteOrNull(record.MaxP2Cal),
                MaxFlowCal = FiniteOrNull(record.MaxFlowCal),
                ExportEfficiencyPct = FiniteOrNull(record.ExportEfficiencyPct),
                ExportAirWatts = FiniteOrNull(record.ExportAirWatts),
                TestVacuum = FiniteOrNull(record.TestVacuum),
                TestVacPower = FiniteOrNull(record.TestVacPower),
                TestVacCurrent = FiniteOrNull(record.TestVacCurrent),
                TestVacQ = FiniteOrNull(record.TestVacQ),
                TestVacP2 = FiniteOrNull(record.TestVacP2),
                TestVacEta = FiniteOrNull(record.TestVacEta),
                Rpm = record.Rpm
            }),
            CreatedAt = DateTime.Now
        };
    }

    /// <summary>
    /// 冻结测量完成时的原始运行数据：补齐 Run 摘要、计算/设备快照。
    /// 这里不再同步序列化完整原始 JSON——流式序列化由 Journal 直接写入 raw.json 完成。
    /// 任何异常只记日志，绝不向上抛出中止已完成测量的测试收尾流程。
    /// </summary>
    private TestRunData? FinalizeTestRunData(
        TestRecord record, CalibrationProfile calibration, CalibrationSelection selection,
        EnvironmentReading env, DateTime startedUtc)
    {
        if (_currentRunData?.Run == null) return null;

        bool ok = true;
        try
        {
            var run = _currentRunData.Run;
            run.Sn = record.Sn;
            run.TestValue = record.TestValue;
            run.EndedAt = DateTime.Now;
            run.DurationMs = (long)Math.Max(0, (DateTime.UtcNow - startedUtc).TotalMilliseconds);
            run.StabilityTimedOut = _currentStabilityResults.Any(x => x.TimedOut);
            run.SummaryJson = JsonSerializer.Serialize(new
            {
                TestQ = FiniteOrNull(record.TestQ),
                TestOpenPower = FiniteOrNull(record.TestOpenPower),
                record.Rpm,
                record.ExportP,
                record.MaxP2Cal,
                record.MaxFlowCal,
                record.ExportEfficiencyPct,
                record.TestVacuum,
                record.TestValue,
                record.ReasonCode,
                StabilityTimedOut = run.StabilityTimedOut,
                DataQualityMethod = _currentDataQuality.FormalMethod.ToString(),
                DataQualityValidJudgement = _currentDataQuality.IsValidJudgement
            });

            _currentRunData.DataQuality = _currentDataQuality;
            BuildTestCalculationSnapshot(record, calibration, selection, env);
        }
        catch (Exception ex)
        {
            ok = false;
            LogMessage?.Invoke($"[RawData] Snapshot failed: {ex.Message}");
        }

        LastTestRunData = _currentRunData;
        return ok ? _currentRunData : null;
    }

    /// <summary>
    /// 把已经可靠落盘的原始数据交给有界后台队列：队列里只传递 RawDataJob，
    /// 完整数据由后台从 Journal/spool 文件读取。返回 false 表示队列满且磁盘待处理也写不进去。
    /// </summary>
    private bool EnqueueRawDataPersistence(string recId, string journalPath, bool journalMayComplete)
    {
        _rawJobMayComplete[recId] = journalMayComplete;
        TestRunRawDataQueue queue = EnsureRawDataQueue();
        var job = new RawDataJob(recId, journalPath, DateTime.Now);
        if (queue.TryEnqueue(job)) return true;

        _rawJobMayComplete.TryRemove(recId, out _);
        NotifyRawDataPersistenceFailed(
            $"Raw data job for {recId} could not be queued: queue is full and disk spool is unavailable.");
        return false;
    }

    private TestRunRawDataQueue EnsureRawDataQueue()
        => _rawDataQueue ??= new TestRunRawDataQueue(
            ProcessRawDataJobAsync,
            message => LogMessage?.Invoke(message),
            spoolDirectory: RawDataSpool.JobsDirectoryPath,
            onPersistentFailure: (job, ex) =>
            {
                _rawJobMayComplete.TryRemove(job.RecId, out _);
                NotifyRawDataPersistenceFailed(
                    $"Raw data background persistence failed for {job.RecId}: {ex.Message}");
            });

    /// <summary>
    /// 后台任务：从可靠落盘文件读取原始数据 → 写归档 → 写明细库 →（满足条件时）收口 Journal。
    /// 文件在选择路径前已经验证存在，队列和闭包不再持有 TestRunData/原始 JSON。
    /// </summary>
    private async Task ProcessRawDataJobAsync(RawDataJob job, CancellationToken token)
    {
        if (!File.Exists(job.JournalPath))
        {
            // 重启后队列扫描到的残留任务：若启动恢复已经收口并删除源文件，直接跳过。
            if (!_rawJobMayComplete.ContainsKey(job.RecId))
            {
                LogMessage?.Invoke($"[RawData] Skipping stale raw data job {job.RecId}: source file no longer exists.");
                return;
            }
            throw new FileNotFoundException(
                $"Raw data source file missing for job {job.RecId}.", job.JournalPath);
        }

        TestRunData? data = await JournalFileStore.ReadRawDataAsync(job.JournalPath, token).ConfigureAwait(false);
        if (data?.Run == null)
            throw new InvalidDataException($"Journal raw run data file is invalid for job {job.RecId} ({job.JournalPath}).");
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            data.Run.RecId = job.RecId;

        // 归档必须先于入表：从 raw.json 流式压缩并计算 SHA-256/字节数，不创建完整 JSON 字符串。
        await ArchiveStore.SaveRawFileAsync(data, job.JournalPath, token).ConfigureAwait(false);
        SyncArchiveInfoToLastRunData(data);
        await InvokeTestRunCompletedHandlersAsync(data).ConfigureAwait(false);

        bool mayComplete = _rawJobMayComplete.TryRemove(job.RecId, out bool gate) && gate;
        bool isJournalFile = Journal != null
                             && string.Equals(
                                 job.JournalPath,
                                 Journal.GetEntryPath(job.RecId),
                                 StringComparison.OrdinalIgnoreCase);
        if (mayComplete)
        {
            if (!isJournalFile)
                RawDataSpoolStore.TryDeleteEntryFile(job.JournalPath);
            if (Journal != null)
            {
                await SafeJournalAsync(
                    () => Journal.MarkCompletedAsync(job.RecId, CancellationToken.None), "complete")
                    .ConfigureAwait(false);
            }
        }
        else if (!isJournalFile && Journal == null)
        {
            // 没有 Journal 的宿主：原始数据已成功归档/入表，主记录由待补存队列兜底。
            RawDataSpoolStore.TryDeleteEntryFile(job.JournalPath);
        }
    }

    /// <summary>后台从文件反序列化数据完成归档后，把归档信息同步回最近一次运行的实例。</summary>
    private void SyncArchiveInfoToLastRunData(TestRunData archived)
    {
        TestRunData? last = LastTestRunData;
        if (last?.Run == null || archived.Run == null) return;
        if (!string.Equals(last.Run.RecId, archived.Run.RecId, StringComparison.Ordinal)) return;
        last.Run.ArchivePath = archived.Run.ArchivePath;
        last.Run.ArchiveSha256 = archived.Run.ArchiveSha256;
        last.Run.ArchiveBytes = archived.Run.ArchiveBytes;
    }

    /// <summary>Journal 写失败或未配置时，流式把原始数据/主记录写入兜底 spool 目录。</summary>
    private async Task<string?> TryWriteRawFallbackSpoolAsync(
        TestRecord record, TestRunData runData, CancellationToken ct)
    {
        try
        {
            var entry = new TestRunJournalEntry
            {
                RecId = record.RecId,
                ModelName = record.ModelName,
                Sn = record.Sn,
                StartedAt = record.TestStartedAt ?? DateTime.Now,
                UpdatedAt = DateTime.Now,
                State = TestRunJournalState.ResultPending,
                ProcessId = Environment.ProcessId,
                AppVersion = typeof(TestEngine).Assembly.GetName().Version?.ToString() ?? string.Empty
            };
            string path = await RawDataSpool.WriteRawEntryAsync(entry, record, runData, ct).ConfigureAwait(false);
            LogMessage?.Invoke($"[Journal] Raw data persisted to fallback spool: {path}");
            return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            NotifyRawDataPersistenceFailed(
                $"Raw data for {record.RecId} could not be persisted to disk: {ex.Message}");
            return null;
        }
    }

    private void NotifyRawDataPersistenceFailed(string message)
    {
        LogMessage?.Invoke($"[RawData] {message}");
        try
        {
            RawDataPersistenceFailed?.Invoke(message);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[RawData] Persistence failure handler threw: {ex.Message}");
        }
    }

    private async Task InvokeTestRunCompletedHandlersAsync(TestRunData data)
    {
        Func<TestRunData, Task>? handlers = TestRunCompletedAsync;
        if (handlers == null) return;

        List<Exception>? failures = null;
        foreach (Func<TestRunData, Task> handler in handlers.GetInvocationList()
                     .Cast<Func<TestRunData, Task>>())
        {
            try
            {
                await handler(data).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (failures ??= new List<Exception>()).Add(ex);
                LogMessage?.Invoke($"Test run raw data callback failed: {ex.Message}");
            }
        }

        // 任一宿主回调失败都视为明细未落库：让队列项失败以保留 Journal，下次启动重放。
        if (failures != null)
            throw new AggregateException("Test run raw data persistence failed.", failures);
    }
}
