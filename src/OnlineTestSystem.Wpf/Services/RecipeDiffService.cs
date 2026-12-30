using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>一条配方差异：分区、目标（步骤 · 指标）、前后值与备注。</summary>
public sealed record RecipeChange(string Section, string Target, string? Before, string? After, string Note = "")
{
    public string BeforeText => string.IsNullOrWhiteSpace(Before) ? "—" : Before;

    public string AfterText => string.IsNullOrWhiteSpace(After) ? "—" : After;
}

/// <summary>
/// 配方结构级差异。供「保存生产中机种前的变更摘要」「历史版本摘要」「双配方对比」共用。
/// <para>
/// 不能直接用 <see cref="AuditDiff"/>：它是按 JSON 顶层键比较的，
/// StepLimits / StepOrder 只会显示成两坨 JSON，现场看不出改了哪一步、哪一项。
/// </para>
/// </summary>
public static class RecipeDiffService
{
    public static IReadOnlyList<RecipeChange> Compare(VacuumModelSetting? before, VacuumModelSetting after)
    {
        var changes = new List<RecipeChange>();
        if (before == null) return changes;

        before.EnsureStepLimits();
        after.EnsureStepLimits();

        string basic = Loc.T("GrpBasicInfo", "Basic Info");
        string steps = Loc.T("GrpStepLimits", "Steps & Limits");
        string caliber = Loc.T("GrpAdvancedCaliber", "Advanced Caliber");
        string output = Loc.T("GrpTestCaliber", "Caliber & Output");

        // ── 基础信息 ────────────────────────────────────────────────────
        AddIfChanged(changes, basic,
            Loc.T("LblLineNumColon", "Line number"),
            before.LineNum.ToString(CultureInfo.CurrentCulture),
            after.LineNum.ToString(CultureInfo.CurrentCulture));
        AddIfChanged(changes, basic,
            Loc.T("LblRatedVoltage", "Rated voltage"),
            N(before.RotateVol), N(after.RotateVol));
        AddIfChanged(changes, basic,
            Loc.T("LblPowerSupplyType", "Power supply"),
            SupplyType(before.PowerSupplyType), SupplyType(after.PowerSupplyType));
        AddIfChanged(changes, basic,
            Loc.T("LblFlowUnit", "Flow unit"),
            FlowUnitConverter.Label(before.FlowUnit), FlowUnitConverter.Label(after.FlowUnit));
        AddIfChanged(changes, basic,
            Loc.T("LblStandard", "Standard"),
            StandardLabel(before.Standard), StandardLabel(after.Standard));
        AddIfChanged(changes, basic,
            Loc.T("LblRatedFrequency", "Rated frequency"),
            $"{N(before.RatedFrequencyHz)} Hz", $"{N(after.RatedFrequencyHz)} Hz");
        AddIfChanged(changes, basic,
            Loc.T("LblVoltageTolerance", "Voltage tolerance"),
            $"{N(before.VoltageTolerancePct)} %", $"{N(after.VoltageTolerancePct)} %");
        AddIfChanged(changes, basic,
            Loc.T("LblFrequencyTolerance", "Frequency tolerance"),
            $"{N(before.FrequencyTolerancePct)} %", $"{N(after.FrequencyTolerancePct)} %");
        AddIfChanged(changes, basic,
            Loc.T("LblCurrentLimit", "Current limit"),
            $"{N(before.CurrentLimitA)} A", $"{N(after.CurrentLimitA)} A");
        AddIfChanged(changes, basic,
            Loc.T("LblSupplyMode", "Supply mode"),
            SupplyModeLabel(before.SupplyMode), SupplyModeLabel(after.SupplyMode));
        AddIfChanged(changes, basic, Loc.T("LblDeclaredInputPower", "Declared input power"),
            N(before.DeclaredInputPowerW), N(after.DeclaredInputPowerW));
        AddIfChanged(changes, basic, Loc.T("LblDeclaredSuctionPower", "Declared suction power"),
            N(before.DeclaredSuctionPowerW), N(after.DeclaredSuctionPowerW));
        AddIfChanged(changes, basic, Loc.T("LblDeclaredEfficiency", "Declared efficiency"),
            N(before.DeclaredEfficiencyPct), N(after.DeclaredEfficiencyPct));
        AddIfChanged(changes, basic, Loc.T("LblDeclaredTolerance", "Declared tolerance"),
            N(before.DeclaredVerificationTolerancePct), N(after.DeclaredVerificationTolerancePct));
        AddIfChanged(changes, basic, Loc.T("LblDeclaredInJudgement", "Declared values in judgement"),
            B(before.DeclaredValuesParticipateInJudgement), B(after.DeclaredValuesParticipateInJudgement));
        AddIfChanged(changes, basic, Loc.T("LblBatteryProduct", "Battery product"),
            B(before.IsBatteryProduct), B(after.IsBatteryProduct));
        AddIfChanged(changes, basic, Loc.T("LblVoltageRange", "Rated voltage range"),
            VoltageRange(before), VoltageRange(after));
        AddIfChanged(changes, basic,
            Loc.T("LblCalibrationProfile", "Calibration profile"),
            Calibration(before.CalibrationProfileKey), Calibration(after.CalibrationProfileKey));

        // ── 步骤顺序 ────────────────────────────────────────────────────
        string beforeOrder = string.Join(" → ", before.EffectiveStepOrder.Select(StepLabel));
        string afterOrder = string.Join(" → ", after.EffectiveStepOrder.Select(StepLabel));
        AddIfChanged(changes, steps, Loc.T("LblFlowOrder", "Execution order"), beforeOrder, afterOrder);

        // ── 每步启用/时长/孔径/判定项/限值 ────────────────────────────────
        foreach (string step in TestSteps.All)
        {
            string label = StepLabel(step);
            CompareStepScalars(changes, steps, step, label, before, after);

            var beforeLimit = before.GetStepLimit(step);
            var afterLimit = after.GetStepLimit(step);

            string beforeJudged = FormatJudged(beforeLimit);
            string afterJudged = FormatJudged(afterLimit);
            AddIfChanged(changes, steps, $"{label} · {Loc.T("LblJudgedItems", "Judged items")}",
                beforeJudged, afterJudged);

            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                Loc.T("LblPowerCol", "Power"), beforeLimit.PowerLo, beforeLimit.PowerHi,
                afterLimit.PowerLo, afterLimit.PowerHi, JudgeItemKeys.Power);
            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                Loc.T("LblCurrentCol", "Current"), beforeLimit.CurLo, beforeLimit.CurHi,
                afterLimit.CurLo, afterLimit.CurHi, JudgeItemKeys.Current);
            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                FlowItemLabel(before), beforeLimit.QLo, beforeLimit.QHi,
                afterLimit.QLo, afterLimit.QHi, JudgeItemKeys.Flow);
            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                Loc.T("LblVacuumCol", "Vacuum"), beforeLimit.VacLo, beforeLimit.VacHi,
                afterLimit.VacLo, afterLimit.VacHi, JudgeItemKeys.Vacuum);
            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                Loc.T("LblInletPowerCol", "Inlet power"), beforeLimit.P2Lo, beforeLimit.P2Hi,
                afterLimit.P2Lo, afterLimit.P2Hi, JudgeItemKeys.InletPower);
            CompareLimitPair(changes, steps, label, beforeLimit, afterLimit,
                Loc.T("LblInletEfficiencyCol", "Inlet efficiency"), beforeLimit.EfficLo, beforeLimit.EfficHi,
                afterLimit.EfficLo, afterLimit.EfficHi, JudgeItemKeys.InletEfficiency);
        }

        // ── 高级口径 ────────────────────────────────────────────────────
        AddIfChanged(changes, caliber, Loc.T("ChkLegacyVacDiv3", "Legacy vacuum ÷3"),
            B(before.LegacyDivideMaxHBy3), B(after.LegacyDivideMaxHBy3));
        AddIfChanged(changes, caliber, Loc.T("LblDcThreshold", "DC threshold"),
            N(before.DcVoltageThreshold), N(after.DcVoltageThreshold));
        AddIfChanged(changes, caliber, Loc.T("LblDcMultiplier", "DC series multiplier"),
            N(before.DcSeriesMultiplier), N(after.DcSeriesMultiplier));

        // ── 输出 / 标签 ─────────────────────────────────────────────────
        AddIfChanged(changes, output, Loc.T("LblAlarmDuration", "Alarm duration"),
            before.NgTime.ToString(CultureInfo.CurrentCulture),
            after.NgTime.ToString(CultureInfo.CurrentCulture));
        AddIfChanged(changes, output, Loc.T("ChkUseBarcode", "Use barcode"),
            B(before.UseBarcode), B(after.UseBarcode));

        string beforeLabel = $"{N(before.LabelWidthMm)}×{N(before.LabelHeightMm)} mm";
        string afterLabel = $"{N(after.LabelWidthMm)}×{N(after.LabelHeightMm)} mm";
        AddIfChanged(changes, output, Loc.T("LblLabelSize", "Label size"), beforeLabel, afterLabel);
        AddIfChanged(changes, output, Loc.T("ChkAutoPrintLabel", "Auto print label"),
            B(before.AutoPrintLabel), B(after.AutoPrintLabel));

        return changes;
    }

    /// <summary>单行是否相对基线有变化，用于表格左侧的高亮条。</summary>
    public static bool StepHasChanges(VacuumModelSetting baseline, ModelStepRow row)
    {
        baseline.EnsureStepLimits();

        GetStepScalars(baseline, row.Step, out bool enabled, out int time, out double hole);
        if (row.IsEnabled != enabled || row.Time != time) return true;
        if (row.HasHole && Math.Abs(row.Hole - hole) > 1e-9) return true;

        var before = baseline.GetStepLimit(row.Step);
        var after = row.ToLimit();

        if (before.EffectiveItems.Count != after.EffectiveItems.Count
            || !before.EffectiveItems.All(x => after.EffectiveItems.Contains(x, StringComparer.OrdinalIgnoreCase)))
            return true;

        return before.PowerLo != after.PowerLo || before.PowerHi != after.PowerHi
            || before.CurLo != after.CurLo || before.CurHi != after.CurHi
            || before.QLo != after.QLo || before.QHi != after.QHi
            || before.VacLo != after.VacLo || before.VacHi != after.VacHi
            || before.P2Lo != after.P2Lo || before.P2Hi != after.P2Hi
            || before.EfficLo != after.EfficLo || before.EfficHi != after.EfficHi;
    }

    private static void CompareStepScalars(
        List<RecipeChange> changes,
        string section,
        string step,
        string label,
        VacuumModelSetting before,
        VacuumModelSetting after)
    {
        GetStepScalars(before, step, out bool beforeEnabled, out int beforeTime, out double beforeHole);
        GetStepScalars(after, step, out bool afterEnabled, out int afterTime, out double afterHole);

        AddIfChanged(changes, section, $"{label} · {Loc.T("ColEnabled", "Enabled")}",
            B(beforeEnabled), B(afterEnabled));
        AddIfChanged(changes, section, $"{label} · {Loc.T("ColTestDuration", "Time (s)")}",
            beforeTime.ToString(CultureInfo.CurrentCulture),
            afterTime.ToString(CultureInfo.CurrentCulture));

        if (step != TestSteps.Vac)
        {
            AddIfChanged(changes, section, $"{label} · {Loc.T("ColHoleSize", "Hole (mm)")}",
                N(beforeHole), N(afterHole));
        }
    }

    private static void CompareLimitPair(
        List<RecipeChange> changes,
        string section,
        string stepLabel,
        ModelStepLimit beforeLimit,
        ModelStepLimit afterLimit,
        string itemLabel,
        double beforeLo,
        double beforeHi,
        double afterLo,
        double afterHi,
        string itemKey)
    {
        if (beforeLo == afterLo && beforeHi == afterHi) return;

        bool judged = beforeLimit.IsJudged(itemKey) || afterLimit.IsJudged(itemKey);
        string note = judged
            ? string.Empty
            : Loc.T("LblNotJudged", "Not judged");
        changes.Add(new RecipeChange(
            section,
            $"{stepLabel} · {itemLabel}",
            $"{N(beforeLo)} ~ {N(beforeHi)}",
            $"{N(afterLo)} ~ {N(afterHi)}",
            note));
    }

    private static void GetStepScalars(
        VacuumModelSetting model,
        string step,
        out bool enabled,
        out int time,
        out double hole)
    {
        switch (step)
        {
            case TestSteps.Open:
                enabled = model.EnableOpenTest; time = model.QTime; hole = model.OpenHosize; break;
            case TestSteps.Eta1:
                enabled = model.EnableEta1Test; time = model.EtaTime; hole = model.PHosize; break;
            case TestSteps.Eta2:
                enabled = model.EnableEta2Test; time = model.EtaTime2; hole = model.PHosize2; break;
            case TestSteps.Eta3:
                enabled = model.EnableEta3Test; time = model.EtaTime3; hole = model.PHosize3; break;
            default:
                enabled = model.EnableVacTest; time = model.VacTime; hole = 0; break;
        }
    }

    private static void AddIfChanged(
        List<RecipeChange> changes,
        string section,
        string target,
        string? before,
        string? after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal)) return;
        changes.Add(new RecipeChange(section, target, before, after));
    }

    private static string FormatJudged(ModelStepLimit limit)
        => string.Join(", ", TestSteps.ItemOrder
            .Where(limit.IsJudged)
            .Select(ItemLabel));

    private static string StepLabel(string step) => step switch
    {
        TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
        TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
        TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
        TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
        _ => Loc.T("ChkFullClosedVac", "Full Closed Test")
    };

    private static string ItemLabel(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => Loc.T("LblPowerCol", "Power"),
        JudgeItemKeys.Current => Loc.T("LblCurrentCol", "Current"),
        JudgeItemKeys.Flow => Loc.T("LblFlowCol", "Air flow"),
        JudgeItemKeys.Vacuum => Loc.T("LblVacuumCol", "Vacuum"),
        JudgeItemKeys.InletPower => Loc.T("LblInletPowerCol", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblInletEfficiencyCol", "Inlet efficiency"),
        _ => itemKey
    };

    private static string FlowItemLabel(VacuumModelSetting model)
        => $"{Loc.T("LblFlowCol", "Air flow")} ({FlowUnitConverter.Label(model.FlowUnit)})";

    private static string StandardLabel(TestStandard standard)
        => $"{TestStandardCatalog.CodeOf(standard)} · {TestStandardCatalog.Get(standard).MethodName}";

    private static string SupplyModeLabel(SupplyMode mode) => mode switch
    {
        SupplyMode.Programmable => Loc.T("SupplyModeProgrammable", "Programmable supply"),
        SupplyMode.Relay => Loc.T("SupplyModeRelay", "IO relay"),
        _ => Loc.T("SupplyModeAuto", "Auto")
    };

    private static string Calibration(string? key)
        => string.IsNullOrWhiteSpace(key)
            ? Loc.T("CalibAuto", "Auto (by measured voltage)")
            : key;

    private static string SupplyType(PowerSupplyType type)
        => type == PowerSupplyType.Dc
            ? Loc.T("LblSupplyDc", "DC supply")
            : Loc.T("LblSupplyAc", "AC supply");

    private static string VoltageRange(VacuumModelSetting model)
        => model.HasRatedVoltageRange
            ? $"{N(model.RatedVoltageMin)}–{N(model.RatedVoltageMax)} V"
            : "—";

    private static string B(bool value)
        => value ? Loc.T("LblChannelOn", "On") : Loc.T("LblChannelOff", "Off");

    private static string N(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
