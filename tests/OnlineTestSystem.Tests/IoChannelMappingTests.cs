using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// IO 卡通道映射（功能 → Y/X 通道号）的默认值、持久化、校验与引擎生效回归测试。
/// </summary>
public class IoChannelMappingTests
{
    [Fact]
    public void Default_MatchesFieldWiring()
    {
        var map = IoChannelMapping.Default;

        Assert.Equal(1, map.DcSupply);
        Assert.Equal(2, map.AcSupply);
        Assert.Equal(3, map.OpenCylinder);
        Assert.Equal(4, map.EtaCylinder);
        Assert.Equal(9, map.EtaCylinder2);
        Assert.Equal(10, map.EtaCylinder3);
        Assert.Equal(5, map.YellowLight);
        Assert.Equal(6, map.GreenLight);
        Assert.Equal(7, map.RedLight);
        Assert.Equal(8, map.Buzzer);
        Assert.Equal(1, map.EmergencyStop);
        Assert.Equal(2, map.LeftStart);
        Assert.Equal(3, map.RightStart);
        Assert.True(map.IsValid());
        Assert.Equal(2, map.GetInterlockedChannel(1));
        Assert.Equal(1, map.GetInterlockedChannel(2));
        Assert.Null(map.GetInterlockedChannel(3));
    }

    [Fact]
    public void Json_RoundTripsCustomMapping()
    {
        var custom = new IoChannelMapping
        {
            DcSupply = 11,
            AcSupply = 12,
            OpenCylinder = 3,
            EtaCylinder = 4,
            EtaCylinder2 = 7,
            EtaCylinder3 = 8,
            YellowLight = 5,
            GreenLight = 6,
            RedLight = 13,
            Buzzer = 14,
            EmergencyStop = 4,
            LeftStart = 5,
            RightStart = 6
        };

        var restored = IoChannelMapping.FromJson(custom.ToJson());

        Assert.Equal(11, restored.DcSupply);
        Assert.Equal(12, restored.AcSupply);
        Assert.Equal(3, restored.OpenCylinder);
        Assert.Equal(4, restored.EtaCylinder);
        Assert.Equal(7, restored.EtaCylinder2);
        Assert.Equal(8, restored.EtaCylinder3);
        Assert.Equal(13, restored.RedLight);
        Assert.Equal(14, restored.Buzzer);
        Assert.Equal(4, restored.EmergencyStop);
        Assert.Equal(6, restored.RightStart);
        Assert.Equal(12, restored.GetInterlockedChannel(11));
        Assert.Equal(11, restored.GetInterlockedChannel(12));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{bad json")]
    [InlineData("{\"OpenCylinder\":0}")]   // 越界
    [InlineData("{\"OpenCylinder\":9}")]   // 越界
    [InlineData("{\"OpenCylinder\":4}")]   // 与 EtaCylinder 重复
    [InlineData("{\"EtaCylinder2\":4}")]   // 与 EtaCylinder 重复
    [InlineData("{\"EtaCylinder3\":17}")]  // 越界（输出上限 16）
    [InlineData("{\"DcSupply\":2}")]       // 与 AcSupply 重复
    [InlineData("{\"OpenCylinder\":1}")]   // 与 DcSupply 重复
    [InlineData("{\"EmergencyStop\":2}")]  // 与 LeftStart 重复
    public void FromJson_FallsBackToDefaultOnInvalidInput(string? json)
    {
        var map = IoChannelMapping.FromJson(json);

        Assert.Equal(3, map.OpenCylinder);
        Assert.Equal(4, map.EtaCylinder);
        Assert.Equal(9, map.EtaCylinder2);
        Assert.Equal(10, map.EtaCylinder3);
        Assert.Equal(1, map.EmergencyStop);
    }

    [Fact]
    public void ConflictDetection_ReportsDuplicateChannels()
    {
        var outputConflict = new IoChannelMapping { RedLight = 6 }; // 与 GreenLight 冲突
        Assert.True(outputConflict.TryFindOutputConflict(out int y));
        Assert.Equal(6, y);
        Assert.False(outputConflict.TryFindInputConflict(out _));

        var interlockConflict = new IoChannelMapping { DcSupply = 2 }; // 与 AcSupply 冲突
        Assert.True(interlockConflict.TryFindOutputConflict(out int y2));
        Assert.Equal(2, y2);

        var inputConflict = new IoChannelMapping { RightStart = 1 }; // 与 EmergencyStop 冲突
        Assert.True(inputConflict.TryFindInputConflict(out int x));
        Assert.Equal(1, x);
    }

    [Fact]
    public async Task Engine_UsesConfiguredIoMapping()
    {
        await using var hw = new HardwareManager();
        var map = new IoChannelMapping
        {
            OpenCylinder = 11,
            EtaCylinder = 12,
            YellowLight = 13,
            GreenLight = 14,
            RedLight = 15,
            Buzzer = 16
        };
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            IoChannelMapJson = map.ToJson()
        };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        // 自定义映射：全开气缸 Y11、效率1气缸 Y12、效率2/3 沿用默认 Y9/Y10、绿灯 Y14、红灯 Y15
        // Open 步骤：Y11 缩回通气、Y12/Y9/Y10 伸出堵孔；OK 结束：绿灯 Y14 亮、红灯 Y15 灭
        Assert.False(hw.MockState.IsOutputOn(11));
        Assert.True(hw.MockState.IsOutputOn(12));
        Assert.True(hw.MockState.IsOutputOn(9));
        Assert.True(hw.MockState.IsOutputOn(10));
        Assert.False(hw.MockState.IsOutputOn(15));
        // 默认映射的绿灯 Y6 不应被驱动；直流/交流选择输出（Y1/Y2）也不应被测试流程驱动
        Assert.False(hw.MockState.IsOutputOn(6));
        Assert.False(hw.MockState.IsOutputOn(1));
        Assert.False(hw.MockState.IsOutputOn(2));
    }
}
