using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 质量统计/SPC 使用的「规格版本键」。
///
/// 凡是会改变测量值口径或判定口径的快照字段都必须进入版本键，否则两批不可比的数据
/// 会被算进同一个 Cpk / 控制图，σ 被系统性抬高：
/// · 启用步骤、执行顺序、各步骤限值与判定项、孔径；
/// · 算法口径（真空聚合、公式版本、孔板厚度）、适用标准与单位；
/// · 标定档 / 测试箱型、试验电压与电压范围、供电类型；
/// · 自适应稳定判定参数。
///
/// 键采用 v2: 前缀 + SHA-256 前 128 位十六进制，长度固定且不触碰 1000 字符列上限。
/// </summary>
public static class QualitySpecVersion
{
    public const string Prefix = "v2:";

    public static string KeyOf(SpecSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var sb = new StringBuilder(1024);
        Field(sb, "steps", snapshot.Steps);
        Field(sb, "order", snapshot.StepOrderKey);
        Field(sb, "caliber", snapshot.AlgorithmCaliberKey);
        Field(sb, "std", snapshot.StandardKey);
        Field(sb, "unit", snapshot.FlowUnitKey);
        Field(sb, "profile", snapshot.CalibrationProfile);
        Field(sb, "box", snapshot.TestBox);
        Number(sb, "testV", snapshot.TestVoltage);
        Number(sb, "freq", snapshot.RatedFrequencyHz);
        Number(sb, "vtol", snapshot.VoltageTolerancePct);
        Field(sb, "battery", snapshot.IsBatteryProduct ? "1" : "0");
        Number(sb, "ratedV", snapshot.RatedVoltage);
        Number(sb, "ratedMin", snapshot.RatedVoltageMin);
        Number(sb, "ratedMax", snapshot.RatedVoltageMax);
        Field(sb, "supply", snapshot.Supply?.SupplyType ?? string.Empty);
        Field(sb, "substitute", snapshot.Supply?.BatterySubstitute == true ? "1" : "0");

        if (snapshot.AdaptiveStability is { } adaptive)
        {
            Field(sb, "adapt", adaptive.Enabled ? "1" : "0");
            Field(sb, "adaptSteps", adaptive.AllowedSteps);
            Number(sb, "adaptMin", adaptive.MinWaitMs);
            Number(sb, "adaptMax", adaptive.MaxWaitMs);
            Number(sb, "adaptWin", adaptive.WindowSize);
            Number(sb, "adaptStable", adaptive.StableWindows);
            Number(sb, "adaptPower", adaptive.PowerFluctuationPct);
            Number(sb, "adaptVac", adaptive.VacuumFluctuationPct);
            Number(sb, "adaptInterval", adaptive.SamplingIntervalMs);
        }

        if (snapshot.HasStepLimits)
        {
            // 按固定步骤顺序 + 未知步骤字典序规范化，避免只是集合顺序不同就拆成两个版本。
            var limits = snapshot.StepLimits
                .Where(x => x != null)
                .OrderBy(x => Array.IndexOf(TestSteps.All, x.Step) is var i && i >= 0 ? i : int.MaxValue)
                .ThenBy(x => x.Step, StringComparer.OrdinalIgnoreCase);
            foreach (var limit in limits)
                AppendStepLimit(sb, limit);
        }
        else
        {
            // 老快照没有分步限值，判定走 6 个全局字段：保留旧口径并纳入版本键。
            foreach (var (name, value) in LegacyLimits(snapshot))
                Number(sb, name, value);
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Prefix + Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    private static void AppendStepLimit(StringBuilder sb, SpecStepLimit limit)
    {
        Field(sb, "step", limit.Step.ToUpperInvariant());
        Number(sb, "hole", limit.HoleSizeMm);
        // 只记录「实际判定哪些项」的 6 个布尔位：空串与显式默认集合等价，不应拆版本。
        foreach (string item in TestSteps.ItemOrder)
            Field(sb, "judge:" + item, limit.IsJudged(item) ? "1" : "0");
        Number(sb, "powLo", limit.PowerLo);
        Number(sb, "powHi", limit.PowerHi);
        Number(sb, "curLo", limit.CurLo);
        Number(sb, "curHi", limit.CurHi);
        Number(sb, "qLo", limit.QLo);
        Number(sb, "qHi", limit.QHi);
        Number(sb, "vacLo", limit.VacLo);
        Number(sb, "vacHi", limit.VacHi);
        Number(sb, "p2Lo", limit.P2Lo);
        Number(sb, "p2Hi", limit.P2Hi);
        Number(sb, "etaLo", limit.EfficLo);
        Number(sb, "etaHi", limit.EfficHi);
    }

    private static IEnumerable<(string Name, double Value)> LegacyLimits(SpecSnapshot s)
    {
        yield return ("qLo", s.QLo);
        yield return ("qHi", s.QHi);
        yield return ("powLo", s.OpenPowerLo);
        yield return ("powHi", s.OpenPowerHi);
        yield return ("curLo", s.OpenCurrentLo);
        yield return ("curHi", s.OpenCurrentHi);
        yield return ("p2Lo", s.P2Lo);
        yield return ("p2Hi", s.P2Hi);
        yield return ("etaLo", s.EtaLo);
        yield return ("etaHi", s.EtaHi);
        yield return ("vacLo", s.VacuumLo);
        yield return ("vacHi", s.VacuumHi);
    }

    private static void Field(StringBuilder sb, string name, string? value)
    {
        sb.Append(name).Append('=').Append(value ?? string.Empty).Append('\n');
    }

    private static void Number(StringBuilder sb, string name, double value)
        => sb.Append(name).Append('=')
            .Append(double.IsNaN(value) ? "NaN"
                : value.ToString("R", CultureInfo.InvariantCulture))
            .Append('\n');

    private static void Number(StringBuilder sb, string name, double? value)
    {
        if (value.HasValue) Number(sb, name, value.Value);
        else sb.Append(name).Append("=null\n");
    }

    private static void Number(StringBuilder sb, string name, int value)
        => sb.Append(name).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
}
