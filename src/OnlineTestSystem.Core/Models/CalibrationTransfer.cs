using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OnlineTestSystem.Core.Models;

/// <summary>标定传递包中的单个箱型标定档（只含系数与孔径表，不含证书字段）。</summary>
public sealed class CalibrationTransferProfile
{
    public string ProfileKey { get; set; } = CalibrationProfile.BoxBProfileKey;
    public double KP2 { get; set; } = 1.0;
    public double KEta { get; set; } = 1.0;
    public double KOpenQ { get; set; } = 1.0;
    public double KOpenCur { get; set; } = 1.0;
    public double KOpenPow { get; set; } = 1.0;
    public double KShutH { get; set; } = 1.0;
    public double KRpm { get; set; } = 1.0;
    public double StandardVoltage { get; set; } = 220;
    public string HoleFactorsJson { get; set; } = string.Empty;
}

/// <summary>
/// 设备间标定传递包：从已确认工位导出 B/A 两套标定系数与孔径表，
/// 在目标工位导入后立即做标准样机比对或标定核查。
/// </summary>
public sealed class CalibrationTransferPackage
{
    public string Schema { get; set; } = CalibrationTransfer.SchemaName;
    public int SchemaVersion { get; set; } = CalibrationTransfer.CurrentSchemaVersion;
    public string AppVersion { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string SourceMachine { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public List<CalibrationTransferProfile> Profiles { get; set; } = new();
    public string Checksum { get; set; } = string.Empty;
}

/// <summary>传递包校验问题（Code 供界面取本地化文案，Detail 为定位信息）。</summary>
public sealed record CalibrationTransferIssue(string Code, string Detail = "");

public static class CalibrationTransferIssueCodes
{
    public const string Schema = "schema";
    public const string Version = "version";
    public const string Checksum = "checksum";
    public const string Empty = "empty";
    public const string Duplicate = "duplicate";
    public const string InvalidProfile = "invalidProfile";
}

/// <summary>
/// 标定传递包的构建、校验、读写与转换。
/// 文件为 JSON，带校验和；只携带系数与孔径表，不携带证书、核查记录或配方。
/// </summary>
public static class CalibrationTransfer
{
    public const string SchemaName = "OnlineTestSystem.CalibrationTransfer";
    public const int CurrentSchemaVersion = 1;
    public const string FileExtension = ".otscal";
    public const string FileFilter = "Calibration transfer package (*.otscal)|*.otscal|JSON (*.json)|*.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static CalibrationTransferProfile FromProfile(CalibrationProfile profile) => new()
    {
        ProfileKey = TestBoxes.NormalizeProfileKey(profile.ProfileKey) ?? profile.ProfileKey,
        KP2 = profile.KP2,
        KEta = profile.KEta,
        KOpenQ = profile.KOpenQ,
        KOpenCur = profile.KOpenCur,
        KOpenPow = profile.KOpenPow,
        KShutH = profile.KShutH,
        KRpm = profile.KRpm,
        StandardVoltage = profile.StandardVoltage,
        HoleFactorsJson = profile.HoleFactorsJson ?? string.Empty
    };

    public static CalibrationProfile ToCalibrationProfile(CalibrationTransferProfile source)
    {
        string key = TestBoxes.NormalizeProfileKey(source.ProfileKey)
                     ?? (TestBoxes.FromProfileKey(source.ProfileKey) is TestBox box
                         ? TestBoxes.ProfileKey(box)
                         : source.ProfileKey);
        return new CalibrationProfile
        {
            ProfileKey = key,
            KP2 = source.KP2,
            KEta = source.KEta,
            KOpenQ = source.KOpenQ,
            KOpenCur = source.KOpenCur,
            KOpenPow = source.KOpenPow,
            KShutH = source.KShutH,
            KRpm = source.KRpm,
            StandardVoltage = source.StandardVoltage,
            HoleFactorsJson = source.HoleFactorsJson ?? string.Empty
        };
    }

    public static CalibrationTransferPackage BuildPackage(
        string appVersion,
        string sourceMachine,
        IEnumerable<CalibrationProfile> profiles,
        string? note = null,
        DateTime? createdAtUtc = null)
    {
        var package = new CalibrationTransferPackage
        {
            AppVersion = appVersion ?? string.Empty,
            CreatedAtUtc = (createdAtUtc ?? DateTime.UtcNow).ToUniversalTime(),
            SourceMachine = sourceMachine ?? string.Empty,
            Note = note?.Trim() ?? string.Empty,
            Profiles = profiles.Select(FromProfile)
                .OrderBy(x => x.ProfileKey, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
        package.Checksum = ComputeChecksum(package);
        return package;
    }

    public static string ComputeChecksum(CalibrationTransferPackage package)
    {
        var sb = new StringBuilder();
        void Append(string value) => sb.Append(value.Replace('\u001F', ' ')).Append('\u001F');
        Append(package.Schema ?? string.Empty);
        Append(package.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        Append(package.AppVersion ?? string.Empty);
        Append(package.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        Append(package.SourceMachine ?? string.Empty);
        Append(package.Note ?? string.Empty);
        foreach (var profile in (package.Profiles ?? new List<CalibrationTransferProfile>())
                     .OrderBy(x => x.ProfileKey, StringComparer.OrdinalIgnoreCase))
        {
            Append(profile.ProfileKey ?? string.Empty);
            Append(profile.KP2.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KEta.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KOpenQ.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KOpenCur.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KOpenPow.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KShutH.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.KRpm.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.StandardVoltage.ToString("R", CultureInfo.InvariantCulture));
            Append(profile.HoleFactorsJson ?? string.Empty);
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static IReadOnlyList<CalibrationTransferIssue> Validate(CalibrationTransferPackage package)
    {
        var issues = new List<CalibrationTransferIssue>();
        if (package is null)
        {
            issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Empty));
            return issues;
        }

        if (!string.Equals(package.Schema, SchemaName, StringComparison.Ordinal))
            issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Schema, package.Schema ?? string.Empty));
        if (package.SchemaVersion != CurrentSchemaVersion)
            issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Version, package.SchemaVersion.ToString(CultureInfo.InvariantCulture)));

        string expected = ComputeChecksum(package);
        if (string.IsNullOrWhiteSpace(package.Checksum)
            || !string.Equals(package.Checksum.Trim(), expected, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Checksum));
        }

        var profiles = package.Profiles ?? new List<CalibrationTransferProfile>();
        if (profiles.Count == 0)
        {
            issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Empty));
            return issues;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (profile is null)
            {
                issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.InvalidProfile, "null"));
                continue;
            }

            TestBox? box = TestBoxes.FromProfileKey(profile.ProfileKey);
            if (box is null)
            {
                issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.InvalidProfile,
                    $"{profile.ProfileKey}: profile key must be BoxA or BoxB"));
                continue;
            }
            string normalizedKey = TestBoxes.ProfileKey(box.Value);
            if (!seen.Add(normalizedKey))
            {
                issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.Duplicate, normalizedKey));
                continue;
            }

            try
            {
                CalibrationServicesValidate(ToCalibrationProfile(profile));
            }
            catch (Exception ex)
            {
                issues.Add(new CalibrationTransferIssue(CalibrationTransferIssueCodes.InvalidProfile,
                    $"{normalizedKey}: {ex.Message}"));
            }
        }
        return issues;
    }

    private static void CalibrationServicesValidate(CalibrationProfile profile)
        => OnlineTestSystem.Core.Services.CalibrationProfileResolver.Validate(profile);

    public static async Task WriteAsync(CalibrationTransferPackage package, string path, CancellationToken ct = default)
    {
        package.Checksum = ComputeChecksum(package);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(package, JsonOptions);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    public static async Task<CalibrationTransferPackage> ReadAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"File not found: {path}", path);
        CalibrationTransferPackage? package;
        try
        {
            string json = await File.ReadAllTextAsync(path, ct);
            package = JsonSerializer.Deserialize<CalibrationTransferPackage>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid calibration transfer package JSON: " + ex.Message, ex);
        }
        if (package == null) throw new InvalidDataException("Empty calibration transfer package.");
        package.Profiles ??= new List<CalibrationTransferProfile>();
        return package;
    }
}
