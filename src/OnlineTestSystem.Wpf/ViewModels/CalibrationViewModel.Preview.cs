using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>试算的一行：同一组读数在旧系数与新系数下的结果。</summary>
public sealed record CalibrationPreviewLine(string Label, string BeforeText, string AfterText, string DeltaText)
{
    /// <summary>变化幅度超过 5% 时界面加重显示：这已经不是舍入误差，而是真的改了量级。</summary>
    public bool IsLargeChange { get; init; }
}

/// <summary>
/// CalibrationViewModel 的「试算预览 + 恢复上次标定」部分
/// （partial 拆分，主文件为 CalibrationViewModel.cs）。
/// <para>
/// 目的很具体：质检员改系数时最常见的两种错是<b>填反</b>和<b>差一个数量级</b>。
/// 让他在保存前就看到"按上次实测值，这个数会从 12.3 变成 130"，
/// 比事后发现整批判 NG 便宜得多。
/// </para>
/// </summary>
public sealed partial class CalibrationViewModel
{
    private CalibrationRawSample? _sample;

    public ObservableCollection<CalibrationPreviewLine> PreviewLines { get; } = new();

    /// <summary>有实测样本可试算。没有时界面显示原因而不是空表格。</summary>
    [ObservableProperty] private bool _hasPreview;

    /// <summary>试算样本的来源摘要（时间/机种/SN/孔板/风量单位），让人判断样本是否有代表性。</summary>
    [ObservableProperty] private string _previewSampleInfo = string.Empty;

    /// <summary>样本所属标准（IsAstm）与当前所选箱型不一致时的醒目提醒。</summary>
    [ObservableProperty] private string _previewSampleMismatchWarning = string.Empty;

    [ObservableProperty] private bool _isPreviewSampleMismatch;

    /// <summary>试算下方的固定说明（含"哪些系数不参与本试算"）。</summary>
    public string PreviewNote => Loc.T("TipCalPreviewInert",
        "Speed factor and closed-only vacuum factor are not part of this preview: KRpm only applies to the recorded RPM (the sample has no RPM), and KShutH only applies to the closed step. The per-hole vacuum factor is resolved from the sample's hole diameter.");

    /// <summary>
    /// 由宿主窗口在进入本页时喂入"最近一次全开步骤的原始读数"。
    /// 传 null 表示还没有测试过——界面就显示"跑一次测试后可试算"。
    /// </summary>
    public void SetRawSample(CalibrationRawSample? sample)
    {
        _sample = sample;
        RefreshPreview();
    }

    /// <summary>系数一改就重算预览：这是"改之前先看见后果"的全部意义。</summary>
    partial void OnKOpenQChanged(double value)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    partial void OnKOpenPowChanged(double value)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    partial void OnKOpenCurChanged(double value)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    partial void OnKP2Changed(double value)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    partial void OnKEtaChanged(double value)
    {
        RefreshPreview();
        RefreshUnsavedChanges();
    }

    /// <summary>根据样本元数据与当前箱型刷新来源摘要和标准不匹配提醒。</summary>
    private void UpdatePreviewSampleInfo()
    {
        if (_sample is null)
        {
            PreviewSampleInfo = string.Empty;
            PreviewSampleMismatchWarning = string.Empty;
            IsPreviewSampleMismatch = false;
            return;
        }

        var originParts = new List<string>();
        if (_sample.RecordedAt is DateTime recordedAt)
            originParts.Add(recordedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(_sample.ModelName))
            originParts.Add(Loc.F("CalPreviewSampleModel", "Model {0}", _sample.ModelName));
        if (!string.IsNullOrWhiteSpace(_sample.SerialNumber))
            originParts.Add(Loc.F("CalPreviewSampleSn", "SN {0}", _sample.SerialNumber));
        string origin = originParts.Count > 0
            ? string.Join(" · ", originParts)
            : Loc.T("CalPreviewSampleFallback", "latest full-open step raw reading");

        var detailParts = new List<string> { origin };
        if (_sample.HoleSizeMm is double hole)
            detailParts.Add(Loc.F("CalPreviewSampleHole", "hole {0:0.###} mm", hole));
        detailParts.Add(Loc.F("CalPreviewSampleUnit", "flow unit {0}", FlowUnitConverter.Label(_sample.FlowUnit)));
        PreviewSampleInfo = Loc.F("CalPreviewSamplePrefix", "Sample: {0}", string.Join(" · ", detailParts));

        bool boxIsAstm = SelectedBox == TestBox.A;
        IsPreviewSampleMismatch = _sample.IsAstm != boxIsAstm;
        PreviewSampleMismatchWarning = IsPreviewSampleMismatch
            ? Loc.F("CalPreviewBoxMismatch",
                "This sample was measured under {0}, but the current box is {1}. The preview mixes standards — switch to the matching box or run a new test before relying on these numbers.",
                _sample.IsAstm ? Loc.T("BoxNameA", "ASTM F558 (Box A)") : Loc.T("BoxNameB", "IEC62885-2 (Box B)"),
                boxIsAstm ? Loc.T("BoxNameA", "ASTM F558 (Box A)") : Loc.T("BoxNameB", "IEC62885-2 (Box B)"))
            : string.Empty;
    }

    /// <summary>把"已保存的系数"与"表单里的系数"各换算一遍，逐项对比。</summary>
    public void RefreshPreview()
    {
        PreviewLines.Clear();
        UpdatePreviewSampleInfo();

        if (_sample is null)
        {
            HasPreview = false;
            return;
        }

        var saved = CurrentProfile;
        var edited = new CalibrationProfile
        {
            ProfileKey = saved.ProfileKey,
            StandardVoltage = StandardVoltage,
            KShutH = KShutH,
            KOpenQ = KOpenQ,
            KOpenPow = KOpenPow,
            KOpenCur = KOpenCur,
            KP2 = KP2,
            KEta = KEta,
            KRpm = KRpm,
            HoleFactorsJson = BuildHoleFactorsJson()
        };

        var before = CalibrationMath.Apply(saved, _sample);
        var after = CalibrationMath.Apply(edited, _sample);

        string flowUnit = FlowUnitConverter.Label(_sample.FlowUnit);
        string watt = Loc.T("UnitWatt", "W");
        string ampere = Loc.T("UnitAmpere", "A");
        string percent = Loc.T("UnitPercent", "%");
        AddLine(Loc.T("CalPreviewFlow", "Flow"), before.Flow, after.Flow, flowUnit);
        AddLine(Loc.T("CalPreviewPower", "Open power"), before.Power, after.Power, watt);
        AddLine(Loc.T("CalPreviewCurrent", "Open current"), before.Current, after.Current, ampere);
        AddLine(Loc.T("CalPreviewP2", "Suction power"), before.InletPower, after.InletPower, watt);
        AddLine(Loc.T("CalPreviewEta", "Efficiency"), before.Efficiency, after.Efficiency, percent);

        HasPreview = true;
    }

    private void AddLine(string label, double before, double after, string unit)
    {
        // 变化幅度按比例算：绝对值差 3 在 12 上是 25%，在 900 上是 0.3%，
        // 只报绝对差会让质检员误判严重程度。
        double deltaPercent = before > 0 ? (after - before) / before * 100.0 : double.NaN;
        string deltaText = double.IsFinite(deltaPercent)
            ? (Math.Abs(deltaPercent) < 0.005
                ? Loc.T("CalPreviewNoChange", "unchanged")
                : string.Create(CultureInfo.InvariantCulture, $"{(deltaPercent > 0 ? "+" : "")}{deltaPercent:0.0}%"))
            : "—";

        PreviewLines.Add(new CalibrationPreviewLine(
            Label: label,
            BeforeText: $"{before.ToString("0.###", CultureInfo.InvariantCulture)} {unit}".TrimEnd(),
            AfterText: $"{after.ToString("0.###", CultureInfo.InvariantCulture)} {unit}".TrimEnd(),
            DeltaText: deltaText)
        {
            IsLargeChange = double.IsFinite(deltaPercent) && Math.Abs(deltaPercent) >= 5.0
        });
    }

    /// <summary>
    /// 解析审计快照里的旧系数。抽成静态是为了可测：审计里存的是 <c>AuditDiff.ToJson</c> 的结果，
    /// 序列化选项一旦变化，这里会立刻失败而不是在现场"恢复出一个 0 系数"。
    /// </summary>
    public static CalibrationProfile? TryParseSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        SnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SnapshotDto>(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (dto?.StandardVoltage is not > 0) return null;

        // 逐个字段确认"真的有值"，不能靠实体类的默认值兜底：
        // CalibrationProfile 的系数默认是 1.0、标准电压默认 220，
        // 直接反序列化一份缺字段的 JSON 会得到"看起来合法"的对象，
        // 一旦恢复就把真实系数悄悄替成 1.0——比不能恢复危险得多。
        if (dto.KShutH is not > 0 || dto.KOpenQ is not > 0 || dto.KOpenPow is not > 0
            || dto.KOpenCur is not > 0 || dto.KP2 is not > 0
            || dto.KEta is not > 0 || dto.KRpm is not > 0)
        {
            return null;
        }

        // 旧审计快照没有 HoleFactorsJson：按空表恢复（保持原标定语义）；
        // 有值但格式非法说明快照损坏，宁可中止恢复也不能恢复出一份错的系数表。
        if (!CalibrationHoleFactors.TryParse(dto.HoleFactorsJson, out _, out _))
            return null;

        return new CalibrationProfile
        {
            ProfileKey = string.IsNullOrWhiteSpace(dto.ProfileKey)
                ? CalibrationProfile.BoxBProfileKey
                : dto.ProfileKey,
            StandardVoltage = dto.StandardVoltage.Value,
            KShutH = dto.KShutH.Value,
            KOpenQ = dto.KOpenQ.Value,
            KOpenPow = dto.KOpenPow.Value,
            KOpenCur = dto.KOpenCur.Value,
            KP2 = dto.KP2.Value,
            KEta = dto.KEta.Value,
            KRpm = dto.KRpm.Value,
            HoleFactorsJson = CalibrationHoleFactors.TryParse(dto.HoleFactorsJson, out var factors, out _)
                ? CalibrationHoleFactors.Serialize(factors)
                : string.Empty
        };
    }

    /// <summary>
    /// 审计快照的解析形状：全部可空，用来区分"字段没写过"与"字段就是默认值"。
    /// </summary>
    private sealed record SnapshotDto(
        string? ProfileKey,
        double? StandardVoltage,
        double? KShutH,
        double? KOpenQ,
        double? KOpenPow,
        double? KOpenCur,
        double? KP2,
        double? KEta,
        double? KRpm,
        string? HoleFactorsJson = null);

    /// <summary>
    /// 从审计日志取该档位"上一次保存前的系数"填回表单。
    /// 只填表单、不落库：恢复也是一次需要人确认并保存的修改，不能悄悄生效。
    /// </summary>
    [RelayCommand]
    private async Task RestoreLastCalibrationAsync()
    {
        if (_auditService is null)
        {
            SetStatus(OperationStatusKind.Warning,
                Loc.T("MsgCalibRestoreUnavailable", "Audit log is not available; cannot restore."));
            return;
        }

        string key = TestBoxes.ProfileKey(SelectedBox);
        // 按箱型取最近一次保存前的快照；默认/旧 Amend 记录按旧程序语义归到对应箱型。
        var acceptedTargets = SelectedBox == TestBox.A
            ? new[] { CalibrationProfile.BoxAProfileKey, CalibrationProfile.DefaultProfileKey, "Amend3b" }
            : new[] { CalibrationProfile.BoxBProfileKey, CalibrationProfile.DefaultProfileKey, "Amend3a" };
        AuditEntry? entry = null;
        try
        {
            var entries = await _auditService.QueryAsync(new AuditQuery(
                Action: AuditActions.SaveCalibration, MaxRows: 200));

            entry = entries
                .Where(e => !string.IsNullOrWhiteSpace(e.BeforeJson)
                            && acceptedTargets.Any(t => string.Equals(e.Target, t, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(e => e.Timestamp)
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading calibration audit history failed");
            SetStatus(OperationStatusKind.Error,
                Loc.F("MsgCalibRestoreFailed", "Reading the audit log failed: {0}", ex.Message));
            return;
        }

        if (entry is null)
        {
            SetStatus(OperationStatusKind.Warning, Loc.F("MsgCalibNoPrevious",
                "No earlier saved calibration found for {0}; nothing to restore.", key));
            return;
        }

        var previous = TryParseSnapshot(entry.BeforeJson);
        if (previous is null)
        {
            SetStatus(OperationStatusKind.Error, Loc.T("MsgCalibRestoreCorrupt",
                "The stored snapshot cannot be read; restore aborted."));
            return;
        }

        if (!Confirm(
                Loc.F("MsgCalibRestoreConfirm",
                    "Fill the form with the coefficients saved before {0:yyyy-MM-dd HH:mm}? Nothing is written to the database until you confirm the calibration.",
                    entry.Timestamp),
                Loc.T("BtnRestoreLastCalibration", "Restore last calibration")))
            return;

        StandardVoltage = previous.StandardVoltage;
        KShutH = previous.KShutH;
        KOpenQ = previous.KOpenQ;
        KOpenPow = previous.KOpenPow;
        KOpenCur = previous.KOpenCur;
        KP2 = previous.KP2;
        KEta = previous.KEta;
        KRpm = previous.KRpm;
        LoadHoleFactors(previous.HoleFactorsJson);
        RefreshPreview();
        RefreshUnsavedChanges();

        SetStatus(OperationStatusKind.Info, Loc.F("MsgCalibRestored",
            "Loaded the calibration saved before {0:yyyy-MM-dd HH:mm}. Confirm the calibration to apply it.",
            entry.Timestamp));
    }
}
