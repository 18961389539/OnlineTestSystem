using System.Text.RegularExpressions;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 审计明细的展示层翻译。审计入库仍保存稳定的英文编码/原文，
/// 这里只把已知的系统备注和字段名转换成当前界面语言；未知内容原样显示。
/// </summary>
public static class AuditDetailText
{
    private static readonly Dictionary<string, (string Key, string Fallback)> ExactDetails =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["unknown user"] = ("AuditDetailUnknownUser", "Unknown user"),
            ["account disabled"] = ("AuditDetailAccountDisabled", "Account disabled"),
            ["locked"] = ("AuditDetailLocked", "Account locked"),
            ["locked after repeated failures"] = ("AuditDetailLockedAfterFailures", "Locked after repeated failures"),
            ["wrong password"] = ("AuditDetailWrongPassword", "Wrong password"),
            ["password reset by administrator"] = ("AuditDetailPasswordResetByAdmin", "Password reset by administrator"),
            ["auto sign-in (full access)"] = ("AuditDetailAutoSignIn", "Auto sign-in (full access)"),
            ["audit retention policy"] = ("AuditDetailAuditRetentionPolicy", "Audit retention policy")
        };

    private static readonly Dictionary<string, string> FieldKeys = new(StringComparer.Ordinal)
    {
        ["ModelName"] = "LblModelName",
        ["LineNum"] = "LblLineNumColon",
        ["QHi"] = "ColQHi",
        ["QLo"] = "ColQLo",
        ["OpenPowerHi"] = "ColOpenPowHi",
        ["OpenPowerLo"] = "ColOpenPowLo",
        ["OpenCurHi"] = "ColCurHi",
        ["OpenCurLo"] = "ColCurLo",
        ["EfficHi"] = "ColEffHi",
        ["EfficLo"] = "ColEffLo",
        ["P2Hi"] = "ColP2Hi",
        ["P2Lo"] = "ColP2Lo",
        ["VacuumHi"] = "ColVacHi",
        ["VacuumLo"] = "ColVacLo",
        ["QTime"] = "ColQTime",
        ["EtaTime"] = "ColEtaTime",
        ["EtaTime2"] = "ColEtaTime",
        ["EtaTime3"] = "ColEtaTime",
        ["VacTime"] = "ColVacTime",
        ["RotateVol"] = "LblRatedVoltage",
        ["UnitIsLiterPerSec"] = "LblFlowUnit",
        ["UnitIsCfm"] = "LblFlowUnit",
        ["FlowUnit"] = "LblFlowUnit",
        ["Standard"] = "LblStandard",
        ["RatedFrequencyHz"] = "LblRatedFrequency",
        ["VoltageTolerancePct"] = "LblVoltageTolerance",
        ["FrequencyTolerancePct"] = "LblFrequencyTolerance",
        ["CurrentLimitA"] = "LblCurrentLimit",
        ["SupplyMode"] = "LblSupplyMode",
        ["DeclaredInputPowerW"] = "LblDeclaredInputPower",
        ["DeclaredSuctionPowerW"] = "LblDeclaredSuctionPower",
        ["DeclaredEfficiencyPct"] = "LblDeclaredEfficiency",
        ["DeclaredVerificationTolerancePct"] = "LblDeclaredTolerance",
        ["DeclaredValuesParticipateInJudgement"] = "LblDeclaredInJudgement",
        ["IsBatteryProduct"] = "LblBatteryProduct",
        ["RatedVoltageMin"] = "LblVoltageRange",
        ["RatedVoltageMax"] = "LblVoltageRange",
        ["NgTime"] = "LblAlarmDuration",
        ["AddTime"] = "ColAddTime",
        ["ActiveModelName"] = "AuditFieldActiveModel",
        ["EnableOpenTest"] = "ChkFullOpenTest",
        ["EnableEta1Test"] = "ChkEffTest1",
        ["EnableEta2Test"] = "AuditFieldEta2",
        ["EnableEta3Test"] = "AuditFieldEta3",
        ["EnableVacTest"] = "ChkFullClosedVac",
        ["UseMockHardware"] = "ChkUseMock",
        ["EnableTempHumiSensor"] = "ChkEnableTempHumi",
        ["LegacyDivideMaxHBy3"] = "ChkLegacyVacDiv3",
        ["Language"] = "LblLanguageColon",
        ["LabelPrinterName"] = "LblLabelPrinter",
        ["LabelWidthMm"] = "LblLabelSize",
        ["LabelHeightMm"] = "LblLabelSize",
        ["AutoPrintLabel"] = "ChkAutoPrintLabel",
        ["AutoReconnect"] = "ChkAutoReconnect",
        ["AutoBackup"] = "ChkAutoBackup",
        ["BackupRetention"] = "LblBackupRetention",
        ["BackupIntervalHours"] = "LblBackupInterval",
        ["BackupDirectory"] = "LblBackupDirectory",
        ["SessionTimeoutMinutes"] = "AuditFieldSessionTimeout",
        ["AuditRetentionDays"] = "UaLblRetention",
        ["DefaultTempC"] = "AuditFieldDefaultTemp",
        ["DefaultHumidityRh"] = "AuditFieldDefaultHumidity",
        ["DefaultPressureKpa"] = "AuditFieldDefaultPressure",
        ["DcVoltageThreshold"] = "AuditFieldDcThreshold",
        ["DcSeriesMultiplier"] = "AuditFieldDcMultiplier",
        ["PowerSupplyType"] = "AuditFieldPowerSupplyType",
        ["UseBarcode"] = "AuditFieldUseBarcode",
        ["CalibrationProfileKey"] = "LblCalibrationProfile",
        ["ProfileKey"] = "AuditFieldCalibrationProfile",
        ["StandardVoltage"] = "LblStandardVoltage",
        ["UserName"] = "LblUserName",
        ["DisplayName"] = "UaColDisplayName",
        ["Role"] = "UaColRole",
        ["IsActive"] = "UaColStatus",
        ["MustChangePassword"] = "AuditFieldMustChangePassword",
        ["SerialNumber"] = "LblSerialNumber",
        ["TotalNum"] = "LblTotal",
        ["OkNum"] = "LblQualified",
        ["NgNum"] = "LblUnqualified",
        ["OkPercent"] = "LblPassRate",
        ["UseSn"] = "ChkUseBarcode",
        ["UpdatedAt"] = "ColAddTime"
    };

    private static readonly Regex SelfTestOnline =
        new(@"^(\d+)/(\d+) online$", RegexOptions.CultureInvariant);

    private static readonly Regex EventsRemoved =
        new(@"^(\d+) event\(s\) removed$", RegexOptions.CultureInvariant);

    private static readonly Regex RecordsRemoved =
        new(@"^(\d+) record\(s\) removed$", RegexOptions.CultureInvariant);

    private static readonly Regex EntriesRemoved =
        new(@"^(\d+) entry\(s\) older than (\d+) day\(s\) removed$", RegexOptions.CultureInvariant);

    private static readonly Regex IdleTimeout =
        new(@"^idle over (\d+) min$", RegexOptions.CultureInvariant);

    public static string Translate(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return string.Empty;
        string text = detail.Trim();

        if (ExactDetails.TryGetValue(text, out var exact))
            return Loc.T(exact.Key, exact.Fallback);

        var match = SelfTestOnline.Match(text);
        if (match.Success)
            return Loc.F("AuditDetailSelfTestOnline", "{0}/{1} device(s) online",
                match.Groups[1].Value, match.Groups[2].Value);

        match = EventsRemoved.Match(text);
        if (match.Success)
            return Loc.F("AuditDetailEventsRemoved", "{0} event(s) removed", match.Groups[1].Value);

        match = RecordsRemoved.Match(text);
        if (match.Success)
            return Loc.F("AuditDetailRecordsRemoved", "{0} record(s) removed", match.Groups[1].Value);

        match = EntriesRemoved.Match(text);
        if (match.Success)
            return Loc.F("AuditDetailEntriesRemoved", "{0} entry(s) older than {1} day(s) removed",
                match.Groups[1].Value, match.Groups[2].Value);

        match = IdleTimeout.Match(text);
        if (match.Success)
            return Loc.F("AuditDetailIdleTimeout", "Idle over {0} min", match.Groups[1].Value);

        return text;
    }

    public static string FieldLabel(string field)
    {
        if (FieldKeys.TryGetValue(field, out string? key))
            return TrimColon(Loc.T(key, field));

        string direct = Loc.T("AuditField" + field, string.Empty);
        return string.IsNullOrEmpty(direct) ? field : TrimColon(direct);
    }

    public static string FieldValue(string field, string? value)
    {
        if (value == null) return "—";

        // 配方把标定档绑定存成空串表示「按实测电压自动选档」，
        // 直接显示空白会让人以为这条审计没填值。
        if (field == "CalibrationProfileKey" && value.Length == 0)
            return Loc.T("CalibAuto", "Auto (by measured voltage)");

        if (value.Length == 0) return string.Empty;

        if (field == "Role")
        {
            return value switch
            {
                "Operator" => Loc.T("RoleOperator", "Operator"),
                "Inspector" => Loc.T("RoleInspector", "Inspector"),
                "Administrator" => Loc.T("RoleAdministrator", "Administrator"),
                _ => value
            };
        }

        if (field == "IsActive")
            return IsTrue(value) ? Loc.T("UaActive", "Active") : Loc.T("UaDisabled", "Disabled");

        if (field == "Language")
        {
            return value switch
            {
                "en-US" => Loc.T("LangEnglish", "English"),
                "zh-CN" => Loc.T("LangChinese", "Chinese"),
                "de-DE" => Loc.T("LangGerman", "German"),
                _ => value
            };
        }

        if (field == "UnitIsLiterPerSec")
            return IsTrue(value) ? "L/s" : "m³/min";

        if (field == "UnitIsCfm")
            return IsTrue(value) ? "CFM" : "—";

        if (field == "FlowUnit")
        {
            return value switch
            {
                "0" or "LiterPerSecond" => "L/s",
                "1" or "CubicMeterPerMinute" => "m³/min",
                "2" or "Cfm" => "CFM",
                _ => value
            };
        }

        if (field == "Standard")
        {
            return value switch
            {
                "0" or "CN" => "CN (GB/T 20291.1)",
                "1" or "EU" => "EU (EN 60312-1 / EN IEC 62885-2)",
                "2" or "US" => "US (ASTM F558)",
                _ => value
            };
        }

        if (field == "SupplyMode")
        {
            return value switch
            {
                "1" or "Programmable" => Loc.T("SupplyModeProgrammable", "Programmable supply"),
                "2" or "Relay" => Loc.T("SupplyModeRelay", "IO relay"),
                _ => Loc.T("SupplyModeAuto", "Auto")
            };
        }

        if (value is "True" or "False")
            return IsTrue(value) ? Loc.T("BtnYes", "Yes") : Loc.T("BtnNo", "No");

        return value;
    }

    private static bool IsTrue(string value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "1", StringComparison.Ordinal);

    private static string TrimColon(string text)
        => text.Trim().TrimEnd(':', '：').TrimEnd();
}
