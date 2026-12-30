using System.Globalization;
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
        IDisposable? testScope = null;
        try
        {
            var scopeFactory = BeginTestScope;
            testScope = scopeFactory == null ? null : await scopeFactory(ct);
            bool useBarcode = IsUseBarcodeEnabled();
            string barcodeAtStart = GetCurrentBarcode()?.Trim() ?? string.Empty;
            var recId = TestRecordId.Create();
            var startedAt = DateTime.UtcNow;
            _lastSampleFailure = null;
            _stepIndex = 0;
            // 步数由「顺序表 ∩ 启用开关」算出来，与下面的执行循环同源。
            // 之前这里又手写了一遍五个开关，新增/调整步骤时极易与 IsStepEnabled 分叉。
            _totalSteps = _model.EffectiveStepOrder.Count(_model.IsStepEnabled);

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

            var calib = ResolveCalibrationProfile(initialElec.Voltage);
            _supply.ResetTelemetry();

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
            Publish(snap);

            if (!await InitCylindersAsync(ct))
            {
                await AbortTestAsync(_lastSampleFailure ?? L("ErrCylinderInit", "Cylinder Init Error - Test Fail"), ct);
                return null;
            }

            var spec = SpecSnapshot.From(_model, calib, env);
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
                SpecSnapshotJson = spec.ToJson()
            };

            // 顺序可配（v3.4）：按配方的 EffectiveStepOrder 依次执行，未启用的步骤跳过。
            // 每个步骤开头都会显式设置继电器通道，因此任意顺序都不会留下上一阶段的气路状态。
            var state = new TestRunState
            {
                Record = record,
                Calibration = calib,
                Environment = env,
                StartedAt = startedAt,
                Snapshot = snap
            };

            foreach (var step in _model.EffectiveStepOrder)
            {
                if (!_model.IsStepEnabled(step)) continue;

                bool stepOk = step switch
                {
                    TestSteps.Open => await RunOpenStepAsync(state, ct),
                    TestSteps.Vac => await RunVacuumStepAsync(state, ct),
                    _ => await RunEfficiencyStepAsync(state, step, ct)
                };
                if (!stepOk) return null;
            }

            snap = state.Snapshot;
            var judgements = state.Judgements;
            double exportP = state.ExportP, exportEta = state.ExportEta;
            string exportStep = state.ExportStep;

            // 总判定改为「任一判定项 NG 即 NG」：v3 起每个步骤按自己的限值判六项，
            // 只看六个汇总字段会漏掉效率 2 的功率超差这类情况。
            record.ExportP = Math.Round(exportP, 2);
            record.ExportEta = Math.Round(exportEta, 2).ToString("0.##");
            record.ExportAirWatts = Math.Round(state.ExportAirWatts, 2);
            bool isNg = judgements.Any(j => j.IsNg);

            // 欧标申报值核查：仅当配方开启「申报值参与判定」时纳入总判定；
            // 与报告核查共用 DeclaredValueVerifier，避免报告与记录结论不一致。
            if (_model.DeclaredValuesParticipateInJudgement)
            {
                double measuredEta = double.TryParse(
                    record.ExportEta, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedEta)
                    ? parsedEta
                    : 0;
                var declared = DeclaredValueVerifier.Verify(
                    _model.DeclaredInputPowerW,
                    _model.DeclaredSuctionPowerW,
                    _model.DeclaredEfficiencyPct,
                    _model.DeclaredVerificationTolerancePct,
                    record.TestOpenPower,
                    record.ExportP,
                    measuredEta);
                if (declared.Any(x => !x.Passed)) isNg = true;
            }

            var overall = isNg ? JudgementStatus.Ng : JudgementStatus.Ok;
            record.TestValue = isNg ? "NG" : "OK";

            if (isNg)
            {
                _redLightCts?.Cancel();
                _redLightCts?.Dispose();
                _redLightCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // 指示灯失败只记日志：此刻测量已完成、记录有效，不能因为灯没亮就丢弃结果
                await TrySetChannelAsync(_ioMap.RedLight, true, ct);
                await TrySetChannelAsync(_ioMap.GreenLight, false, ct);
                _redLightTask = TurnOffRedLightAfterDelayAsync(_model.NgTime, _redLightCts.Token);
            }
            else
            {
                await TrySetChannelAsync(_ioMap.RedLight, false, ct);
                await TrySetChannelAsync(_ioMap.GreenLight, true, ct);
            }

            // 测试结束自动切断供电（程控电源输出 + 两路 IO 供电），等待产品电流回落
            await TurnOffSupplyAsync(ct);
            // 供电设定与闭环监控结果随规格快照冻结，报告可追溯试验供电条件
            spec.Supply = _supply.BuildSnapshot();
            record.SpecSnapshotJson = spec.ToJson();

            string sn = barcodeAtStart;
            if (useBarcode)
            {
                while (string.IsNullOrEmpty(sn))
                {
                    if (RequestBarcodeAsync == null)
                    {
                        await AbortTestAsync(
                            L("StepBarcodeRequired", "Barcode Required - Not Saved"),
                            ct);
                        return null;
                    }

                    var prompted = await RequestBarcodeAsync();
                    if (prompted == null)
                    {
                        await AbortTestAsync(
                            L("StepBarcodeCancelled", "Barcode Cancelled - Not Saved"),
                            ct);
                        return null;
                    }
                    sn = prompted.Trim();
                }
            }
            record.Sn = useBarcode ? sn : recId;

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.Finalizing,
                OverallStatus = overall,
                StepMessage = isNg
                    ? L("StepTestNg", "Test NG,Please Retest")
                    : L("StepTestFinish", "Test Finish")
            });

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

            Publish(CurrentSnapshot with
            {
                Phase = TestPhase.Completed,
                IsWaitingPowerOff = false,
                StepMessage = persistFailure == null
                    ? CurrentSnapshot.StepMessage
                    : L("ErrResultNotSaved", "Test finished but the record was NOT saved - notify maintenance")
            });
            return record;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrTestCancelled", "Test cancelled - outputs reset"),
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
            testScope?.Dispose();
            Interlocked.Exchange(ref _isExecuting, 0);
            _sequenceGate.Release();
        }
    }

    /// <summary>
    /// 一次测试序列的共享状态。步骤顺序可配之后，五个步骤不再是一段顺序代码，
    /// 而是被分发器逐个调用，因此这些值必须有个共同载体。
    /// </summary>
    private sealed class TestRunState
    {
        public required TestRecord Record { get; init; }
        public required CalibrationProfile Calibration { get; init; }
        public required EnvironmentReading Environment { get; init; }
        public required DateTime StartedAt { get; init; }
        public required TestSnapshot Snapshot { get; set; }

        public List<StepJudgement> Judgements { get; } = new();

        /// <summary>效率档中吸入功率最大的一次（界面「吸入功率/效率」显示的就是它）。</summary>
        public double ExportP { get; set; }
        public double ExportEta { get; set; }
        public string ExportStep { get; set; } = string.Empty;

        /// <summary>各效率档中空气瓦特的最大值（美标 ASTM F558）。</summary>
        public double ExportAirWatts { get; set; }
    }

    /// <summary>
    /// 按步骤设置继电器通道。顺序可配之后这里必须显式穷举每一步的气路组合，
    /// 不能依赖「上一步留下的状态」。
    /// </summary>
    private async Task<bool> ApplyStepChannelsAsync(string step, CancellationToken ct)
    {
        // 与配方页「预演执行计划」共用同一份通道表：现场看到的次序/气路就是机器要跑的。
        // foreach 里提前返回保留了原来的 && 短路语义（某路失败就不再继续设后面的路）。
        foreach (var (channel, on) in TestSteps.Channels(step, _ioMap))
        {
            if (!await TrySetChannelAsync(channel, on, ct)) return false;
        }
        return true;
    }

    /// <summary>全开步骤：孔板 OpenHosize，判六项（含吸入功率/效率）。</summary>
    private async Task<bool> RunOpenStepAsync(TestRunState ctx, CancellationToken ct)
    {
        _stepIndex++;
        if (!await ApplyStepChannelsAsync(TestSteps.Open, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(L("StepFullOpen", "Full Open Test"),
                TestSteps.Duration(_model, TestSteps.Open), ctx.StartedAt, ct))
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: false, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            TestSteps.HoleSize(_model, TestSteps.Open),
            avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.EffectiveTestVoltage, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double rawEta = AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power);

        // 系数作用点统一走 CalibrationMath：标定页的试算预览用的是同一份实现，
        // 界面另写一遍必然与实际判定漂移。
        double qVal = CalibrationMath.ApplyFlow(ctx.Calibration, res.TestQ_Ls, res.TestQ_M3Min, _model.FlowUnit);
        double pVal = CalibrationMath.ApplyPower(ctx.Calibration, avgElec.Power);
        double curVal = CalibrationMath.ApplyCurrent(ctx.Calibration, avgElec.Current);
        double vacVal = CalibrationMath.ApplyVacuum(res.CorrectH, _model.VacuumUnit);
        // 全开阶段同样能算出吸入功率与效率（同一组压力/功率/孔径），以前只是没记录。
        double openP2 = CalibrationMath.ApplyInletPower(ctx.Calibration, res.TestP2);
        double openEta = CalibrationMath.ApplyEfficiency(ctx.Calibration, rawEta);

        // 留存"系数生效前"的一组读数：标定页据此做 What-If，不改任何判定路径。
        LastRawSample = new CalibrationRawSample(
            Flow_Ls: res.TestQ_Ls,
            Flow_M3Min: res.TestQ_M3Min,
            Power: avgElec.Power,
            Current: avgElec.Current,
            RawP2: res.TestP2,
            RawEta: rawEta,
            CorrectH: res.CorrectH,
            UnitIsLiterPerSec: _model.UnitIsLiterPerSec,
            FlowUnit: _model.FlowUnit);

        var limits = _model.GetStepLimit(TestSteps.Open);
        var qStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Flow, qVal, limits.QLo, limits.QHi);
        var pStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Power, pVal, limits.PowerLo, limits.PowerHi);
        var cStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Current, curVal, limits.CurLo, limits.CurHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Vacuum, vacVal, limits.VacLo, limits.VacHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletPower, openP2, limits.P2Lo, limits.P2Hi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletEfficiency, openEta, limits.EfficLo, limits.EfficHi);

        ctx.Record.TestQ = Math.Round(qVal, 2);
        ctx.Record.TestOpenPower = Math.Round(pVal, 2);
        ctx.Record.TestOpenCurrent = Math.Round(curVal, 2);
        ctx.Record.TestOpenVac = vacVal;
        ctx.Record.TestOpenP2 = Math.Round(openP2, 2);
        ctx.Record.TestOpenEta = Math.Round(openEta, 2);

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = L("StepFullOpenFinish", "Full Open Test Finish"),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            OpenFlow = MeasuredField.FromValue(qVal, qStatus),
            OpenPower = MeasuredField.FromValue(pVal, pStatus),
            OpenCurrent = MeasuredField.FromValue(curVal, cStatus),
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    /// <summary>
    /// 效率档步骤（效率1/2/3）。三档的差异只有孔板、时长、通道组合和记录字段，
    /// 顺序可配之后必须合并成一个方法，否则「谁先执行」的规则会散落在三处。
    /// </summary>
    private async Task<bool> RunEfficiencyStepAsync(TestRunState ctx, string step, CancellationToken ct)
    {
        var (label, time, hole) = EfficiencyMeta(step);

        _stepIndex++;
        if (!await ApplyStepChannelsAsync(step, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(label, time, ctx.StartedAt, ct))
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: false, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            hole, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.RotateVol, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double p2 = CalibrationMath.ApplyInletPower(ctx.Calibration, res.TestP2);
        // 效率分子必须用未乘 KP2 的原始 TestP2（对应 VB6 ComputeEta 读 g_AirPara.TestP2）
        double eta = CalibrationMath.ApplyEfficiency(
            ctx.Calibration, AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power));
        double power = Math.Round(avgElec.Power, 2);
        double current = Math.Round(avgElec.Current, 2);
        // 效率档风量按配方单位（L/s / m³/min / CFM）换算；KOpenQ 是全开风量专属系数，不作用于效率档。
        // 真空度按标准单位（国标/欧标 kPa，美标 inH₂O）换算后记录与判定。
        double flow = Math.Round(FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, _model.FlowUnit), 2);
        double vacuum = Math.Round(FlowUnitConverter.VacuumFromKpa(avgH, _model.VacuumUnit), 2);

        // 美标 ASTM F558 空气瓦特 = CFM × inH₂O ÷ 8.5，取各效率档最大值
        double airWatts = FlowUnitConverter.AirWatts(
            FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, FlowUnit.Cfm),
            FlowUnitConverter.VacuumFromKpa(avgH, PressureUnit.InH2O));
        ctx.ExportAirWatts = Math.Max(ctx.ExportAirWatts, airWatts);

        AssignEfficiencyRecord(ctx.Record, step, p2, eta, power, current, flow, vacuum);

        var limits = _model.GetStepLimit(step);
        JudgeEfficiencyStep(ctx.Judgements, limits, p2, eta, power, current, flow, vacuum);

        // 旧规则是「效率1 无条件赋值，2/3 只在更大时覆盖」，隐含了固定顺序。
        // 顺序可配后改成「第一个执行到的效率档无条件赋值」，语义与默认顺序完全一致。
        if (string.IsNullOrEmpty(ctx.ExportStep) || p2 > ctx.ExportP)
        {
            ctx.ExportP = p2;
            ctx.ExportEta = eta;
            ctx.ExportStep = step;
        }

        var exportLimits = _model.GetStepLimit(ctx.ExportStep);
        var p2Flag = FlagIf(exportLimits, JudgeItemKeys.InletPower, ctx.ExportP, exportLimits.P2Lo, exportLimits.P2Hi);
        var etaFlag = FlagIf(exportLimits, JudgeItemKeys.InletEfficiency, ctx.ExportEta, exportLimits.EfficLo, exportLimits.EfficHi);

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = EfficiencyFinishMessage(step),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            InletPower = MeasuredField.FromValue(ctx.ExportP, p2Flag),
            InletEfficiency = MeasuredField.FromValue(ctx.ExportEta, etaFlag),
            InletLimitStep = ctx.ExportStep,
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    /// <summary>全闭步骤：无孔板，风量/吸入功率/效率按 0 参与判定。</summary>
    private async Task<bool> RunVacuumStepAsync(TestRunState ctx, CancellationToken ct)
    {
        _stepIndex++;
        if (!await ApplyStepChannelsAsync(TestSteps.Vac, ct))
        {
            await AbortTestAsync(L("ErrCylinderSwitch", "Cylinder Switch Error - Test Fail"), ct);
            return false;
        }

        if (!await WaitPhaseAsync(L("StepVacuum", "Vacuum Test"),
                TestSteps.Duration(_model, TestSteps.Vac), ctx.StartedAt, ct))
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrPowerOff", "Power Off - Test Fail"), ct);
            return false;
        }

        var samples = await CollectSamplesAsync(3, ctx.Calibration.KShutH, applyShutH: true, ct);
        if (samples == null)
        {
            await AbortTestAsync(_lastSampleFailure ?? L("ErrSample", "Sample Error - Test Fail"), ct);
            return false;
        }

        var avgElec = samples.Value.AvgElectric;
        var avgH = AirParaCalculator.AggregateVacuumH(samples.Value.Pressures, _model.LegacyDivideMaxHBy3);
        var res = AirParaCalculator.ComputeIec(new IecComputeInput(
            0, avgElec.Voltage, avgElec.Current, avgElec.Power, avgH,
            _model.EffectiveTestVoltage, ctx.Environment.Temperature, ctx.Environment.Humidity,
            ctx.Environment.AtmosphericPressure));

        double hVal = CalibrationMath.ApplyVacuum(res.CorrectH, _model.VacuumUnit);
        double vacQ = Math.Round(FlowUnitConverter.FromLitersPerSecond(res.TestQ_Ls, _model.FlowUnit), 2);
        double vacP2 = CalibrationMath.ApplyInletPower(ctx.Calibration, res.TestP2);
        double vacEta = CalibrationMath.ApplyEfficiency(
            ctx.Calibration, AirParaCalculator.RecomputeEta(res.TestP2, avgElec.Power));
        double vacPower = Math.Round(avgElec.Power, 2);
        double vacCurrent = Math.Round(avgElec.Current, 2);

        var limits = _model.GetStepLimit(TestSteps.Vac);
        var hStatus = JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Vacuum, hVal, limits.VacLo, limits.VacHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Power, vacPower, limits.PowerLo, limits.PowerHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Current, vacCurrent, limits.CurLo, limits.CurHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.Flow, vacQ, limits.QLo, limits.QHi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletPower, vacP2, limits.P2Lo, limits.P2Hi);
        JudgeIf(ctx.Judgements, limits, JudgeItemKeys.InletEfficiency, vacEta, limits.EfficLo, limits.EfficHi);

        ctx.Record.TestVacuum = hVal;
        ctx.Record.TestVacPower = vacPower;
        ctx.Record.TestVacCurrent = vacCurrent;
        ctx.Record.TestVacQ = vacQ;
        ctx.Record.TestVacP2 = vacP2;
        ctx.Record.TestVacEta = vacEta;

        ctx.Snapshot = CurrentSnapshot with
        {
            ElapsedSeconds = (int)(DateTime.UtcNow - ctx.StartedAt).TotalSeconds,
            StepMessage = L("StepVacuumFinish", "Vacuum Test Finish"),
            StepIndex = _stepIndex,
            TotalSteps = _totalSteps,
            StepProgress = 1,
            StepRemainingSeconds = 0,
            MaxVacuum = MeasuredField.FromValue(hVal, hStatus),
            StepJudgements = ctx.Judgements.ToArray()
        };
        Publish(ctx.Snapshot);
        return true;
    }

    private (string Label, int Time, double Hole) EfficiencyMeta(string step) => (
        step switch
        {
            TestSteps.Eta1 => L("StepEfficiency1", "Efficiency 1 Test"),
            TestSteps.Eta2 => L("StepEfficiency2", "Efficiency 2 Test"),
            _ => L("StepEfficiency3", "Efficiency 3 Test")
        },
        // 时长与孔板走共享映射，预演面板拿到的就是这里的数字。
        TestSteps.Duration(_model, step),
        TestSteps.HoleSize(_model, step));

    private string EfficiencyFinishMessage(string step) => step switch
    {
        TestSteps.Eta1 => L("StepEfficiencyFinish", "Efficiency Test Finish"),
        TestSteps.Eta2 => L("StepEfficiency2Finish", "Efficiency 2 Test Finish"),
        _ => L("StepEfficiency3Finish", "Efficiency 3 Test Finish")
    };

    /// <summary>三档效率各自写自己的记录字段，不能混用（报告与回算都按这些列取数）。</summary>
    private static void AssignEfficiencyRecord(
        TestRecord record, string step,
        double p2, double eta, double power, double current, double flow, double vacuum)
    {
        switch (step)
        {
            case TestSteps.Eta1:
                record.TestP2 = Math.Round(p2, 2);
                record.TestEta = Math.Round(eta, 2);
                record.TestPow1 = power;
                record.TestCur1 = current;
                record.TestQ1 = flow;
                record.TestVacuum1 = vacuum;
                break;
            case TestSteps.Eta2:
                record.TestP22 = Math.Round(p2, 2);
                record.TestEta2 = Math.Round(eta, 2);
                record.TestPow2 = power;
                record.TestCur2 = current;
                record.TestQ2 = flow;
                record.TestVacuum2 = vacuum;
                break;
            case TestSteps.Eta3:
                record.TestP3 = Math.Round(p2, 2);
                record.TestEta3 = Math.Round(eta, 2);
                record.TestPow3 = power;
                record.TestCur3 = current;
                record.TestQ3 = flow;
                record.TestVacuum3 = vacuum;
                break;
        }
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
