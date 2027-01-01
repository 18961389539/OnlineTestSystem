using System.Text.Encodings.Web;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 审计流水：谁、在什么时候、对什么做了什么，以及字段级前后值。
/// BeforeJson/AfterJson 只存业务数据快照，口令类字段一律不入库。
/// </summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string UserName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public string? Detail { get; set; }
    public bool Success { get; set; } = true;

    /// <summary>上一条审计的哈希；为空表示链首。</summary>
    public string PrevHash { get; set; } = string.Empty;

    /// <summary>本条审计的 SHA-256 链哈希，修改任一字段都会导致校验失败。</summary>
    public string Hash { get; set; } = string.Empty;
}

/// <summary>审计哈希链：哈希覆盖业务字段与上一条哈希，按 Id 顺序串联。</summary>
public static class AuditHash
{
    public static string Compute(AuditEntry entry)
    {
        string payload = string.Join('\u001F',
            // 不含时区/Kind：SQLite 读回 DateTime 时 Kind 会变成 Unspecified，用 "O" 会导致合法记录校验失败。
            entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            entry.UserName,
            entry.Role,
            entry.Action,
            entry.Target,
            entry.BeforeJson ?? string.Empty,
            entry.AfterJson ?? string.Empty,
            entry.Detail ?? string.Empty,
            entry.Success ? "1" : "0",
            entry.PrevHash);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    public static bool IsValid(AuditEntry entry)
        => !string.IsNullOrEmpty(entry.Hash)
           && string.Equals(entry.Hash, Compute(entry), StringComparison.OrdinalIgnoreCase);
}

/// <summary>审计动作键。存字符串便于直接查库与筛选。</summary>
public static class AuditActions
{
    public const string Login = "Login";
    public const string LoginFailed = "LoginFailed";
    public const string Logout = "Logout";
    public const string SessionTimeout = "SessionTimeout";
    public const string ChangeOwnPassword = "ChangeOwnPassword";
    public const string CreateUser = "CreateUser";
    public const string UpdateUser = "UpdateUser";
    public const string ResetUserPassword = "ResetUserPassword";
    public const string DeleteUser = "DeleteUser";
    public const string SaveModel = "SaveModel";
    public const string ActivateModel = "ActivateModel";
    public const string DeleteModel = "DeleteModel";
    public const string SaveCalibration = "SaveCalibration";
    /// <summary>标定核查：只记录核查结果与偏差，不修改标定系数。</summary>
    public const string CalibrationVerification = "CalibrationVerification";
    /// <summary>标准样机比对：多项目比对结果与偏差，不修改标定系数。</summary>
    public const string StandardSampleComparison = "StandardSampleComparison";
    public const string ExportCalibrationTransfer = "ExportCalibrationTransfer";
    public const string ImportCalibrationTransfer = "ImportCalibrationTransfer";
    public const string SaveRuntimeSettings = "SaveRuntimeSettings";
    public const string ExportConfigPackage = "ExportConfigPackage";
    public const string ImportConfigPackage = "ImportConfigPackage";
    public const string ResetShiftStatistics = "ResetShiftStatistics";
    public const string DatabaseBackup = "DatabaseBackup";
    public const string VerifyBackupRestore = "VerifyBackupRestore";
    public const string ExportDiagnostics = "ExportDiagnostics";
    public const string ClearDeviceEvents = "ClearDeviceEvents";
    public const string SaveMaintenanceSettings = "SaveMaintenanceSettings";
    public const string AuditRetention = "AuditRetention";
    public const string ClearAudit = "ClearAudit";
    public const string ReconnectDevice = "ReconnectDevice";
    public const string DeviceSelfTest = "DeviceSelfTest";
    public const string PrintReport = "PrintReport";
    public const string PrintLabel = "PrintLabel";
    public const string ExportRecords = "ExportRecords";
    public const string AcknowledgeQualityAlert = "AcknowledgeQualityAlert";
    public const string ResolveQualityAlert = "ResolveQualityAlert";
    public const string GenerateDemoData = "GenerateDemoData";
    public const string ClearDemoData = "ClearDemoData";
    public const string RestoreDatabase = "RestoreDatabase";

    /// <summary>进入培训演练：这是"某段时间没有真实产出"的证据，必须留审计。</summary>
    public const string StartTrainingSession = "StartTrainingSession";

    /// <summary>退出培训演练。</summary>
    public const string EndTrainingSession = "EndTrainingSession";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        Login, LoginFailed, Logout, SessionTimeout, ChangeOwnPassword,
        CreateUser, UpdateUser, ResetUserPassword, DeleteUser,
        SaveModel, ActivateModel, DeleteModel, SaveCalibration, CalibrationVerification, StandardSampleComparison,
        ExportCalibrationTransfer, ImportCalibrationTransfer, SaveRuntimeSettings,
        ExportConfigPackage, ImportConfigPackage, ResetShiftStatistics, StartTrainingSession, EndTrainingSession,
        DatabaseBackup, VerifyBackupRestore, ExportDiagnostics, ClearDeviceEvents, SaveMaintenanceSettings,
        AuditRetention, ClearAudit, ReconnectDevice, DeviceSelfTest, PrintReport, PrintLabel, ExportRecords,
        AcknowledgeQualityAlert, ResolveQualityAlert, GenerateDemoData, ClearDemoData, RestoreDatabase
    };
}

/// <summary>审计查询条件。To 按整天含到 23:59:59，避免默认截止值把当天记录截掉。</summary>
public sealed record AuditQuery(
    DateTime? From = null,
    DateTime? To = null,
    string? UserName = null,
    string? Action = null,
    int MaxRows = 500,
    string? Target = null);

/// <summary>一个字段的前后值变化。</summary>
public sealed record AuditFieldChange(string Key, string? Before, string? After);

/// <summary>审计快照的序列化与字段级对比。</summary>
public static class AuditDiff
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string? ToJson(object? value)
    {
        if (value == null) return null;
        if (value is string text) return text;
        return JsonSerializer.Serialize(value, value.GetType(), Options);
    }

    /// <summary>返回前后值不同的字段；两边都没有的字段不会出现。</summary>
    public static IReadOnlyList<AuditFieldChange> Compare(string? beforeJson, string? afterJson)
    {
        var before = Parse(beforeJson);
        var after = Parse(afterJson);

        var keys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in before.Keys) keys.Add(key);
        foreach (var key in after.Keys) keys.Add(key);

        var changes = new List<AuditFieldChange>();
        foreach (var key in keys)
        {
            before.TryGetValue(key, out var oldValue);
            after.TryGetValue(key, out var newValue);
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                changes.Add(new AuditFieldChange(key, oldValue, newValue));
        }

        return changes;
    }

    private static Dictionary<string, string?> Parse(string? json)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return map;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return map;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                map[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : property.Value.ToString();
            }
        }
        catch (JsonException)
        {
            // 快照不是合法 JSON（例如早期版本写入的纯文本）时按「无字段」处理，界面仍能看到原始文本
        }

        return map;
    }
}
