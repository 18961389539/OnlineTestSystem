using System.Text.Encodings.Web;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

/// <summary>角色：产线操作员 / 质检 / 管理员。数值越大权限越高。</summary>
public enum UserRole
{
    Operator = 0,
    Inspector = 1,
    Administrator = 2
}

/// <summary>
/// 细粒度权限位。页面与敏感操作按位校验，角色只是权限集合的预设，
/// 以后要加「工艺员」这类角色时不必改页面代码。
/// </summary>
[Flags]
public enum AppPermission
{
    None = 0,
    RunTest = 1 << 0,
    PrintReport = 1 << 1,
    ViewHistory = 1 << 2,
    ViewQuality = 1 << 3,
    EditCalibration = 1 << 4,
    Maintenance = 1 << 5,
    ResetStatistics = 1 << 6,
    ViewAudit = 1 << 7,
    EditModels = 1 << 8,
    EditSystemSettings = 1 << 9,
    ImportConfigPackage = 1 << 10,
    ManageUsers = 1 << 11,

    /// <summary>
    /// 允许开启「培训演练」：把硬件切到 Mock 但不写库、不打印、不累计产量。
    /// 只给管理员——演练会掩盖真实产出，操作员随手开一个"看起来在测其实没测"的会话是事故源。
    /// </summary>
    TrainingMode = 1 << 12
}

/// <summary>角色 → 权限集合的映射。唯一事实来源，界面与服务都查这里。</summary>
public static class RolePermissions
{
    public const AppPermission OperatorSet =
        AppPermission.RunTest | AppPermission.PrintReport | AppPermission.ViewHistory | AppPermission.ViewQuality;

    public const AppPermission InspectorSet =
        OperatorSet | AppPermission.EditCalibration | AppPermission.Maintenance
        | AppPermission.ResetStatistics | AppPermission.ViewAudit;

    public const AppPermission AdministratorSet =
        InspectorSet | AppPermission.EditModels | AppPermission.EditSystemSettings
        | AppPermission.ImportConfigPackage | AppPermission.ManageUsers | AppPermission.TrainingMode;

    public static AppPermission For(UserRole role) => role switch
    {
        UserRole.Administrator => AdministratorSet,
        UserRole.Inspector => InspectorSet,
        _ => OperatorSet
    };

    public static bool Has(UserRole role, AppPermission permission)
        => permission == AppPermission.None || (For(role) & permission) == permission;

    public static bool HasAny(UserRole role, AppPermission permissions)
        => (For(role) & permissions) != AppPermission.None;
}

/// <summary>登录账号。口令只存 PBKDF2 哈希，绝不写进审计或日志。</summary>
public class AppUser
{
    public int Id { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Operator;
    public bool IsActive { get; set; } = true;

    /// <summary>首次登录必须改口令（播种账号用的就是默认口令）。</summary>
    public bool MustChangePassword { get; set; }

    public int FailedAttempts { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastLoginAt { get; set; }

    /// <summary>审计用的安全快照：刻意不含 PasswordHash。</summary>
    public object ToAuditSnapshot() => new
    {
        UserName,
        DisplayName,
        Role = Role.ToString(),
        IsActive,
        MustChangePassword
    };
}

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
        SaveModel, ActivateModel, DeleteModel, SaveCalibration, SaveRuntimeSettings,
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
