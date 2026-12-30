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

    /// <summary>原始数据归档存储；宿主可覆盖目录。</summary>
    public TestRunArchiveStore ArchiveStore { get; set; } = new();

    /// <summary>最近一次完成测试的完整原始数据（含归档路径与摘要）。</summary>
    public TestRunData? LastTestRunData { get; private set; }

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

    /// <summary>测量完成时冻结的原始数据与同一份 JSON 文本（Journal 兜底与归档复用，避免重复序列化）。</summary>
    private sealed record PreparedTestRunData(TestRunData Data, string RawJson);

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
            SupplyMode = supply.Mode,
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
                ExportEfficiencyPct = FiniteOrNull(record.ExportEfficiencyPct),
                ExportAirWatts = FiniteOrNull(record.ExportAirWatts),
                TestVacuum = FiniteOrNull(record.TestVacuum),
                TestVacPower = FiniteOrNull(record.TestVacPower),
                TestVacCurrent = FiniteOrNull(record.TestVacCurrent),
                TestVacQ = FiniteOrNull(record.TestVacQ),
                TestVacP2 = FiniteOrNull(record.TestVacP2),
                TestVacEta = FiniteOrNull(record.TestVacEta)
            }),
            CreatedAt = DateTime.Now
        };
    }

    /// <summary>
    /// 冻结测量完成时的原始运行数据：补齐 Run 摘要、计算/设备快照，并序列化一份 JSON。
    /// 序列化结果随 TestRecord 一起写入 Journal（崩溃兜底），后台归档直接复用同一份文本。
    /// 任何异常只记日志，绝不向上抛出中止已完成测量的测试收尾流程。
    /// </summary>
    private PreparedTestRunData? FinalizeTestRunData(
        TestRecord record, CalibrationProfile calibration, CalibrationSelection selection,
        EnvironmentReading env, DateTime startedUtc)
    {
        if (_currentRunData?.Run == null) return null;

        string? rawJson = null;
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
                record.ExportP,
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
            rawJson = JsonSerializer.Serialize(_currentRunData, TestRunArchiveStore.JsonOptions);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[RawData] Snapshot failed: {ex.Message}");
        }

        LastTestRunData = _currentRunData;
        return rawJson == null ? null : new PreparedTestRunData(_currentRunData, rawJson);
    }

    /// <summary>
    /// 把「归档写盘 + 宿主明细入表」放到后台队列，返回任务在该条数据持久化结束时完成。
    /// completeJournalGate 由主流程在确定主记录已保存后置位：置 true 才会删除 Journal。
    /// </summary>
    private Task<bool> EnqueueRawDataPersistence(
        string recId, TestRunData data, string rawJson, Task<bool> completeJournalGate)
    {
        TestRunArchiveStore archive = ArchiveStore;
        TestRunRawDataQueue queue = _rawDataQueue
            ??= new TestRunRawDataQueue(message => LogMessage?.Invoke(message));
        return queue.Enqueue(async token =>
        {
            // 归档必须先于入表：数据库行记录归档路径/哈希/字节数，「行存在」即代表归档已落盘。
            await archive.SaveJsonAsync(data, rawJson, token).ConfigureAwait(false);
            await InvokeTestRunCompletedHandlersAsync(data).ConfigureAwait(false);
            if (await completeJournalGate.ConfigureAwait(false))
            {
                await SafeJournalAsync(
                    () => Journal!.MarkCompletedAsync(recId, CancellationToken.None), "complete").ConfigureAwait(false);
            }
        });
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
