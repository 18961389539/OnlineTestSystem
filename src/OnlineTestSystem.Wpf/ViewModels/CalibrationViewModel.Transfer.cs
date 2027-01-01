using System.IO;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// CalibrationViewModel 的「设备间传递」部分：
/// 导出已确认工位的 B/A 两套标定系数与孔径表为 .otscal 传递包；
/// 目标工位导入后载入本页，原有证书保留，旧核查自动过期，需再核查或标准样机比对。
/// </summary>
public sealed partial class CalibrationViewModel
{
    /// <summary>导出当前两套箱型标定系数与孔径表；不包含证书字段、核查记录与配方。</summary>
    public async Task<bool> ExportCalibrationTransferAsync(string path, string appVersion)
    {
        try
        {
            var (boxB, boxA) = await _repo.GetCalibrationProfilesAsync();
            var package = CalibrationTransfer.BuildPackage(
                appVersion,
                Environment.MachineName,
                new[] { boxB, boxA });
            await CalibrationTransfer.WriteAsync(package, path);

            if (_audit is not null)
            {
                await _audit.LogAsync(
                    AuditActions.ExportCalibrationTransfer,
                    Path.GetFileName(path),
                    after: new
                    {
                        package.SourceMachine,
                        package.CreatedAtUtc,
                        Profiles = package.Profiles.Select(p => p.ProfileKey).ToArray(),
                        package.Checksum
                    });
            }

            SetStatus(OperationStatusKind.Success, Loc.F("MsgCalTransferExported",
                "Calibration transfer package exported: {0}", Path.GetFileName(path)));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exporting calibration transfer package failed");
            SetStatus(OperationStatusKind.Error, Loc.F("MsgCalTransferExportFailed",
                "Exporting the calibration transfer package failed: {0}", ex.Message));
            return false;
        }
    }

    /// <summary>导入已校验的传递包：覆盖 B/A 标定系数与孔径表并写审计，随后载入本页。</summary>
    public async Task<bool> ImportCalibrationTransferAsync(CalibrationTransferPackage package)
    {
        var issues = CalibrationTransfer.Validate(package);
        if (issues.Count > 0)
        {
            SetStatus(OperationStatusKind.Error, Loc.T("MsgCalTransferInvalid", "Calibration transfer package is invalid.")
                            + " " + string.Join("; ", issues.Select(DescribeTransferIssue)));
            return false;
        }

        var profiles = package.Profiles
            .Select(CalibrationTransfer.ToCalibrationProfile)
            .ToList();
        var (beforeB, beforeA) = await _repo.GetCalibrationProfilesAsync();
        var before = new
        {
            BoxBVersion = CalibrationProfileResolver.BuildVersion(beforeB),
            BoxAVersion = CalibrationProfileResolver.BuildVersion(beforeA)
        };
        var after = new
        {
            package.SourceMachine,
            package.CreatedAtUtc,
            package.AppVersion,
            package.Checksum,
            Profiles = profiles
                .Select(p => new { p.ProfileKey, Version = CalibrationProfileResolver.BuildVersion(p) })
                .ToArray()
        };

        string target = string.Join(",", profiles.Select(p => p.ProfileKey));
        var audit = _audit?.Create(AuditActions.ImportCalibrationTransfer, target, before, after);
        try
        {
            await _repo.SaveCalibrationProfilesWithAuditAsync(profiles, audit);
            if (audit is not null) await _audit!.AnchorAsync(audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Importing calibration transfer package failed");
            SetStatus(OperationStatusKind.Error, Loc.F("MsgCalTransferImportFailed",
                "Importing the calibration transfer package failed: {0}", ex.Message));
            return false;
        }

        var (boxB, boxA) = await _repo.GetCalibrationProfilesAsync();
        _profileB = boxB;
        _profileA = boxA;
        ApplyProfile(SelectedBox == TestBox.A ? _profileA : _profileB);
        // 系数已被整包替换：上一套系数下填写的核查/比对输入与结论不能再沿用。
        ResetBoxSpecificInputs();
        _lastSavedAtBoxA = DateTime.Now;
        _lastSavedAtBoxB = DateTime.Now;
        UpdateLastSavedAt();
        RefreshPreview();
        RefreshUnsavedChanges();
        UpdateLatestVerificationDisplay();
        SetStatus(OperationStatusKind.Success, Loc.T("MsgCalTransferImported",
            "Calibration transfer package imported and loaded. Run standard sample comparison or calibration verification before production."));
        return true;
    }

    public static string DescribeTransferIssue(CalibrationTransferIssue issue)
    {
        string suffix = string.IsNullOrWhiteSpace(issue.Detail) ? string.Empty : $" ({issue.Detail})";
        string text = issue.Code switch
        {
            CalibrationTransferIssueCodes.Schema =>
                Loc.T("CalTransferIssueSchema", "Package format identifier mismatch."),
            CalibrationTransferIssueCodes.Version =>
                Loc.T("CalTransferIssueVersion", "Package version is not supported."),
            CalibrationTransferIssueCodes.Checksum =>
                Loc.T("CalTransferIssueChecksum", "Checksum mismatch (the file may have been modified)."),
            CalibrationTransferIssueCodes.Empty =>
                Loc.T("CalTransferIssueEmpty", "The package contains no calibration profiles."),
            CalibrationTransferIssueCodes.Duplicate =>
                Loc.T("CalTransferIssueDuplicate", "Duplicate calibration profile."),
            CalibrationTransferIssueCodes.InvalidProfile =>
                Loc.T("CalTransferIssueInvalid", "Calibration profile content is invalid."),
            _ => issue.Code
        };
        return text + suffix;
    }
}
