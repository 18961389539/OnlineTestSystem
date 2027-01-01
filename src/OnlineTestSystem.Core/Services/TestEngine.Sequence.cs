using System.Globalization;
using System.Text.Json;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Sequence 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    public async Task<TestRecord?> RunSingleTestSequenceAsync(
        ElectricReading initialElec,
        EnvironmentReading env,
        CancellationToken ct)
    {
        await _sequenceGate.WaitAsync(ct);
        Interlocked.Exchange(ref _isExecuting, 1);
        // 测试一旦真正交给序列执行，排队中的启动请求即视为已消费：
        // 避免监控循环取标志与置执行标记之间到达的启动请求（如 IO 启动按钮）遗留到下一轮自动开测。
        Interlocked.Exchange(ref _startRequested, 0);
        IDisposable? testScope = null;
        string? journalRecId = null;
        bool journalCompleted = false;
        bool journalResultPending = false;
        try
        {
            var scopeFactory = BeginTestScope;
            testScope = scopeFactory == null ? null : await scopeFactory(ct);
            bool useBarcode = IsUseBarcodeEnabled();
            string barcodeAtStart = GetCurrentBarcode()?.Trim() ?? string.Empty;
            var recId = TestRecordId.Create();
            var startedAt = DateTime.UtcNow;
            _currentTestStartedUtc = startedAt;
            _currentSamplePoints.Clear();
            _currentStabilityResults.Clear();
            _currentStepId = string.Empty;
            _lastSampleFailure = null;
            // 旧版手动测试：每轮测试只弹一次电参数输入框（_IsFirstReadManualElec 在 StopTest 复位）。
            _manualElectricReading = null;
            // 一旦开始测试（无论自动触发、按钮、扫码还是 IO 启动按钮），待机接入检测先解除布防，
            // 必须等本台结束/中止后拔出复位（电流低于阈值持续 StartCurrentHoldMs）才允许自动开下一台。
            _standbyDetectionArmed = false;
            _standbyDetectQualifiedAt = null;
            _standbyClearQualifiedAt = null;
            _stepIndex = 0;
            // 步数由「顺序表 ∩ 启用开关」算出来，与下面的执行循环同源。
            // 之前这里又手写了一遍五个开关，新增/调整步骤时极易与 IsStepEnabled 分叉。
            _totalSteps = _model.EffectiveStepOrder.Count(_model.IsStepEnabled);
            int completedSteps = 0;
            var executedSteps = new List<string>(_totalSteps);
            // 操作员在 NG 停机确认中选择「结束判 NG」：终态按 Failed 收口，而不是因剩余步骤未跑判 Incomplete。
            bool endedByManualNg = false;

            if (_totalSteps == 0)
            {
                _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
                Publish(CurrentSnapshot with
                {
                    Phase = TestPhase.Failed,
                    OverallStatus = JudgementStatus.NotTested,
                    StepMessage = L("ErrNoTestSteps", "No test steps are enabled - Test Aborted"),
                    StepIndex = 0,
                    TotalSteps = 0,
                    StepProgress = 0,
                    StepRemainingSeconds = 0
                });
                return null;
            }

            // 待机检测开启且待机供电已就绪时沿用当前输出/继电器，不重置遥测也不重新上电；
            // 其余情况维持原流程：每次开测先清空遥测，由 InitCylindersAsync 重新启动电源。
            bool keepStandbySupplyForRun = CanKeepStandbySupplyForTestStart();
            if (!keepStandbySupplyForRun)
                _supply.ResetTelemetry();

            // 环境处理策略（v3.7）：严格模式或配方要求不满足时禁止正式测试。
            // 必须在气缸动作、产品上电之前拦截——无效环境数据参与计算后仍产出
            // “正式合格”记录，是现场最难事后追责的一类数据问题。
            var envAssessment = EnvironmentPolicyEvaluator.Evaluate(env, _model, _settings);
            if (!envAssessment.AllowsFormalTest)
            {
                LogMessage?.Invoke(
                    $"[Environment] Formal test blocked: {envAssessment.Message} (reason={envAssessment.ReasonCode})");
                _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
                Publish(CurrentSnapshot with
                {
                    Phase = TestPhase.Failed,
                    OverallStatus = JudgementStatus.NotTested,
                    StepMessage = L("ErrEnvironmentBlocked",
                        "Environment data does not meet the test requirement - Test Aborted"),
                    StepIndex = 0,
                    TotalSteps = _totalSteps,
                    StepProgress = 0,
                    StepRemainingSeconds = 0
                });
                return null;
            }

            env = EnvironmentPolicyEvaluator.WithAssessment(env, envAssessment);
            BeginTestRunData(recId, barcodeAtStart, startedAt, env);
            BeginDataQualityRun();
            StartRpmSampling(ct);

            // 真正要动硬件之前先落 Journal：强杀进程后，重启界面才能说清「上次有一台测到一半」。
            // Journal 写失败只记日志，不阻断正式测试（正式结果仍有待补存文件兜底）。
            if (Journal != null)
            {
                journalRecId = recId;
                await SafeJournalAsync(
                    () => Journal.BeginAsync(new TestRunJournalEntry
                    {
                        RecId = recId,
                        ModelName = _model.ModelName,
                        Sn = barcodeAtStart,
                        StartedAt = DateTime.Now,
                        TotalSteps = _totalSteps,
                        StepIndex = 0,
                        StepMessage = L("StepTesting", "Testing...")
                    }, ct),
                    "begin");
            }

            var snap = new TestSnapshot
            {
                Phase = TestPhase.StartingStep,
                StepMessage = L("StepTesting", "Testing..."),
                ElapsedSeconds = 0,
                StepIndex = 0,
                TotalSteps = _totalSteps,
                IsWaitingPowerOff = false,
                LiveElectric = initialElec,
                Environment = env
            };
            _currentOutcomeRecord = null;
            _currentOutcome = new TestOutcome
            {
                Measurement = JudgementStatus.NotTested,
                Validity = TestValidity.PendingReview,
                SaveStatus = DataSaveStatus.Pending,
                DeviceStatus = ReleaseDeviceStatus.Normal,
                IsSimulation = ResolveIsSimulation(env),
                BarcodeConfirmed = !useBarcode,
                AllowExpiredCalibration = AllowExpiredCalibration
            };
            _currentReleaseDecision = ReleaseDecision.Forbidden;
            _currentReleaseReasonCode = ReleaseReasonCodes.MeasurementNotJudged;
            Publish(WithRelease(snap, _currentOutcome, ReleaseDecision.Forbidden, ReleaseReasonCodes.MeasurementNotJudged));

            // 旧版手动测试模式：在动硬件/气缸之前先人工输入一次电参数；
            // 取消或非法输入直接中止，不执行后续上电/动作。
            if (ManualTestMode && !await AcquireManualElectricReadingAsync(ct))
            {
                await AbortTestAsync(_lastSampleFailure ?? L("ErrManualElectricInputCancelled",
                    "Manual electric parameter input cancelled - Test Aborted"), ct);
                return null;
            }

            if (!await InitCylindersAsync(ct, keepStandbySupplyForRun))
            {
                await AbortTestAsync(_lastSampleFailure ?? L("ErrCylinderInit", "Cylinder Init Error - Test Fail"), ct);
                return null;
            }

            // 旧版上电检查：等待 2s 读电表 → <1V 上电失败重试提示 → 电压偏差 ≥ VolDiffer 弹窗确认。
            if (!await VerifyPowerOnVoltageAsync(ct))
            {
                await AbortTestAsync(_lastSampleFailure ?? L("ErrPowerOnNoVoltage",
                    "Power-on failed: no voltage detected - Test Aborted"), ct);
                return null;
            }

            // 旧版电压口径：不再按 150V 分界或电压选 Amend3a/Amend3b，
            // 全程只使用一套标定系数；实测电压仅作为快照信息记录。
            var calibrationSelection = CalibrationProfileResolver.Resolve(
                _calibration,
                measuredVoltage: _supply.MeasuredVoltage,
                referenceVoltage: _testVoltage);
            var calib = _calibration;
            _activeCalibration = calib;
            _activeEnvironment = env;
            CaptureTestDeviceSnapshot(calib, calibrationSelection);

            var spec = SpecSnapshot.From(_model, calib, env, calibrationSelection, _testVoltage);
            var record = new TestRecord
            {
                RecId = recId,
                ModelName = _model.ModelName,
                LineNum = _model.LineNum,
                Unit = _model.FlowUnitLabel,
                Standard = TestStandardCatalog.CodeOf(_model.Standard),
                AddTime = DateTime.Now,
                // 测试条件与规格随记录冻结：报告要能自证，参数后来改了也不影响历史判定
                EnvTempC = env.Temperature,
                EnvHumiRh = env.Humidity,
                EnvPressureKpa = env.AtmosphericPressure,
                SpecSnapshotJson = spec.ToJson(),
                OperatorUserName = CurrentOperatorUserName,
                OperatorDisplayName = CurrentOperatorDisplayName,
                TestStartedAt = startedAt.ToLocalTime()
            };

            // 顺序可配（v3.4）：按配方的 EffectiveStepOrder 依次执行，未启用的步骤跳过。
            // 步骤实现通过 ITestStep 注册表分发，新增步骤不必修改引擎主流程。
            var context = new TestContext
            {
                Model = _model,
                Calibration = calib,
                Environment = env,
                Record = record,
                IoMap = _ioMap,
                TestVoltage = _testVoltage,
                StartedAt = startedAt,
                TotalSteps = _totalSteps,
                GetSnapshot = () => CurrentSnapshot,
                PublishSnapshot = Publish,
                SetChannelAsyncCore = TrySetChannelAsync,
                WaitPhaseAsyncCore = WaitPhaseAsync,
                CollectSamplesAsyncCore = CollectSamplesAsync,
                LocalizeCore = L,
                LogCore = message => LogMessage?.Invoke(message),
                GetLastSampleFailureCore = () => _lastSampleFailure
            };

            foreach (var step in _model.EffectiveStepOrder)
            {
                if (!_model.IsStepEnabled(step)) continue;

                if (!_steps.TryGetValue(step, out var implementation))
                {
                    LogMessage?.Invoke($"[Step] No implementation registered for test step '{step}'");
                    await AbortTestAsync(
                        L("ErrStepNotRegistered", $"Test step '{step}' is not registered - Test Aborted"),
                        ct);
                    return null;
                }

                _stepIndex++;
                context.StepIndex = _stepIndex;
                context.CurrentStepId = step;
                _currentStepId = step;
                _stepQualityMonitor = new DataQualityStreamMonitor(DataQualityOptions, step, "Stability");

                int judgementCountBefore = context.Judgements.Count;
                var stepStartedUtc = DateTime.UtcNow;
                StepResult stepResult;
                try
                {
                    stepResult = await implementation.ExecuteAsync(context, ct);
                }
                finally
                {
                    if (context.LastRawSample != null)
                        LastRawSample = context.LastRawSample;
                    RecordTestStep(
                        step,
                        _stepIndex,
                        stepStartedUtc,
                        DateTime.UtcNow,
                        _currentStabilityResults.LastOrDefault(x =>
                            string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase)));
                }

                if (!stepResult.Success)
                {
                    await AbortTestAsync(
                        stepResult.ErrorMessage ?? _lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"),
                        ct);
                    return null;
                }

                completedSteps++;
                executedSteps.Add(step);

                // 判定项 NG 立即停机：本步骤采样与全部判定项照常算完，只要本步任一项 NG 就不再进入下一步。
                // 切断供电并等待操作员确认「继续剩余步骤」或「结束判 NG」；只看本步新增的判定，
                // 避免人工确认继续后被上一步遗留的 NG 再次触发停机。
                bool stepHasNg = false;
                for (int i = judgementCountBefore; i < context.Judgements.Count; i++)
                {
                    if (context.Judgements[i].IsNg)
                    {
                        stepHasNg = true;
                        break;
                    }
                }

                if (stepHasNg)
                {
                    bool hasRemainingSteps = _stepIndex < _totalSteps;
                    var hold = await HoldForNgConfirmationAsync(
                        context, record, calib, useBarcode, hasRemainingSteps, ct).ConfigureAwait(false);
                    if (hold.Aborted)
                        return null;
                    if (hold.Decision == NgHoldDecision.EndTestAsNg)
                    {
                        endedByManualNg = true;
                        break;
                    }

                    // 继续剩余步骤：先恢复安全停机姿态后按配方重新上电，再接着跑下一步（已测步骤不重跑）。
                    if (!hasRemainingSteps) break;
                    Publish(CurrentSnapshot with
                    {
                        Phase = TestPhase.SwitchingStep,
                        OverallStatus = JudgementStatus.NotTested,
                        StepJudgements = context.Judgements.ToArray(),
                        StepMessage = L("StepNgResumed", "Manual confirmation received - continuing remaining steps"),
                        CanContinueAfterNgHold = false
                    });
                    if (!await InitCylindersAsync(ct))
                    {
                        await AbortTestAsync(
                            _lastSampleFailure ?? L("ErrCylinderInit", "Cylinder Init Error - Test Fail"), ct);
                        return null;
                    }
                    // 重新上电同样必须等电源建立并做 <1V/电压偏差检查：
                    // 否则下一步稳定等待的首个采样会读到程控电源软启动期间的 0A，被误判为产品掉电。
                    if (!await VerifyPowerOnVoltageAsync(ct))
                    {
                        await AbortTestAsync(
                            _lastSampleFailure ?? L("ErrPowerOnNoVoltage",
                                "Power-on failed: no voltage detected - Test Aborted"), ct);
                        return null;
                    }
                }
            }

            // 转速：老程序记录最后一拍后台转速（标定档 KRpm=1 时与老程序原始转速一致）。
            record.Rpm = ResolveFinalRpm(calib.KRpm);

            // 多孔全曲线最大值：按老程序 ComputeMaxValues / GetMaxAirFlowByCurve 口径，
            // 对本轮所有已测步骤（全开/效率1-3/全闭）的落库值排序后拟合或取实测最大。
            var curveMax = LegacyCurveCalculator.Compute(context.CurvePoints, _model.UseMaxRecord);
            record.MaxP2Cal = curveMax.MaxP2Cal;
            record.MaxFlowCal = curveMax.MaxFlowCal;
            record.CurvePointsJson = LegacyCurveCalculator.SerializePoints(
                context.CurvePoints.OrderByDescending(x => x.HoleSize));

            var judgements = context.Judgements;
            double exportP = context.ExportP, exportEta = context.ExportEta;
            string exportStep = context.ExportStep;

            // 总判定改为「任一判定项 NG 即 NG」：v3 起每个步骤按自己的限值判六项，
            // 只看六个汇总字段会漏掉效率 2 的功率超差这类情况。
            record.ExportP = Math.Round(exportP, 2);
            // 效率全程保持数值：数值列是唯一真源，字符串列仅作历史兼容且始终 InvariantCulture。
            record.ExportEfficiencyPct = double.IsFinite(exportEta) ? Math.Round(exportEta, 2) : null;
            record.ExportEta = record.ExportEfficiencyPct.HasValue
                ? EfficiencyValue.ToInvariantText(record.ExportEfficiencyPct.Value)
                : string.Empty;
            record.ExportAirWatts = Math.Round(context.ExportAirWatts, 2);

            bool invalidEfficiency = false;
            bool declaredFailure = false;

            // 欧标申报值核查：仅当配方开启「申报值参与判定」时纳入总判定；
            // 与报告核查共用 DeclaredValueVerifier，避免报告与记录结论不一致。
            if (_model.DeclaredValuesParticipateInJudgement && !_model.MeasurementOnlyMode)
            {
                double measuredEta = record.ExportEfficiencyPct ?? double.NaN;
                if (!double.IsFinite(measuredEta))
                {
                    // 效率数据无效时禁止静默回退 0：标记为数据无效，按 NG 处理并给出明确原因码。
                    invalidEfficiency = true;
                }
                else
                {
                    var declared = DeclaredValueVerifier.Verify(
                        _model.DeclaredInputPowerW,
                        _model.DeclaredSuctionPowerW,
                        _model.DeclaredEfficiencyPct,
                        _model.DeclaredVerificationTolerancePct,
                        record.TestOpenPower,
                        record.ExportP,
                        measuredEta);
                    declaredFailure = declared.Any(x => !x.Passed);
                }
            }

            // v3.8 终态裁决：不再用 judgements.Any(j => j.IsNg) 直接决定 OK。
            // 计划步骤未完成、判定项缺失、NaN/Infinity、申报值所需步骤未执行、
            // 所有判定项关闭等任一事实成立，都不得输出合格。
            var plannedSteps = _model.EffectiveStepOrder.Where(_model.IsStepEnabled).ToList();
            var verdictStatistics = new TestVerdictStatistics(
                PlannedSteps: _totalSteps,
                CompletedSteps: completedSteps,
                RequiredJudgementCount: TestVerdictEvaluator.CountRequiredJudgements(_model, plannedSteps),
                ActualJudgementCount: judgements.Count,
                InvalidMeasurementCount: TestVerdictEvaluator.CountInvalidMeasurements(judgements)
                                        + (invalidEfficiency ? 1 : 0),
                MissingJudgementCount: TestVerdictEvaluator.CountMissingJudgements(_model, plannedSteps, judgements));
            var verdict = TestVerdictEvaluator.Evaluate(new TestVerdictInput(
                PlannedSteps: verdictStatistics.PlannedSteps,
                CompletedSteps: verdictStatistics.CompletedSteps,
                RequiredJudgementCount: verdictStatistics.RequiredJudgementCount,
                ActualJudgementCount: verdictStatistics.ActualJudgementCount,
                InvalidMeasurementCount: verdictStatistics.InvalidMeasurementCount,
                MissingJudgementCount: verdictStatistics.MissingJudgementCount,
                HasAnyFailure: judgements.Any(j => j.IsNg) || declaredFailure,
                DeclaredValuesParticipateInJudgement: _model.DeclaredValuesParticipateInJudgement,
                DeclaredMeasurementStepsExecuted: TestVerdictEvaluator.DeclaredMeasurementStepsExecuted(
                    _model, executedSteps)));

            // 操作员已确认「结束判 NG」：本台存在确定的 NG 判定项，终态必须是 Failed（测量 NG），
            // 不能因为剩余步骤被主动跳过而降级成 Incomplete（未完成/不可接受）。
            if (endedByManualNg && judgements.Any(j => j.IsNg))
            {
                verdict = new TestVerdictResult(
                    TestVerdict.Failed, TestVerdictReasonCodes.MeasurementFailed, verdictStatistics);
            }

            bool isNg = verdict.Verdict == TestVerdict.Failed;
            bool isRejected = verdict.Verdict is
                TestVerdict.Failed or TestVerdict.Invalid or TestVerdict.Incomplete or TestVerdict.EquipmentError;
            var overall = verdict.Verdict switch
            {
                TestVerdict.Passed => JudgementStatus.Ok,
                TestVerdict.Failed => JudgementStatus.Ng,
                _ => JudgementStatus.NotTested
            };
            record.TestValue = verdict.Verdict == TestVerdict.Passed ? "OK" : "NG";
            record.TestVerdict = verdict.Verdict.ToString();
            record.VerdictReasonCode = verdict.ReasonCode;
            record.ReasonCode = verdict.Verdict == TestVerdict.Invalid
                ? ReportReasonCodes.InvalidData
                : isNg ? FirstReasonCode(judgements) : string.Empty;
            record.TestEndedAt = DateTime.Now;
            record.SamplePointsJson = JsonSerializer.Serialize(_currentSamplePoints);

            string verdictStepMessage = verdict.Verdict switch
            {
                TestVerdict.Passed => L("StepTestFinish", "Test Finish"),
                TestVerdict.Failed => L("StepTestNg", "Test NG,Please Retest"),
                TestVerdict.NotTested => L("StepMeasurementOnly", "Measurement only - result is not judged"),
                TestVerdict.Invalid => L("StepVerdictInvalid", "Invalid measurement data - result is not acceptable"),
                TestVerdict.Incomplete => L("StepVerdictIncomplete", "Test incomplete - result is not acceptable"),
                _ => L("StepVerdictEquipmentError", "Equipment error - result is not acceptable")
            };

            // 测量判定 ≠ 放行：判定结束先强制撤销上一台可能残留的绿灯与 PLC 放行信号。
            // 绿灯只在条码确认、供电关闭确认、数据保存全部完成后，由 IProductReleasePolicy 决定点亮。
            _redLightCts?.Cancel();
            _redLightCts?.Dispose();
            _redLightCts = null;
            bool greenOffConfirmed = await TrySetChannelAsync(_ioMap.GreenLight, false, ct);
            await DeassertReleaseAsync(ct);
            if (isRejected)
            {
                _redLightCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                await TrySetChannelAsync(_ioMap.RedLight, true, ct);
                _redLightTask = TurnOffRedLightAfterDelayAsync(_model.NgTime, _redLightCts.Token);
            }

            // 启用待机接入检测时：测试结束保持待机供电（源输出 ON + 配方对应继电器闭合），
            // 设备状态按“待机供电已回读确认（闭合继电器、源输出 ON）”判定；确认失败则退回断电确认流程。
            // 未启用待机检测时维持原规则：自动切断供电并回读确认，未确认关闭则记为「输出未知」并禁止放行。
            bool supplySafeConfirmed;
            bool keepStandbyAfterTest = _settings.EnableStandbyProductDetection
                && !ManualTestMode
                && !IsEmergencyStopActive
                && await ConfirmStandbySupplyAsync(ct);
            if (keepStandbyAfterTest)
            {
                supplySafeConfirmed = true;
                _standbyDetectionArmed = false;
                _standbyDetectQualifiedAt = null;
                _standbyClearQualifiedAt = null;
            }
            else
            {
                supplySafeConfirmed = await TurnOffSupplyAsync(ct);
            }
            var releaseDeviceStatus = greenOffConfirmed && supplySafeConfirmed
                ? ReleaseDeviceStatus.Normal
                : ReleaseDeviceStatus.OutputUnknown;
            // 供电设定与闭环监控结果随规格快照冻结，报告可追溯试验供电条件
            spec.Supply = _supply.BuildSnapshot();
            spec.StabilityResults = _currentStabilityResults.ToList();
            spec.TestVerdict = verdict.Verdict.ToString();
            spec.TestVerdictReasonCode = verdict.ReasonCode;
            spec.PlannedStepCount = verdictStatistics.PlannedSteps;
            spec.CompletedStepCount = verdictStatistics.CompletedSteps;
            spec.RequiredJudgementCount = verdictStatistics.RequiredJudgementCount;
            spec.ActualJudgementCount = verdictStatistics.ActualJudgementCount;
            spec.InvalidMeasurementCount = verdictStatistics.InvalidMeasurementCount;
            spec.MissingJudgementCount = verdictStatistics.MissingJudgementCount;
            spec.ExecutedSteps = string.Join(',', _currentRunData.Steps
                .Select(x => x.Step).Distinct(StringComparer.OrdinalIgnoreCase));
            spec.MeasuredItems = string.Join(',', BuildMeasuredItemKeys(
                _currentRunData.Steps.Select(x => x.Step)));
            record.SpecSnapshotJson = spec.ToJson();

            bool isSimulation = ResolveIsSimulation(env);
            string sn = barcodeAtStart;
            bool barcodeConfirmed = !useBarcode
                || (!string.IsNullOrWhiteSpace(sn) && (IsBarcodeConfirmed?.Invoke() ?? true));
            if (useBarcode)
            {
                while (!barcodeConfirmed || string.IsNullOrEmpty(sn))
                {
                    if (RequestBarcodeAsync == null)
                    {
                        return await AbortBeforeReleaseAsync(
                            record, overall, releaseDeviceStatus, isSimulation, calib,
                            L("StepBarcodeRequired", "Barcode Required - Not Saved"), ct);
                    }

                    var prompted = await RequestBarcodeAsync();
                    string candidate = prompted?.Trim() ?? string.Empty;
                    if (candidate.Length == 0)
                    {
                        // 条码确认取消：不产生保存，也绝不产生正式合格放行信号。
                        return await AbortBeforeReleaseAsync(
                            record, overall, releaseDeviceStatus, isSimulation, calib,
                            L("StepBarcodeCancelled", "Barcode Cancelled - Not Saved"), ct);
                    }
                    sn = candidate;
                    barcodeConfirmed = true;
                }
            }
            record.Sn = useBarcode ? sn : recId;

            var outcomeAtFinalize = new TestOutcome
            {
                Measurement = overall,
                Validity = isSimulation
                    ? TestValidity.Invalid
                    : releaseDeviceStatus == ReleaseDeviceStatus.Normal
                        ? TestValidity.Valid
                        : TestValidity.PendingReview,
                SaveStatus = DataSaveStatus.Pending,
                DeviceStatus = releaseDeviceStatus,
                IsSimulation = isSimulation,
                BarcodeConfirmed = !useBarcode || barcodeConfirmed,
                BarcodeCancelled = false,
                CalibrationExpired = ProductReleasePolicy.IsCalibrationExpired(calib),
                AllowExpiredCalibration = AllowExpiredCalibration
            };

            // 进入收尾（条码已确认、正在落库）：统一先按当前待保存状态评估一次，绿灯保持熄灭。
            var pendingApplied = await ApplyReleaseOutcomeAsync(outcomeAtFinalize, record, applyTowerLights: true, ct);
            Publish(WithRelease(CurrentSnapshot with
            {
                Phase = TestPhase.Finalizing,
                OverallStatus = overall,
                TestVerdict = verdict.Verdict,
                VerdictReasonCode = verdict.ReasonCode,
                VerdictStatistics = verdictStatistics,
                CanContinueAfterNgHold = false,
                StepMessage = verdict.Verdict == TestVerdict.Passed
                    ? L("StepSavingResult", "Measurement OK, saving result...")
                    : verdictStepMessage
            }, pendingApplied.Outcome, pendingApplied.Decision, pendingApplied.ReasonCode));

            // 测量已经完成：先把完整结果连同原始数据快照一起冻结进 Journal，再去落库。
            // 「数据库写不进去 + 进程随后崩溃」时，重启能从 Journal 快照重新入待补存队列；
            // 原始数据（采样/步骤/事件/快照）归档写盘与明细入表转入后台队列，不再阻塞放行。
            TestRunData? finalizedRunData = FinalizeTestRunData(record, calib, calibrationSelection, env, startedAt);
            string? rawDataPath = null;
            bool journalPendingCommitted = false;
            if (journalRecId != null)
            {
                journalResultPending = true;
                await SafeJournalAsync(async () =>
                {
                    if (finalizedRunData != null)
                    {
                        // 流式写 raw.json/result.json，最后提交 ResultPending manifest。
                        await Journal!.MarkResultPendingAsync(record, finalizedRunData, ct);
                        string path = Journal.GetEntryPath(journalRecId);
                        if (File.Exists(path))
                        {
                            rawDataPath = path;
                            journalPendingCommitted = true;
                        }
                    }
                    else
                    {
                        await Journal!.MarkResultPendingAsync(record, rawRunDataJson: null, ct);
                        journalPendingCommitted = true;
                    }
                }, "result-pending");
            }

            // Journal 写失败（SafeJournalAsync 不阻断主流程）或未配置 Journal 时，
            // 必须在释放内存前把原始数据流式写到可靠落盘的兜底 spool 目录。
            if (finalizedRunData != null && rawDataPath == null)
            {
                rawDataPath = await TryWriteRawFallbackSpoolAsync(record, finalizedRunData, ct);
                if (journalRecId != null && !journalPendingCommitted)
                {
                    await SafeJournalAsync(
                        () => Journal!.MarkAbortedAsync(
                            journalRecId, "result-pending journal write failed; raw data persisted to fallback spool"),
                        "abort");
                }
            }

            string? persistFailure = null;
            if (TestCompletedAsync != null)
            {
                foreach (Func<TestRecord, Task> handler in TestCompletedAsync.GetInvocationList()
                             .Cast<Func<TestRecord, Task>>())
                {
                    try
                    {
                        await handler(record);
                    }
                    catch (Exception ex)
                    {
                        // 记下失败原因：下面不能再报「测试完成」。
                        // 落库失败的记录不会出现在历史里，操作员看到「完成」会以为已经入库，
                        // 等到查报告时才发现整条数据没了——这是产线上最难追溯的一类问题。
                        persistFailure ??= ex.Message;
                        LogMessage?.Invoke($"Result persistence callback failed: {ex.Message}");
                    }
                }
            }

            DataSaveStatus? reportedSave = GetRecordSaveStatus?.Invoke(record);
            DataSaveStatus saveStatus = reportedSave ?? (TestCompletedAsync == null
                ? DataSaveStatus.Pending
                : persistFailure == null ? DataSaveStatus.Saved : DataSaveStatus.Failed);

            bool journalMayComplete = journalRecId != null && persistFailure == null && TestCompletedAsync != null
                && (saveStatus == DataSaveStatus.Saved || isSimulation);

            // 主记录已落库（或确定不再重试）之后才启动后台原始数据持久化：
            // 一是避免明细写入抢占主记录的数据库写锁，二是保证放行关键路径上只有主记录写。
            // 队列只接收 RawDataJob（RecId + 已落盘文件路径），不再持有 TestRunData/JSON 闭包。
            if (finalizedRunData != null)
            {
                if (!string.IsNullOrEmpty(rawDataPath))
                {
                    EnqueueRawDataPersistence(recId, rawDataPath, journalMayComplete);
                }
                else
                {
                    LogMessage?.Invoke(
                        $"[RawData] Raw data for {recId} was not persisted to disk; background raw persistence skipped.");
                }
            }
            else if (journalMayComplete)
            {
                // 没有原始数据可写时维持原行为：主记录确认保存即可收口 Journal。
                await SafeJournalAsync(() => Journal!.MarkCompletedAsync(journalRecId!, ct), "complete");
                journalCompleted = true;
            }

            var finalApplied = await ApplyReleaseOutcomeAsync(
                pendingApplied.Outcome with { SaveStatus = saveStatus }, record, applyTowerLights: true, ct);

            bool finalOutputsSafe = finalApplied.Outcome.DeviceStatus == ReleaseDeviceStatus.Normal;
            string finalMessage = !finalOutputsSafe
                ? L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
                : saveStatus == DataSaveStatus.Failed || persistFailure != null
                    ? L("ErrResultNotSaved", "Test finished but the record was NOT saved - notify maintenance")
                    : isSimulation
                        ? L("MsgMockNotSaved", "MOCK MODE - result NOT saved")
                        : verdictStepMessage;

            Publish(WithRelease(CurrentSnapshot with
            {
                Phase = finalOutputsSafe ? TestPhase.Completed : TestPhase.Unsafe,
                IsWaitingPowerOff = false,
                OutputsSafe = finalOutputsSafe,
                OverallStatus = overall,
                TestVerdict = verdict.Verdict,
                VerdictReasonCode = verdict.ReasonCode,
                VerdictStatistics = verdictStatistics,
                StepMessage = finalMessage,
                // 收尾后旧的启动拒绝原因已失效，避免完成态仍显示「测试进行中」之类的拒绝提示。
                StartBlockReason = string.Empty,
                StartBlockReasonCode = string.Empty
            }, finalApplied.Outcome, finalApplied.Decision, finalApplied.ReasonCode));
            return record;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            if (IsEmergencyStopActive)
                RecordTestEvent("Safety", "EmergencyStop", "Emergency stop pressed; test aborted", success: false);
            await AbortTestAsync(
                IsEmergencyStopActive
                    ? L("ErrEmergencyStop", "Emergency stop pressed - test stopped, outputs reset")
                    : L("ErrTestCancelled", "Test cancelled - outputs reset"),
                CancellationToken.None);
            return null;
        }
        catch (TestConfigurationException ex)
        {
            // 配方/标定档在开测这一刻被判不合规（例如绑定档名在标定页被改名）。
            // 策略是 fail-fast：宁可不测，也不能用错系数算出 OK/NG —— 那是静默错数据。
            // 但提示必须能让现场行动，所以单独走一条文案，不并进“测试序列失败”。
            LogMessage?.Invoke($"Recipe configuration rejected: {ex.Message}");
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrConfigRejected", "Recipe configuration is invalid - test aborted"),
                CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"Test sequence failed: {ex}");
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrTestSequence", "Test sequence failed - outputs reset"),
                CancellationToken.None);
            return null;
        }
        finally
        {
            await StopRpmSamplingAsync();
            // 走到这里还没收口：测量中被打断或是异常路径。只对 Running 打 Aborted；
            // ResultPending 必须原样保留，里面的结果快照是恢复的唯一依据。
            if (journalRecId != null && !journalCompleted && !journalResultPending)
            {
                await SafeJournalAsync(
                    () => Journal!.MarkAbortedAsync(journalRecId, "Test ended before a result was produced"),
                    "abort");
            }

            testScope?.Dispose();
            Interlocked.Exchange(ref _isExecuting, 0);
            _sequenceGate.Release();
        }
    }

    /// <summary>Journal 是旁路可靠性设施：任何写入失败都不能改变测试与设备复位的主流程。</summary>
    private async Task SafeJournalAsync(Func<Task> action, string phase)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Journal] {phase} failed: {ex.Message}");
        }
    }

    /// <summary>把首个 NG 判定转换为报告原因码；数值越上限/下限分开，便于统计与筛选。</summary>
    private static string FirstReasonCode(IReadOnlyList<StepJudgement> judgements)
    {
        var first = judgements.FirstOrDefault(x => x.IsNg);
        if (first == null) return string.Empty;
        if (first.Value < first.Lo) return ReportReasonCodes.OutOfLowerLimit;
        if (first.Value > first.Hi) return ReportReasonCodes.OutOfUpperLimit;
        return ReportReasonCodes.InvalidData;
    }

    private async Task TurnOffRedLightAfterDelayAsync(int seconds, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, seconds)), ct);
            await TrySetChannelAsync(_ioMap.RedLight, false, ct);
        }
        catch (OperationCanceledException) { }
    }
}
