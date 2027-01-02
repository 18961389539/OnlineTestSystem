using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 与老程序（oldsrc/AirPerformanceTestSystem）对齐的标定/孔表口径，以及现行标准公式回归：
/// 1) 孔径真空度系数（旧 HoleHK / holes.cfg）；2) 标量系数旧程序等价于全 1；
/// 3) IEC 60312-1 / GB/T 38048.2 7.3.7.5：B 法风量无额外密度/电压因子，效率用修正后 P1；
/// 4) A 箱/美标走 ASTM F558-21 公式（表 1 K1、AP=0.117354·Q·hs、Ps=Cp·P）。
/// </summary>
public class LegacyCalibrationAlignmentTests
{
    private const string LegacyHolesCfg = """
        {
          "HolesB":"0, 50, 40, 30, 23, 19, 16, 13, 10, 6.5, 0",
          "HKB":"1,1.37,1.128,1.291,1.182,1.109,1.062,1.027,1.016,0.993,1",
          "HolesA":"0,2.5, 2.25,2.0,1.75,1.5, 1.375,1.25,1.125,1.0, 0.875, 0.75, 0.625, 0.5, 0.375, 0.25, 0.0",
          "HKA":"1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1"
        }
        """;

    [Fact]
    public void LegacyHolesCfg_ParsesOldTables_WithInchToMmForBoxA()
    {
        Assert.True(LegacyHolesConfig.TryParse(LegacyHolesCfg, out LegacyHolesConfig? cfg, out string? error), error);

        Assert.Equal(10, cfg!.BoxB.Count);
        Assert.Contains(cfg.BoxB, x => Math.Abs(x.HoleSizeMm - 50) < 1e-6 && Math.Abs(x.Factor - 1.37) < 1e-6);
        Assert.Contains(cfg.BoxB, x => Math.Abs(x.HoleSizeMm - 6.5) < 1e-6 && Math.Abs(x.Factor - 0.993) < 1e-6);
        Assert.Contains(cfg.BoxB, x => Math.Abs(x.HoleSizeMm) < 1e-6 && Math.Abs(x.Factor - 1) < 1e-6);

        Assert.Equal(16, cfg.BoxA.Count);
        Assert.Contains(cfg.BoxA, x => Math.Abs(x.HoleSizeMm - 63.5) < 1e-6 && Math.Abs(x.Factor - 1) < 1e-6);
        Assert.Contains(cfg.BoxA, x => Math.Abs(x.HoleSizeMm - 6.35) < 1e-6 && Math.Abs(x.Factor - 1) < 1e-6);
        Assert.Contains(cfg.BoxA, x => Math.Abs(x.HoleSizeMm) < 1e-6 && Math.Abs(x.Factor - 1) < 1e-6);

        // 代码内置默认表必须与现场旧 holes.cfg 完全一致（mm 换算后）
        Assert.Equal(
            CalibrationHoleFactors.Serialize(cfg.BoxB),
            CalibrationHoleFactors.Serialize(LegacyCalibrationDefaults.BoxBHoleFactors));
        Assert.Equal(
            CalibrationHoleFactors.Serialize(cfg.BoxA),
            CalibrationHoleFactors.Serialize(LegacyCalibrationDefaults.BoxAHoleFactors));
    }

    [Fact]
    public void LegacyHolesCfg_InvalidInput_ReturnsFalse()
    {
        Assert.False(LegacyHolesConfig.TryParse("not json", out _, out _));
        Assert.False(LegacyHolesConfig.TryParse("""{"HolesB":"0,50","HKB":"1","HolesA":"0,2.5","HKA":"1"}""", out _, out _));
        Assert.False(LegacyHolesConfig.TryParse("""{"HolesB":"0,50","HKB":"1,0","HolesA":"0,2.5","HKA":"1,1"}""", out _, out _));
    }

    [Fact]
    public async Task FreshDatabase_SeedsNeutralScalars_AndLegacyHoleTables()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots_legacy_align_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={path}").Options;
            await using (var db = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(db);
            }

            await using (var db = new AppDbContext(options))
            {
                var profiles = await db.CalibrationProfiles.AsNoTracking().ToListAsync();
                foreach (string key in new[] { CalibrationProfile.BoxBProfileKey, CalibrationProfile.BoxAProfileKey })
                {
                    var p = Assert.Single(profiles, x => x.ProfileKey == key);
                    // 老程序 oldsrc 没有这些标量系数：等价全 1
                    Assert.Equal(1.0, p.KP2, 9);
                    Assert.Equal(1.0, p.KEta, 9);
                    Assert.Equal(1.0, p.KOpenQ, 9);
                    Assert.Equal(1.0, p.KOpenCur, 9);
                    Assert.Equal(1.0, p.KOpenPow, 9);
                    Assert.Equal(1.0, p.KShutH, 9);
                    Assert.Equal(1.0, p.KRpm, 9);
                }

                var boxB = profiles.Single(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
                Assert.True(CalibrationHoleFactors.TryParse(boxB.HoleFactorsJson, out var factorsB, out _));
                Assert.Equal(1.37, factorsB.Single(x => Math.Abs(x.HoleSizeMm - 50) < 1e-6).Factor, 6);
                Assert.Equal(1.0, CalibrationHoleFactors.Resolve(boxB, 0), 6);

                var boxA = profiles.Single(x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
                Assert.True(CalibrationHoleFactors.TryParse(boxA.HoleFactorsJson, out var factorsA, out _));
                Assert.Contains(factorsA, x => Math.Abs(x.HoleSizeMm - 63.5) < 1e-6);
            }
        }
        finally
        {
            try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task FreshDatabase_UsesProvidedLegacyHolesCfgCustomFactors()
    {
        const string custom = """
            {
              "HolesB":"0, 50, 40, 0",
              "HKB":"1, 2.5, 1.5, 1.2",
              "HolesA":"0, 2.0, 0.0",
              "HKA":"1, 1.1, 1.0"
            }
            """;
        Assert.True(LegacyHolesConfig.TryParse(custom, out LegacyHolesConfig? cfg, out _));

        string path = Path.Combine(Path.GetTempPath(), $"ots_legacy_custom_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={path}").Options;
            await using (var db = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(db, cfg);
            }

            await using (var db = new AppDbContext(options))
            {
                var boxB = await db.CalibrationProfiles.AsNoTracking().SingleAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
                Assert.True(CalibrationHoleFactors.TryParse(boxB.HoleFactorsJson, out var factorsB, out _));
                Assert.Equal(2.5, factorsB.Single(x => Math.Abs(x.HoleSizeMm - 50) < 1e-6).Factor, 6);
                Assert.Equal(1.2, factorsB.Single(x => Math.Abs(x.HoleSizeMm) < 1e-6).Factor, 6);

                var boxA = await db.CalibrationProfiles.AsNoTracking().SingleAsync(x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
                Assert.True(CalibrationHoleFactors.TryParse(boxA.HoleFactorsJson, out var factorsA, out _));
                Assert.Equal(1.1, factorsA.Single(x => Math.Abs(x.HoleSizeMm - 50.8) < 1e-6).Factor, 6);
            }
        }
        finally
        {
            try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task Upgrade_FromLegacyAmendDatabase_FillsLegacyHoleFactorTables()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots_legacy_upgrade_{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={path}").Options;
        try
        {
            await using (var db = new AppDbContext(options))
            {
                await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>()
                    .MigrateAsync("20270102000000_AddLegacyVoltageSettings");
                db.CalibrationProfiles.AddRange(
                    new CalibrationProfile { ProfileKey = "Amend3a", KP2 = 1.06, StandardVoltage = 223 },
                    new CalibrationProfile { ProfileKey = "Amend3b", KP2 = 1.11, StandardVoltage = 222 });
                await db.SaveChangesAsync();
            }

            await using (var db = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(db);
            }

            await using (var db = new AppDbContext(options))
            {
                var boxB = await db.CalibrationProfiles.AsNoTracking().SingleAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
                var boxA = await db.CalibrationProfiles.AsNoTracking().SingleAsync(x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
                // 旧 Amend 的标量系数保留（兼容上一版新程序），孔径系数表按旧 holes.cfg 默认值回填。
                Assert.Equal(1.06, boxB.KP2, 6);
                Assert.Equal(1.11, boxA.KP2, 6);
                Assert.True(CalibrationHoleFactors.TryParse(boxB.HoleFactorsJson, out var factorsB, out _));
                Assert.Equal(1.37, factorsB.Single(x => Math.Abs(x.HoleSizeMm - 50) < 1e-6).Factor, 6);
                Assert.True(CalibrationHoleFactors.TryParse(boxA.HoleFactorsJson, out var factorsA, out _));
                Assert.Equal(16, factorsA.Count);
                Assert.Equal(
                    CalibrationHoleFactors.Serialize(LegacyCalibrationDefaults.BoxBHoleFactors),
                    CalibrationHoleFactors.Serialize(factorsB));
                Assert.Equal(
                    CalibrationHoleFactors.Serialize(LegacyCalibrationDefaults.BoxAHoleFactors),
                    CalibrationHoleFactors.Serialize(factorsA));
            }
        }
        finally
        {
            try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void ComputeIec_MatchesIecStandardFormulas_NoExtraFlowFactor_UsesCorrectedPower()
    {
        var input = new IecComputeInput(
            HoleSizeMm: 23, TestVolt: 205, TestCurrent: 5.2, TestPower: 880, TestH: 6.4,
            RatedVoltage: 220, RoomTempC: 31, RoomHumiRh: 72, RoomPressKpa: 99.2);

        var res = AirParaCalculator.Compute(input, TestStandard.EU);

        // IEC 60312-1 / GB/T 38048.2 / EN 60312-1 7.3.7.5 + 7.3.7.3（B 法孔板）：
        // h = hm·Dm^-0.67·(Vrv/Vm)^1.33；q = α·0.032·d²·√h；P1 = P1m·Dm^-0.5·(Vrv/Vm)^2；η = P2/P1。
        double prh = 0.001 * (0.44 - 72 * (2.32 + 0.212 * 31 + 0.00028 * Math.Pow(31, 3)));
        double dM = ((99.2 + prh) / 101.3) * (293.0 / (273.0 + 31));
        double vrvVm = 220.0 / 205.0;
        double expectedH = 6.4 * Math.Pow(dM, -0.67) * Math.Pow(vrvVm, 1.33);
        double alfa = 0.595 + 0.0776 * 2 / 23 - 0.0017 * expectedH;
        double expectedQ = alfa * 0.032 * 23 * 23 * Math.Sqrt(expectedH);
        double expectedP2 = expectedH * expectedQ;
        double expectedP1 = 880 * Math.Pow(dM, -0.5) * Math.Pow(vrvVm, 2);
        double expectedEta = expectedP2 / expectedP1 * 100.0;

        Assert.Equal(expectedH, res.CorrectH, 9);
        Assert.Equal(expectedQ, res.TestQ_Ls, 9);
        Assert.Equal(1.0, res.FlowCorrectionFactor, 9);
        Assert.Equal(expectedP2, res.TestP2, 9);
        Assert.Equal(expectedP1, res.CorrectPow, 9);
        Assert.Equal(expectedEta, res.TestEta, 9);
    }

    [Fact]
    public void ComputeAstm_MatchesF558_21Formulas()
    {
        const double holeMm = 50.8; // 2.0 in
        const double testHkPa = 4.25;
        const double tempC = 27.0;
        const double humi = 68.0;
        const double pressKpa = 100.4;
        const double power = 690.0;
        var input = new IecComputeInput(
            holeMm, TestVolt: 118, TestCurrent: 5.6, TestPower: power, TestH: testHkPa,
            RatedVoltage: 120, RoomTempC: tempC, RoomHumiRh: humi, RoomPressKpa: pressKpa);

        var res = AirParaCalculator.Compute(input, TestStandard.US);

        // 按 ASTM F558-21 9.1~9.3 独立计算
        double bt = pressKpa / 3.3864;
        double tw = -5.806 + 0.672 * tempC - 0.006 * tempC * tempC
                    + (0.061 + 0.004 * tempC + 0.000099 * tempC * tempC) * humi
                    + (-0.000033 - 0.000005 * tempC - 0.0000001 * tempC * tempC) * Math.Sqrt(humi);
        double tdF = tempC * 9 / 5 + 32;
        double twF = tw * 9 / 5 + 32;
        double dUp = 17.68 * bt - 0.001978 * twF * twF + 0.1064 * twF
                     + 0.0024575 * bt * (tdF - twF) - 2.741;
        double dr = dUp / (tdF + 459.7);
        double cs = 1 + 0.667 * (1 - dr);
        double cp = 1 + 0.5 * (1 - dr);

        double testHIn = testHkPa * FlowUnitConverter.KpaToInH2O;
        double correctHIn = testHIn * cs;
        // 表 1，2.000 in：K1 = (0.5757·r² − 0.5853)/(r² − 1.0157)，
        // r = (0.4912·Bt − 0.03607·h)/(0.4912·Bt)，h 为未修正真空度（inH₂O）。
        double r = (0.4912 * bt - 0.03607 * testHIn) / (0.4912 * bt);
        double r2 = r * r;
        double k1 = (0.5757 * r2 - 0.5853) / (r2 - 1.0157);
        double expectedQCfm = 21.844 * 2.0 * 2.0 * k1 * Math.Sqrt(correctHIn);
        double expectedP2 = 0.117354 * expectedQCfm * correctHIn;
        double expectedP1 = power * cp;
        double expectedEta = expectedP2 / expectedP1 * 100;

        Assert.True(res.IsAstm);
        Assert.Equal(expectedQCfm, res.TestQ_Ls * FlowUnitConverter.LiterPerSecondToCfm, 8);
        Assert.Equal(Math.Round(correctHIn, 6), Math.Round(res.CorrectH * FlowUnitConverter.KpaToInH2O, 6));
        Assert.Equal(expectedP2, res.TestP2, 8);
        Assert.Equal(expectedP1, res.CorrectPow, 8);
        Assert.Equal(expectedEta, res.TestEta, 8);
        Assert.Equal(cs, res.AstmCs, 9);
        Assert.Equal(bt, res.AstmBtInHg, 9);
    }

    [Fact]
    public async Task Engine_OpenStep_ReadsFiveSamples_AndUsesLegacyTrimmedAverageVacuum()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            TestVoltage = 220
        };
        var model = new VacuumModelSetting
        {
            ModelName = "LEGACY-AGG",
            Standard = TestStandard.CN,
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1_000_000;
            limit.CurLo = 0; limit.CurHi = 1_000;
            limit.QLo = 0; limit.QHi = 1_000_000;
            limit.VacLo = 0; limit.VacHi = 1_000_000;
            limit.P2Lo = 0; limit.P2Hi = 1_000_000;
            limit.EfficLo = 0; limit.EfficHi = 1_000_000;
        }

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;
        var pressure = new SequencePressureMeter(10, 20, 12, 11, 9);
        var engine = new TestEngine(
            hw.IO, pressure, new ConstantElectricMeter(new ElectricReading(220, 3.45, 690, 50)),
            hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            DataQualityOptions = new DataQualityOptions { Enabled = false }
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(5, pressure.ReadCount);

        // 老程序：5 次压力 [10,20,12,11,9] 去掉 20 和 9，取 (10+12+11)/3 = 11 kPa 参与修正
        double prh = 0.001 * (0.44 - 60 * (2.32 + 0.212 * 20 + 0.00028 * Math.Pow(20, 3)));
        double dM = ((101.3 + prh) / 101.3) * (293.0 / (273.0 + 20.0));
        double expectedVac = Math.Round(11.0 * Math.Pow(dM, -0.67), 2);
        Assert.Equal(expectedVac, record!.TestOpenVac, 6);
    }

    [Fact]
    public async Task Engine_UsRecipe_MatchesPreviewSample_UsingAstmBranch()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            TestVoltage = 120
        };
        var model = new VacuumModelSetting
        {
            ModelName = "US-ASTM-PREVIEW",
            Standard = TestStandard.US,
            RotateVol = 120,
            RatedFrequencyHz = 60,
            FlowUnit = FlowUnit.Cfm,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50.8,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1_000_000;
            limit.CurLo = 0; limit.CurHi = 1_000;
            limit.QLo = 0; limit.QHi = 1_000_000;
            limit.VacLo = 0; limit.VacHi = 1_000_000;
            limit.P2Lo = 0; limit.P2Hi = 1_000_000;
            limit.EfficLo = 0; limit.EfficHi = 1_000_000;
        }

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;
        var profile = LegacyCalibrationDefaults.CreateProfile(TestBox.A);
        profile.HoleFactorsJson = CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(50.8, 1.25) });

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, profile);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(120, 3.45, 690, 60),
            new EnvironmentReading(27, 68, 100.4),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.NotNull(engine.LastRawSample);
        Assert.True(engine.LastRawSample!.IsAstm);
        Assert.Equal(50.8, engine.LastRawSample.HoleSizeMm);

        var applied = CalibrationMath.Apply(profile, engine.LastRawSample);
        double expectedVac = Math.Round(
            engine.LastRawSample.CorrectH * 1.25 * FlowUnitConverter.KpaToInH2O, 2);
        Assert.Equal(expectedVac, record!.TestOpenVac, 6);
        Assert.Equal(record.TestQ, Math.Round(applied.Flow, 2), 6);
        Assert.Equal(record.TestOpenP2, Math.Round(applied.InletPower, 2), 6);
        Assert.Equal(record.TestOpenEta, Math.Round(applied.Efficiency, 2), 6);
        Assert.True(record.TestOpenVac > 0);
        Assert.True(record.TestQ > 0);
    }

    private sealed class ConstantElectricMeter(ElectricReading reading) : OnlineTestSystem.Core.Interfaces.IElectricMeter
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ElectricReading?>(reading);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SequencePressureMeter(params double[] values) : OnlineTestSystem.Core.Interfaces.IPressureMeter
    {
        private int _index;
        public int ReadCount => _index;
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<double?> ReadPressureAsync(CancellationToken ct = default)
        {
            int index = Interlocked.Increment(ref _index) - 1;
            double value = values[Math.Min(index, values.Length - 1)];
            return Task.FromResult<double?>(value);
        }
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
