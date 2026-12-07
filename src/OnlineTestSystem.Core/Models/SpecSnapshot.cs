using System.Text.Json;
using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试发生时的规格快照：把当时的上下限、启用步骤、标定档随记录一起冻结。
/// 机型参数或标定系数后续被修改，历史记录的报告仍能还原当时的判定依据。
/// </summary>
public sealed class SpecSnapshot
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };

    public string ModelName { get; set; } = string.Empty;

    /// <summary>使用的标定档："Amend3a" / "Amend3b"。</summary>
    public string CalibrationProfile { get; set; } = string.Empty;

    /// <summary>本次启用的测试步骤，逗号分隔：Open,Eta1,Eta2,Eta3,Vac。</summary>
    public string Steps { get; set; } = string.Empty;

    /// <summary>环境数据来源：Sensor / Default / Mock。空串表示旧记录没有该字段。</summary>
    public string EnvironmentSource { get; set; } = string.Empty;

    public double QLo { get; set; }
    public double QHi { get; set; }
    public double OpenPowerLo { get; set; }
    public double OpenPowerHi { get; set; }
    public double OpenCurrentLo { get; set; }
    public double OpenCurrentHi { get; set; }
    public double P2Lo { get; set; }
    public double P2Hi { get; set; }
    public double EtaLo { get; set; }
    public double EtaHi { get; set; }
    public double VacuumLo { get; set; }
    public double VacuumHi { get; set; }

    public bool HasStep(string step)
        => Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>解析历史记录里的快照；字段缺失或 JSON 损坏时返回 null，由调用方回退到当前机型。</summary>
    public static SpecSnapshot? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<SpecSnapshot>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static SpecSnapshot From(
        VacuumModelSetting model,
        CalibrationProfile calibration,
        AppRuntimeSettings settings,
        string environmentSource = "")
    {
        var steps = new List<string>(5);
        if (settings.EnableOpenTest) steps.Add("Open");
        if (settings.EnableEta1Test) steps.Add("Eta1");
        if (settings.EnableEta2Test) steps.Add("Eta2");
        if (settings.EnableEta3Test) steps.Add("Eta3");
        if (settings.EnableVacTest) steps.Add("Vac");

        return new SpecSnapshot
        {
            ModelName = model.ModelName,
            CalibrationProfile = calibration.ProfileKey,
            Steps = string.Join(',', steps),
            EnvironmentSource = environmentSource,
            QLo = model.QLo,
            QHi = model.QHi,
            OpenPowerLo = model.OpenPowerLo,
            OpenPowerHi = model.OpenPowerHi,
            OpenCurrentLo = model.OpenCurLo,
            OpenCurrentHi = model.OpenCurHi,
            P2Lo = model.P2Lo,
            P2Hi = model.P2Hi,
            EtaLo = model.EfficLo,
            EtaHi = model.EfficHi,
            VacuumLo = model.VacuumLo,
            VacuumHi = model.VacuumHi
        };
    }
}
