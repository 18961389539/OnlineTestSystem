namespace OnlineTestSystem.Core.Models;

/// <summary>标准样机比对中的单个项目结果。</summary>
public sealed record StandardSampleComparisonRow(
    string ItemKey,
    string Unit,
    double ReferenceValue,
    double MeasuredValue,
    double DeviationPct,
    bool Passed);

/// <summary>一次标准样机比对记录（写入审计 AfterJson；不修改标定系数）。</summary>
public sealed record StandardSampleComparisonRecord(
    string ProfileKey,
    string Box,
    string SampleId,
    string SourceStation,
    double TolerancePct,
    List<StandardSampleComparisonRow> Rows,
    bool Passed,
    string CalibrationVersion,
    DateTime ComparedAt);

public static class StandardSampleComparisonEvaluator
{
    public static StandardSampleComparisonRow EvaluateRow(
        string itemKey, string unit, double referenceValue, double measuredValue, double tolerancePct)
    {
        var evaluation = CalibrationVerificationEvaluator.Evaluate(referenceValue, measuredValue, tolerancePct);
        return new StandardSampleComparisonRow(
            itemKey, unit, referenceValue, measuredValue, evaluation.DeviationPct, evaluation.Passed);
    }

    public static bool AllPassed(IEnumerable<StandardSampleComparisonRow> rows)
    {
        var list = rows.ToList();
        return list.Count > 0 && list.All(x => x.Passed);
    }
}
