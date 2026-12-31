using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Mock;

namespace OnlineTestSystem.Tests;

public class MockSimulationDataTests
{
    [Fact]
    public async Task Pressure_ChangesWithinBatchAndAcrossPowerCycles()
    {
        var state = new MockHardwareState();
        var meter = new MockPressureMeter(state);

        state.CleanerPoweredOn = true;
        // 全堵（真空）：四只堵孔缸全部伸出
        state.OpenCylinderOn = true;
        state.EtaCylinderOn = true;
        state.EtaCylinder2On = true;
        state.EtaCylinder3On = true;

        var firstCycle = new List<double>();
        for (int i = 0; i < 30; i++)
            firstCycle.Add((await meter.ReadPressureAsync())!.Value);

        Assert.All(firstCycle, value => Assert.InRange(value, 16.3, 17.3));
        Assert.True(firstCycle.Distinct().Count() > 1);

        // 跨批次差异取确定性来源：批次偏置 = ((批号×37 % 9)-4)×0.003，遍历 9 个批次
        // 覆盖 -0.012~+0.012 全幅（0.024），远大于随机游走/噪声对批次均值的影响。
        // 原先只比较批 1/批 2（确定性差仅 0.003），要靠随机项跨过 0.005 阈值，
        // 满负载并发时会概率性失败。
        var cycleAverages = new List<double> { firstCycle.Average() };
        for (int cycle = 2; cycle <= 9; cycle++)
        {
            state.CleanerPoweredOn = false;
            Assert.Equal(0.0, (await meter.ReadPressureAsync())!.Value);
            state.CleanerPoweredOn = true;

            var batch = new List<double>();
            for (int i = 0; i < 10; i++)
                batch.Add((await meter.ReadPressureAsync())!.Value);
            Assert.All(batch, value => Assert.InRange(value, 16.3, 17.3));
            cycleAverages.Add(batch.Average());
        }

        Assert.True(cycleAverages.Max() - cycleAverages.Min() > 0.010,
            $"cycle averages must spread with the deterministic batch bias: " +
            $"[{string.Join(", ", cycleAverages.Select(a => a.ToString("F3")))}]");
    }

    [Fact]
    public async Task Electric_ReportsLoadDependentValuesWithVariation()
    {
        var state = new MockHardwareState();
        var meter = new MockElectricMeter(state);
        state.CleanerPoweredOn = true;
        // 全开：只留全开孔，三只效率孔缸全部伸出堵住
        state.OpenCylinderOn = false;
        state.EtaCylinderOn = true;
        state.EtaCylinder2On = true;
        state.EtaCylinder3On = true;

        var readings = new List<ElectricReading>();
        for (int i = 0; i < 20; i++)
            readings.Add((await meter.ReadAsync())!.Value);

        Assert.All(readings, reading =>
        {
            Assert.InRange(reading.Voltage, 219, 221);
            Assert.InRange(reading.Current, 3.3, 3.6);
            // 功率包络必须按生成器算：NextElectricFactor 给出 1 ± (cycleBias 1.21% + wave 0.5% + walk 1.5%)，
            // 再叠加 ±1.5 W 噪声，690 W 名义值实际可达 666~714 W。
            // 原先写死 670~710 会在整机测试满负载并发时偶发越界（Power 是随机项，电流/电压不是）。
            Assert.InRange(reading.Power, 660, 720);
            Assert.InRange(reading.Frequency, 49.9, 50.1);
        });
        Assert.True(readings.Select(x => x.Current).Distinct().Count() > 1);
        Assert.True(readings.Select(x => x.Power).Distinct().Count() > 1);
    }

    [Fact]
    public async Task TemperatureHumiditySensor_ReturnsPlausibleDriftingEnvironment()
    {
        var state = new MockHardwareState();
        var sensor = new MockTempHumiSensor(state);

        var readings = new List<EnvironmentReading>();
        for (int i = 0; i < 10; i++)
            readings.Add((await sensor.ReadAsync())!.Value);

        Assert.All(readings, reading =>
        {
            Assert.InRange(reading.Temperature, 19, 24);
            Assert.InRange(reading.Humidity, 50, 66);
            Assert.InRange(reading.AtmosphericPressure, 100.8, 102.0);
        });

    }

}