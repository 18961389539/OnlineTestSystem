using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 环境数据处理策略（v3.7）验收测试：
/// 传感器断开 / 未配置 / 读取失败 / 实际超限必须可区分；
/// 仅保留生产模式（按配方要求决定是否允许正式测试）；报告必须标识默认值参与计算。
/// </summary>
public class EnvironmentPolicyTests
{
    private static EnvironmentReading DefaultReading() => new(
        20.0, 60.0, 101.3, "Default", EnvironmentDataQuality.Default,
        "Temperature,Humidity,Pressure",
        double.NaN, double.NaN, double.NaN,
        EnvironmentReasonCodes.SensorNotConfigured,
        "COM4", DateTimeOffset.Now, null, nameof(EnvironmentPolicy.Production));

    private static EnvironmentReading OutOfRangeReading() => new(
        20.0, 60.0, 101.3, "Mixed", EnvironmentDataQuality.Mixed,
        "Pressure",
        24.0, 50.0, 93.0,
        EnvironmentReasonCodes.OutOfRange,
        "COM4", DateTimeOffset.Now, null, nameof(EnvironmentPolicy.Production));

    private static AppRuntimeSettings Settings(EnvironmentPolicy policy) => new()
    {
        EnvironmentProcessingPolicy = policy
    };

    [Theory]
    [InlineData(EnvironmentRequirement.AllowFallback, false)]
    [InlineData(EnvironmentRequirement.RequireMeasured, true)]
    [InlineData(EnvironmentRequirement.RequireInRange, true)]
    public void EnvironmentSensorEnabled_DerivesFromRecipeRequirement(EnvironmentRequirement requirement, bool expected)
    {
        var model = new VacuumModelSetting { EnvironmentRequirementMode = requirement };

        Assert.Equal(expected, EnvironmentPolicyEvaluator.UsesEnvironmentSensor(model));
        Assert.False(EnvironmentPolicyEvaluator.UsesEnvironmentSensor(null));
    }

    [Theory]
    [InlineData(0)] // 旧库严格策略值
    [InlineData(2)] // 旧库工程策略值
    public void LegacyPolicyValues_NormalizeToProduction(int legacy)
    {
        var settings = new AppRuntimeSettings
        {
            EnvironmentProcessingPolicy = (EnvironmentPolicy)legacy
        };

        Assert.Equal(EnvironmentPolicy.Production, EnvironmentPolicyEvaluator.ResolvePolicy(settings));
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            DefaultReading(), new VacuumModelSetting(), settings);
        Assert.Equal(EnvironmentPolicy.Production, assessment.Policy);
    }

    [Fact]
    public void Production_AllowFallback_ContinuesButIsMarked()
    {
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            DefaultReading(), new VacuumModelSetting(), Settings(EnvironmentPolicy.Production));

        Assert.True(assessment.AllowsFormalTest);
        Assert.False(assessment.MeetsRequirement);
    }

    [Fact]
    public void Production_RequireMeasured_BlocksDefaultEnvironment()
    {
        var model = new VacuumModelSetting
        {
            EnvironmentRequirementMode = EnvironmentRequirement.RequireMeasured
        };
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            DefaultReading(), model, Settings(EnvironmentPolicy.Production));

        Assert.False(assessment.AllowsFormalTest);
    }

    [Fact]
    public void Production_RequireInRange_BlocksActualOverpressure()
    {
        var model = new VacuumModelSetting
        {
            EnvironmentRequirementMode = EnvironmentRequirement.RequireInRange,
            EnvPressureMinKpa = 95,
            EnvPressureMaxKpa = 106
        };
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            OutOfRangeReading(), model, Settings(EnvironmentPolicy.Production));

        Assert.False(assessment.AllowsFormalTest);
        Assert.False(assessment.MeetsRequirement);
        Assert.Equal(EnvironmentReasonCodes.OutOfRange, assessment.ReasonCode);
    }

    [Fact]
    public void Production_RequireMeasured_AllowsMeasuredEnvironment()
    {
        var model = new VacuumModelSetting
        {
            EnvironmentRequirementMode = EnvironmentRequirement.RequireMeasured
        };
        var reading = new EnvironmentReading(
            24.0, 50.0, 101.0, "Sensor", EnvironmentDataQuality.Measured,
            string.Empty, 24.0, 50.0, 101.0, EnvironmentReasonCodes.None, "COM4", DateTimeOffset.Now);
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            reading, model, Settings(EnvironmentPolicy.Production));

        Assert.True(assessment.AllowsFormalTest);
        Assert.True(assessment.MeetsRequirement);
    }

    [Fact]
    public void MockHardware_KeepsProductionPolicy()
    {
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnvironmentProcessingPolicy = EnvironmentPolicy.Production
        };
        var assessment = EnvironmentPolicyEvaluator.Evaluate(
            DefaultReading(), new VacuumModelSetting(), settings);

        Assert.True(assessment.AllowsFormalTest);
        Assert.Equal(EnvironmentPolicy.Production, assessment.Policy);
    }

    [Fact]
    public void RecipeRange_IsUsedInsteadOfHardCodedDefault()
    {
        var model = new VacuumModelSetting
        {
            EnvPressureMinKpa = 80,
            EnvPressureMaxKpa = 100
        };
        Assert.True(EnvironmentPolicyEvaluator.RangeOf(model).Contains(24, 50, 93));
    }

    [Fact]
    public async Task Monitor_ClassifiesDisconnectedSensor()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, new DisconnectedSensor());
        engine.UpdateConfiguration(new VacuumModelSetting
        {
            RotateVol = 220,
            EnvironmentRequirementMode = EnvironmentRequirement.RequireMeasured
        }, settings,
            new CalibrationProfile(), new CalibrationProfile());

        var ready = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Environment.FallbackReason == EnvironmentReasonCodes.SensorDisconnected)
                ready.TrySetResult(snapshot);
        };

        engine.StartMonitor();
        try
        {
            var snapshot = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(EnvironmentDataQuality.Default, snapshot.Environment.Quality);
            Assert.True(double.IsNaN(snapshot.Environment.RawPressureKpa));
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task Monitor_ClassifiesActualOverpressureAsOutOfRange()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            DefaultPressureKpa = 101.3
        };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, new OutOfRangeSensor());
        engine.UpdateConfiguration(new VacuumModelSetting
        {
            RotateVol = 220,
            EnvironmentRequirementMode = EnvironmentRequirement.RequireInRange
        }, settings,
            new CalibrationProfile(), new CalibrationProfile());

        var ready = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Environment.FallbackReason == EnvironmentReasonCodes.OutOfRange)
                ready.TrySetResult(snapshot);
        };

        engine.StartMonitor();
        try
        {
            var snapshot = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(EnvironmentDataQuality.Mixed, snapshot.Environment.Quality);
            Assert.Equal("Pressure", snapshot.Environment.FallbackFields);
            Assert.Equal(110.0, snapshot.Environment.RawPressureKpa);
            Assert.Equal(101.3, snapshot.Environment.AtmosphericPressure);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task ProductionRequireInRange_BlocksFormalTestBeforeHardwareMoves()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = false,
            EnvironmentProcessingPolicy = EnvironmentPolicy.Production
        };

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(new VacuumModelSetting
            {
                ModelName = "ENV-BLOCK",
                RotateVol = 220,
                EnvironmentRequirementMode = EnvironmentRequirement.RequireInRange
            },
            settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            DefaultReading(),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Contains("Environment", engine.CurrentSnapshot.StepMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Report_ShowsRawAndUsedValuesForFallback()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "ENV-REPORT",
            EnvPressureMinKpa = 95,
            EnvPressureMaxKpa = 107
        };
        model.EnsureStepLimits();
        var snapshot = SpecSnapshot.From(model, new CalibrationProfile(), OutOfRangeReading()).ToJson();
        var record = new TestRecord
        {
            RecId = "R-ENV",
            Sn = "SN-ENV",
            ModelName = "ENV-REPORT",
            EnvTempC = 20.0,
            EnvHumiRh = 60.0,
            EnvPressureKpa = 101.3,
            TestValue = "OK",
            SpecSnapshotJson = snapshot
        };

        var data = new TestReportDataBuilder().Build(record, ReportTexts.Default);

        Assert.NotNull(data.Environment);
        Assert.True(data.Environment!.UsesFallback);
        Assert.Equal(93.0, data.Environment.RawPressureKpa);
        Assert.Equal(101.3, data.Environment.PressureKpa);
        Assert.Equal(EnvironmentReasonCodes.OutOfRange, data.Environment.ReasonCode);
        Assert.Contains("DEFAULT VALUE USED IN CALCULATION", data.Environment.Summary);
        Assert.Contains("93.0", data.Environment.Summary);
        Assert.Contains("101.3", data.Environment.Summary);
    }

    private sealed class DisconnectedSensor : ITempHumiSensor
    {
        public bool IsConnected => false;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<EnvironmentReading?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class OutOfRangeSensor : ITempHumiSensor
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<EnvironmentReading?>(
                new EnvironmentReading(24.0, 50.0, 110.0, "Sensor", EnvironmentDataQuality.Measured));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
