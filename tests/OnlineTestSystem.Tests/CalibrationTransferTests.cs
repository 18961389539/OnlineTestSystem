using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

public class CalibrationTransferTests
{
    private static CalibrationProfile Profile(string key, double factor = 1.0) => new()
    {
        ProfileKey = key,
        KP2 = factor,
        KEta = 1.0,
        KOpenQ = factor,
        KOpenCur = 1.0,
        KOpenPow = 1.0,
        KShutH = 1.0,
        KRpm = 1.0,
        StandardVoltage = 220,
        HoleFactorsJson = "[{\"HoleSizeMm\":50,\"Factor\":1.37}]"
    };

    private static CalibrationTransferPackage BuildSamplePackage() => CalibrationTransfer.BuildPackage(
        "test-version",
        "STATION-A",
        new[] { Profile(CalibrationProfile.BoxBProfileKey, 1.05), Profile(CalibrationProfile.BoxAProfileKey) },
        "note",
        new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void BuildPackage_ProducesValidPackageWithBothBoxesAndChecksum()
    {
        var package = BuildSamplePackage();

        Assert.Empty(CalibrationTransfer.Validate(package));
        Assert.Equal(CalibrationTransfer.SchemaName, package.Schema);
        Assert.Equal(CalibrationTransfer.CurrentSchemaVersion, package.SchemaVersion);
        Assert.Equal(new[] { "BoxA", "BoxB" }, package.Profiles.Select(x => x.ProfileKey).ToArray());
        Assert.Equal(64, package.Checksum.Length);
        Assert.Equal(package.Checksum, CalibrationTransfer.ComputeChecksum(package));
    }

    [Fact]
    public void ComputeChecksum_IsStableAcrossProfileOrder()
    {
        var package = BuildSamplePackage();
        var reordered = BuildSamplePackage();
        reordered.Profiles.Reverse();

        Assert.Equal(CalibrationTransfer.ComputeChecksum(package), CalibrationTransfer.ComputeChecksum(reordered));
    }

    [Fact]
    public void Validate_TamperedCoefficient_ReportsChecksumIssue()
    {
        var package = BuildSamplePackage();
        package.Profiles[0].KOpenQ += 0.1;

        var issues = CalibrationTransfer.Validate(package);

        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.Checksum);
    }

    [Fact]
    public void Validate_InvalidSchemaVersionOrEmpty_ReportsAllIssues()
    {
        var package = BuildSamplePackage();
        package.Schema = "Other";
        package.SchemaVersion = 99;
        package.Profiles.Clear();
        package.Checksum = CalibrationTransfer.ComputeChecksum(package);

        var issues = CalibrationTransfer.Validate(package);

        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.Schema);
        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.Version);
        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.Empty);
    }

    [Fact]
    public void Validate_InvalidProfileKeyOrDuplicate_IsReported()
    {
        var package = BuildSamplePackage();
        package.Profiles.Add(new CalibrationTransferProfile { ProfileKey = "BoxC" });
        package.Profiles.Add(new CalibrationTransferProfile { ProfileKey = "BoxB" });
        package.Checksum = CalibrationTransfer.ComputeChecksum(package);

        var issues = CalibrationTransfer.Validate(package);

        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.InvalidProfile);
        Assert.Contains(issues, x => x.Code == CalibrationTransferIssueCodes.Duplicate);
    }

    [Fact]
    public async Task WriteAndRead_RoundTripsWithValidChecksum()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots_transfer_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "transfer.otscal");
            var package = BuildSamplePackage();
            await CalibrationTransfer.WriteAsync(package, path);
            Assert.True(File.Exists(path));

            var read = await CalibrationTransfer.ReadAsync(path);
            Assert.Empty(CalibrationTransfer.Validate(read));
            Assert.Equal(package.Checksum, read.Checksum);
            Assert.Equal(package.SourceMachine, read.SourceMachine);
            Assert.Equal(2, read.Profiles.Count);
            Assert.Equal(1.05, read.Profiles.Single(x => x.ProfileKey == "BoxB").KOpenQ, 6);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ToCalibrationProfile_KeepsOnlyCoefficientsAndHoleTable()
    {
        var missingCertSource = new CalibrationProfile
        {
            ProfileKey = "BoxB",
            KOpenQ = 1.1,
            CertificateNo = "CERT-IGNORED",
            StandardDeviceSerialNumber = "STANDARD-IGNORED",
            HoleFactorsJson = "[]"
        };
        var transfer = CalibrationTransfer.FromProfile(missingCertSource);
        var restored = CalibrationTransfer.ToCalibrationProfile(transfer);

        Assert.Equal(1.1, restored.KOpenQ, 6);
        Assert.Equal(string.Empty, restored.CertificateNo);
        Assert.Equal(string.Empty, restored.StandardDeviceSerialNumber);
    }

    [Fact]
    public void StandardSampleEvaluator_ComputesRowsAndOverallPass()
    {
        var pass = StandardSampleComparisonEvaluator.EvaluateRow(
            CalibrationVerificationItems.Vacuum, "kPa", 100, 102, 5);
        var fail = StandardSampleComparisonEvaluator.EvaluateRow(
            CalibrationVerificationItems.Flow, "L/s", 50, 40, 5);

        Assert.True(pass.Passed);
        Assert.Equal(2.0, pass.DeviationPct, 6);
        Assert.False(fail.Passed);
        Assert.Equal(20.0, fail.DeviationPct, 6);
        Assert.False(StandardSampleComparisonEvaluator.AllPassed(new[] { pass, fail }));
        Assert.True(StandardSampleComparisonEvaluator.AllPassed(new[] { pass }));
        Assert.False(StandardSampleComparisonEvaluator.AllPassed(Array.Empty<StandardSampleComparisonRow>()));
    }

    [Fact]
    public void AuditActions_IncludeComparisonAndTransferActions()
    {
        Assert.Contains(AuditActions.StandardSampleComparison, AuditActions.All);
        Assert.Contains(AuditActions.ExportCalibrationTransfer, AuditActions.All);
        Assert.Contains(AuditActions.ImportCalibrationTransfer, AuditActions.All);
    }
}
