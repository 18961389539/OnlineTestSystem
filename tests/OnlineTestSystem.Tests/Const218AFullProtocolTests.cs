using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// CONST218A 完整 SCPI 通信库协议测试：每条指令验证发送的命令串与应答解析。
/// 用 <see cref="ScriptedChannel"/> 按队列应答，写指令（无返回）后跟错误队列查询的应答。
/// </summary>
public class Const218AFullProtocolTests
{
    private static async Task<(Const218APressureMeter Meter, ScriptedChannel Channel)> ConnectAsync(params string?[] responses)
    {
        var channel = new ScriptedChannel().Enqueue(responses);
        var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");
        channel.Commands.Clear();
        return (meter, channel);
    }

    /// <summary>写指令 + 错误队列无错误的应答对。</summary>
    private static string?[] WriteOk() => new string?[] { null, "0,\"No error\"" };

    [Fact]
    public async Task Identity_ResetAndClearStatus_FollowManual()
    {
        var (meter, channel) = await ConnectAsync("ConST,218A,SN123456,DPG&V4.01.02.03", "OK");
        await using var _ = meter;

        Const218ADeviceIdentity? identity = await meter.ReadIdentityAsync();
        Assert.NotNull(identity);
        Assert.Equal("ConST", identity!.Manufacturer);
        Assert.Equal("218A", identity.Model);
        Assert.Equal("SN123456", identity.SerialNumber);
        Assert.Equal("DPG", identity.ProductId);
        Assert.Equal("V4.01.02.03", identity.SoftwareVersion);

        Assert.True(await meter.ResetDeviceAsync());
        Assert.True(await meter.ClearStatusAsync());

        Assert.Equal(new[] { "*IDN?", "*RST", "*CLS" }, channel.Commands);
    }

    [Fact]
    public async Task ReadPressureDetailed_ParsesAllThreeModes()
    {
        var (meter, channel) = await ConnectAsync(
            "-16.820,1133",
            "-16.820,KPA",
            "12.500,1133,25.6,1001");
        await using var _ = meter;

        Const218APressureReading? byId = await meter.ReadPressureDetailedAsync(Const218APressureReadMode.ValueWithUnitId);
        Assert.NotNull(byId);
        Assert.Equal(-16.82, byId!.Value, 3);              // 保留符号（真空为负）
        Assert.Equal(1133, byId.UnitId);
        Assert.Equal(PressureUnit.KPa, byId.Unit);

        Const218APressureReading? byName = await meter.ReadPressureDetailedAsync(Const218APressureReadMode.ValueWithUnitName);
        Assert.NotNull(byName);
        Assert.Equal(PressureUnit.KPa, byName!.Unit);
        Assert.Equal(1133, byName.UnitId);

        Const218APressureReading? withTemp = await meter.ReadPressureDetailedAsync(Const218APressureReadMode.ValueWithUnitIdAndTemperature);
        Assert.NotNull(withTemp);
        Assert.Equal(12.5, withTemp!.Value, 3);
        Assert.Equal(25.6, withTemp.Temperature);
        Assert.Equal(1001, withTemp.TemperatureUnitId);

        Assert.Equal(new[] { "PRESsure? 0", "PRESsure? 1", "PRESsure? 2" }, channel.Commands);
    }

    [Fact]
    public void ParsePressureReading_SupportsLegacyColonFormatAndSignedValue()
    {
        Const218APressureReading? legacy = Const218APressureMeter.ParsePressureReading(
            "001:F:MRMD:-000.137:KPA\r\n", Const218APressureReadMode.ValueWithUnitName);
        Assert.NotNull(legacy);
        Assert.Equal(-0.137, legacy!.Value, 3);
        Assert.Equal(PressureUnit.KPa, legacy.Unit);

        Assert.Null(Const218APressureMeter.ParsePressureReading("NaN,KPA", Const218APressureReadMode.ValueWithUnitName));
    }

    [Fact]
    public async Task Units_ReadAndSet_UseDocumentedCommands()
    {
        var (meter, channel) = await ConnectAsync(
            "1133", "KPA", "1133,KPA",
            null, "0,\"No error\"",
            null, "0,\"No error\"",
            null, "0,\"No error\"");
        await using var _ = meter;

        Assert.Equal(1133, await meter.ReadUnitIdAsync());
        Assert.Equal("KPA", await meter.ReadUnitNameAsync());
        Const218AUnitInfo? info = await meter.ReadUnitInfoAsync();
        Assert.Equal(1133, info!.UnitId);
        Assert.Equal("KPA", info.UnitName);

        Assert.True(await meter.SetUnitByIdAsync(1133));
        Assert.True(await meter.SetUnitByNameAsync("KPA"));
        Assert.True(await meter.StepUnitAsync(-1));

        // 非法参数不发指令
        Assert.False(await meter.SetUnitByNameAsync("K PA"));
        Assert.False(await meter.SetUnitByIdAsync(0));

        Assert.Equal(
            new[]
            {
                "PRESsure:UNIT? 0", "PRESsure:UNIT? 1", "PRESsure:UNIT? 2",
                "PRESsure:UNIT 1133", "SYSTem:ERRor?",
                "PRESsure:UNIT KPA", "SYSTem:ERRor?",
                "PRESsure:UNIT:NEXT -1", "SYSTem:ERRor?"
            },
            channel.Commands);
    }

    [Fact]
    public async Task PressureTypeOnlineAndRange_ParseReplies()
    {
        var (meter, channel) = await ConnectAsync("G", "1", "-100,100,KPA,G", "1000,1133");
        await using var _ = meter;

        Assert.Equal(Const218APressureType.Gauge, await meter.ReadPressureTypeAsync());
        Assert.True(await meter.ReadPressureModuleOnlineAsync());

        Const218APressureRange? range = await meter.ReadPressureRangeAsync(useUnitName: true);
        Assert.NotNull(range);
        Assert.Equal(-100, range!.Lower);
        Assert.Equal(100, range.Upper);
        Assert.Equal(PressureUnit.KPa, range.Unit);
        Assert.Equal(Const218APressureType.Gauge, range.Type);

        // 单位字段为数字 Id 时同样可解析
        Const218APressureRange? byId = Const218APressureMeter.ParsePressureRange("0,1000,1130,G");
        Assert.Equal(1130, byId!.UnitId);
        Assert.Equal(PressureUnit.Pa, byId.Unit);

        Assert.Equal(
            new[] { "PRESsure:PTYPe?", "PRESsure:ONLine?", "PRESsure:RANGe? 1" },
            channel.Commands);
    }

    [Fact]
    public async Task ResolutionAndFilter_FollowManualRanges()
    {
        var (meter, channel) = await ConnectAsync(
            "5",
            null, "0,\"No error\"",
            "1,0.05",
            "2,0.05,8,1",
            null, "0,\"No error\"",
            null, "0,\"No error\"",
            null, "0,\"No error\"");
        await using var _ = meter;

        Assert.Equal(5, await meter.ReadResolutionAsync());
        Assert.True(await meter.SetResolutionAsync(4));
        Assert.False(await meter.SetResolutionAsync(3));

        Const218AFilterSettings? firstOrder = await meter.ReadFilterAsync();
        Assert.Equal(Const218AFilterMode.FirstOrder, firstOrder!.Mode);
        Assert.Equal(0.05, firstOrder.FirstOrderCoefficient);

        Const218AFilterSettings? all = await meter.ReadFilterAsync(readAll: true);
        Assert.Equal(Const218AFilterMode.Average, all!.Mode);
        Assert.Equal(0.05, all.FirstOrderCoefficient);
        Assert.Equal(8, all.AverageWindowSize);
        Assert.Equal(1, all.AverageTrimPairs);

        Assert.True(await meter.SetFilterAsync(new Const218AFilterSettings(Const218AFilterMode.None)));
        Assert.True(await meter.SetFilterAsync(new Const218AFilterSettings(Const218AFilterMode.FirstOrder, 0.3)));
        Assert.True(await meter.SetFilterAsync(new Const218AFilterSettings(Const218AFilterMode.Average, AverageWindowSize: 8, AverageTrimPairs: 1)));

        // 越界参数不发指令
        Assert.False(await meter.SetFilterAsync(new Const218AFilterSettings(Const218AFilterMode.FirstOrder, 0.01)));
        Assert.False(await meter.SetFilterAsync(new Const218AFilterSettings(Const218AFilterMode.Average, AverageWindowSize: 8, AverageTrimPairs: 4)));

        Assert.Equal(
            new[]
            {
                "PRESsure:RESolution?", "PRESsure:RESolution 4", "SYSTem:ERRor?",
                "PRESsure:FILTer? 0", "PRESsure:FILTer? 1",
                "PRESsure:FILTer 0", "SYSTem:ERRor?",
                "PRESsure:FILTer 1,0.3", "SYSTem:ERRor?",
                "PRESsure:FILTer 2,8,1", "SYSTem:ERRor?"
            },
            channel.Commands);
    }

    [Fact]
    public async Task PeakTareAndRate_RoundTrip()
    {
        var (meter, channel) = await ConnectAsync(
            "1.2,16.8,1133",
            null, "0,\"No error\"",
            "1,0.25,1133",
            null, "0,\"No error\"",
            null, "0,\"No error\"",
            "2,1,3",
            null, "0,\"No error\"");
        await using var _ = meter;

        Const218APeakReading? peak = await meter.ReadPeakAsync();
        Assert.Equal(1.2, peak!.Minimum);
        Assert.Equal(16.8, peak.Maximum);
        Assert.Equal(PressureUnit.KPa, peak.Unit);
        Assert.True(await meter.ResetPeakAsync());

        Const218ATareState? tare = await meter.ReadTareAsync();
        Assert.True(tare!.Enabled);
        Assert.Equal(0.25, tare.Value);
        Assert.Equal(1133, tare.UnitId);

        Assert.True(await meter.SetTareAsync(true, 0.25, 1133));
        Assert.True(await meter.SetTareAsync(false));
        Assert.False(await meter.SetTareAsync(true, value: null, unitId: 1133)); // 有单位无去皮值：拒绝

        Const218ARateSettings? rate = await meter.ReadRateAsync();
        Assert.Equal(new Const218ARateSettings(2, 1, 3), rate);
        Assert.True(await meter.SetRateAsync(new Const218ARateSettings(1, 1, 10)));
        Assert.False(await meter.SetRateAsync(new Const218ARateSettings(3, 1, 10)));

        Assert.Contains("PRESsure:PEAK?", channel.Commands);
        Assert.Contains("PRESsure:PEAK:RESEt", channel.Commands);
        Assert.Contains("PRESsure:TARE? 0", channel.Commands);
        Assert.Contains("PRESsure:TARE 1,0.25,1133", channel.Commands);
        Assert.Contains("PRESsure:TARE 0", channel.Commands);
        Assert.Contains("PRESsure:RATE?", channel.Commands);
        Assert.Contains("PRESsure:RATE 1,1,10", channel.Commands);
    }

    [Fact]
    public async Task UnitListsAndCustomUnit_FollowManual()
    {
        var (meter, channel) = await ConnectAsync(
            "1133,1130,1137",
            "kPa,Pa,bar",
            "1133,1130",
            "kPa,Pa",
            "1133,1130,1132,1137,1138,1141,1145,1147,1150,1156,1158",
            "kPa,Pa,MPa",
            "-1;1133;1.5;MyUnit;MyUnit",
            null, "0,\"No error\"",
            null, "0,\"No error\"",
            null, "0,\"No error\"");
        await using var _ = meter;

        Assert.Equal(new[] { 1133, 1130, 1137 }, await meter.ReadDisplayUnitIdsAsync());
        Assert.Equal(new[] { "kPa", "Pa", "bar" }, await meter.ReadDisplayUnitNamesAsync());
        Assert.Equal(new[] { 1133, 1130 }, await meter.ReadConfigurableUnitIdsAsync());
        Assert.Equal(new[] { "kPa", "Pa" }, await meter.ReadConfigurableUnitNamesAsync());
        Assert.Equal(11, (await meter.ReadAllConfigurableUnitIdsAsync())!.Count);
        Assert.Equal(new[] { "kPa", "Pa", "MPa" }, await meter.ReadAllConfigurableUnitNamesAsync());

        Const218ACustomUnit? custom = await meter.ReadCustomUnitAsync();
        Assert.NotNull(custom);
        Assert.Equal(-1, custom!.Id);
        Assert.Equal(1133, custom.RefId);
        Assert.Equal(1.5f, custom.Coefficient);
        Assert.Equal("MyUnit", custom.Name);

        Assert.True(await meter.SetConfigurableUnitListAsync(new[] { 1133, 1130 }));
        Assert.True(await meter.SetCustomUnitAsync(custom));
        Assert.True(await meter.SelectPresetCustomUnitAsync(1148));
        Assert.False(await meter.SetCustomUnitAsync(new Const218ACustomUnit(1, 1133, 1.0f, "A", "A")));   // Id 必须为负
        Assert.False(await meter.SetConfigurableUnitListAsync(Array.Empty<int>()));

        Assert.Equal(
            new[]
            {
                "PRESsure:UNITs? 0", "PRESsure:UNITs? 1",
                "PRESsure:UNITList? 0", "PRESsure:UNITList? 1",
                "PRESsure:ALLConfigUnits? 0", "PRESsure:ALLConfigUnits? 1",
                "PRESsure:CUNIts?",
                "PRESsure:UNITList 1133,1130", "SYSTem:ERRor?",
                "PRESsure:CUNIts -1;1133;1.5;MyUnit;MyUnit", "SYSTem:ERRor?",
                "PRESsure:CUNIts 1148", "SYSTem:ERRor?"
            },
            channel.Commands);
    }

    [Fact]
    public async Task OverpressureAndCalibrationReminder_ParseReplies()
    {
        var (meter, channel) = await ConnectAsync(
            "16.8 2026-12-31 10:20:30,18.2 2027-01-01 08:00:00",
            "1,30,2026-01-01,2027-01-01",
            null, "0,\"No error\"",
            null, "0,\"No error\"");
        await using var _ = meter;

        IReadOnlyList<Const218AOverpressureRecord>? records = await meter.ReadOverpressureRecordsAsync();
        Assert.Equal(2, records!.Count);
        Assert.Equal(16.8, records[0].Pressure);
        Assert.Equal("2026-12-31", records[0].Date);
        Assert.Equal("10:20:30", records[0].Time);
        Assert.Equal(18.2, records[1].Pressure);

        Const218ACalibrationReminder? reminder = await meter.ReadCalibrationReminderAsync();
        Assert.True(reminder!.Enabled);
        Assert.Equal(30, reminder.AdvanceDays);
        Assert.Equal("2026-01-01", reminder.CalibrationDate);
        Assert.Equal("2027-01-01", reminder.NextCalibrationDate);

        Assert.True(await meter.SetCalibrationReminderAsync(true, 30, "2026-01-01", "2027-01-01"));
        Assert.True(await meter.SetCalibrationInfoAsync("2026-01-01", "2027-01-01"));
        Assert.False(await meter.SetCalibrationInfoAsync("2026-01-01,", "2027-01-01")); // 日期不能含逗号

        Assert.Contains("PRESsure:DANGp?", channel.Commands);
        Assert.Contains("PRESsure:CALWarnInfo 1,30,2026-01-01,2027-01-01", channel.Commands);
        Assert.Contains("PRESsure:CALInfo 2026-01-01,2027-01-01", channel.Commands);
    }

    [Fact]
    public async Task OverpressureAndCalibrationReminder_HandleNoOverloadAndDisabledEmptyDates()
    {
        var (meter, channel) = await ConnectAsync("NoOverload", "0,30,,", null, "0,\"No error\"");
        await using var _ = meter;

        IReadOnlyList<Const218AOverpressureRecord>? records = await meter.ReadOverpressureRecordsAsync();
        Assert.NotNull(records);
        Assert.Empty(records!);

        Const218ACalibrationReminder? reminder = await meter.ReadCalibrationReminderAsync();
        Assert.NotNull(reminder);
        Assert.False(reminder!.Enabled);
        Assert.Equal(30, reminder.AdvanceDays);
        Assert.Equal(string.Empty, reminder.CalibrationDate);
        Assert.Equal(string.Empty, reminder.NextCalibrationDate);
    }

    [Fact]
    public async Task PressureModuleVersion_FallsBackToCombinedVersionReply()
    {
        var (meter, channel) = await ConnectAsync(
            null,
            "DPG V4.0.2.21,DPG V01.00.00");
        await using var _ = meter;

        string? version = await meter.ReadPressureModuleVersionAsync();

        Assert.Equal("DPG V01.00.00", version);
        Assert.Equal(new[] { "SYSTem:VERSion? PM", "SYSTem:VERSion?" }, channel.Commands);
    }

    [Fact]
    public void DataloggerFileRange_ParsesUintMaxAsUnlimitedSentinel()
    {
        Const218ADataloggerFileRange? range = Const218APressureMeter.ParseDataloggerFileRange("0,0,4294967295");

        Assert.NotNull(range);
        Assert.Equal(0, range!.FirstIndex);
        Assert.Equal(0, range.EndIndexExclusive);
        Assert.Equal(-1, range.MaxFileCount);
    }

    [Fact]
    public async Task ErrorQueue_ParsesCodesAndNeverTreatsGarbageAsNoError()
    {
        var (meter, _) = await ConnectAsync("-200,\"Execution error\"");
        await using var __ = meter;
        Const218AScpiError? error = await meter.ReadErrorQueueAsync();
        Assert.Equal(-200, error!.Code);
        Assert.Equal("Execution error", error.Message);
        Assert.False(error.IsNoError);

        Assert.Equal(0, Const218APressureMeter.ParseErrorResponse("0,\"No error\"")!.Code);
        Assert.True(Const218APressureMeter.ParseErrorResponse("+0, No error")!.IsNoError);
        Assert.False(Const218APressureMeter.ParseErrorResponse("garbage reply")!.IsNoError);
        Assert.Null(Const218APressureMeter.ParseErrorResponse(null));
    }

    [Fact]
    public async Task SystemSettings_RoundTrip()
    {
        var (meter, channel) = await ConnectAsync(
            "1", null, "0,\"No error\"",
            "V2.0.01.00",
            "2026,12,31", null, "0,\"No error\"",
            "23,59,58", null, "0,\"No error\"",
            "80,30", null, "0,\"No error\"",
            "1", null, "0,\"No error\"",
            "1,300", null, "0,\"No error\"",
            "1.52,4", "87",
            "1", null, "0,\"No error\"",
            "1001,°C", null, "0,\"No error\"",
            "1,9600,8,2,0",
            null, "0,\"No error\"",
            "218A-BT,AA:BB:CC:DD:EE:FF",
            null, "0,\"No error\"",
            "1",
            null, "0,\"No error\"",
            null, "0,\"No error\"");
        await using var _ = meter;

        Assert.True(await meter.ReadKeyLockedAsync());
        Assert.True(await meter.SetKeyLockedAsync(false));
        Assert.Equal("V2.0.01.00", await meter.ReadPressureModuleVersionAsync());

        Assert.Equal(new DateTime(2026, 12, 31), await meter.ReadDateAsync());
        Assert.True(await meter.SetDateAsync(new DateTime(2027, 1, 1)));
        Assert.Equal(new TimeSpan(23, 59, 58), await meter.ReadTimeAsync());
        Assert.True(await meter.SetTimeAsync(new TimeSpan(8, 5, 9)));

        Const218ABacklightSettings? backlight = await meter.ReadBacklightSettingsAsync();
        Assert.Equal(80, backlight!.BrightnessPercent);
        Assert.Equal(30, backlight.AutoOffSeconds);
        Assert.True(await meter.SetBacklightSettingsAsync(backlight));
        Assert.False(await meter.SetBacklightSettingsAsync(new Const218ABacklightSettings(80, 601)));

        Assert.True(await meter.ReadBacklightAsync());
        Assert.True(await meter.SetBacklightAsync(false));

        Const218AAutoPowerOffSettings? autoOff = await meter.ReadAutoPowerOffAsync();
        Assert.True(autoOff!.Enabled);
        Assert.Equal(300, autoOff.Seconds);
        Assert.True(await meter.SetAutoPowerOffAsync(autoOff));
        Assert.False(await meter.SetAutoPowerOffAsync(new Const218AAutoPowerOffSettings(true, 30)));

        Const218ABatteryCapacity? battery = await meter.ReadBatteryCapacityAsync();
        Assert.Equal(1.52, battery!.Voltage);
        Assert.Equal(4, battery.Bars);
        Assert.Equal(87, await meter.ReadBatteryPercentAsync());

        Assert.True(await meter.ReadOnHomeScreenAsync());
        Assert.True(await meter.GoHomeAsync());

        Const218ATemperatureUnitInfo? tempUnit = await meter.ReadTemperatureUnitAsync();
        Assert.Equal(1001, tempUnit!.UnitId);
        Assert.Equal("°C", tempUnit.UnitName);
        Assert.True(await meter.SetTemperatureUnitAsync(Const218ATemperatureUnit.Fahrenheit));

        Const218ASerialCommSettings? comm = await meter.ReadSerialCommSettingsAsync();
        Assert.Equal(new Const218ASerialCommSettings(1, 9600, 8, 2, 0), comm);
        Assert.True(await meter.SetSerialCommSettingsAsync(comm!));
        Assert.False(await meter.SetSerialCommSettingsAsync(new Const218ASerialCommSettings(0, 9600, 8, 2, 0)));
        Assert.False(await meter.SetSerialCommSettingsAsync(new Const218ASerialCommSettings(1, 9600, 6, 2, 0)));

        Const218ABluetoothInfo? bluetooth = await meter.ReadBluetoothInfoAsync();
        Assert.Equal("218A-BT", bluetooth!.Name);
        Assert.Equal("AA:BB:CC:DD:EE:FF", bluetooth.MacAddress);
        Assert.True(await meter.SetBluetoothAsync(true));

        Assert.True(await meter.ComparePasswordAsync("1234"));
        Assert.False(await meter.SetPasswordAsync("12a4"));   // 非 4 位数字不发指令
        Assert.True(await meter.SetPasswordAsync("1234"));
        Assert.True(await meter.ResetPasswordAsync());
        Assert.Null(await meter.ComparePasswordAsync("12a4"));

        Assert.Contains("SYSTem:LOCK?", channel.Commands);
        Assert.Contains("SYSTem:LOCK 0", channel.Commands);
        Assert.Contains("SYSTem:VERSion? PM", channel.Commands);
        Assert.Contains("SYSTem:DATE?", channel.Commands);
        Assert.Contains("SYSTem:DATE 2027,01,01", channel.Commands);
        Assert.Contains("SYSTem:TIME?", channel.Commands);
        Assert.Contains("SYSTem:TIME 08,05,09", channel.Commands);
        Assert.Contains("SYSTem:BACKlight:INFO 80,30", channel.Commands);
        Assert.Contains("SYSTem:BACKlight 0", channel.Commands);
        Assert.Contains("SYSTem:AUTOpoweroff 1,300", channel.Commands);
        Assert.Contains("SYSTem:HOME", channel.Commands);
        Assert.Contains("SYSTem:TEMPerature:UNIT 1002", channel.Commands);
        Assert.Contains("SYSTem:RSCOmm 1,9600,8,2,0", channel.Commands);
        Assert.Contains("SYSTem:BLEInfo?", channel.Commands);
        Assert.Contains("SYSTem:BLUEtooth 1", channel.Commands);
        Assert.Contains("SYSTem:PSW:COMPare 1234", channel.Commands);
        Assert.Contains("SYSTem:PSW:INFO 1234", channel.Commands);
        Assert.Contains("SYSTem:PSW:RESEt", channel.Commands);
    }

    [Fact]
    public async Task DataloggerCommands_FollowManual()
    {
        string fileHeader = "2,20261231,235959,0,100,8,1133,TEST,0,3,guid-1,0,RUN01,G,2048,4,512";
        var (meter, channel) = await ConnectAsync(
            "1", null, "0,\"No error\"",
            "12.5%", null, "0,\"No error\"",
            "0,3,100",
            fileHeader,
            "2048",
            "1", null, "0,\"No error\"",
            "0.1", null, "0,\"No error\"", null, "0,\"No error\"",
            "0.1,1,12.5,0,3,100",
            $"{fileHeader};{fileHeader.Replace("RUN01", "RUN02")}",
            "AQID", "AQID",
            null, "0,\"No error\"",
            "0", null, "0,\"No error\"");
        await using var _ = meter;

        Assert.Equal(Const218ADataloggerType.PressureAndTemperature, await meter.ReadDataloggerTypeAsync());
        Assert.True(await meter.SetDataloggerTypeAsync(Const218ADataloggerType.Pressure));
        Assert.Equal(12.5, await meter.ReadDataloggerUsedSpacePercentAsync());
        Assert.True(await meter.ClearDataloggerAsync());

        Const218ADataloggerFileRange? range = await meter.ReadDataloggerFileRangeAsync();
        Assert.Equal(new Const218ADataloggerFileRange(0, 3, 100), range);

        Const218ADataloggerFileInfo? file = await meter.ReadDataloggerFileInfoAsync(2);
        Assert.NotNull(file);
        Assert.Equal(2, file!.Index);
        Assert.Equal(2, file.SettingsVersion);
        Assert.Equal("20261231", file.Date);
        Assert.Equal("235959", file.Time);
        Assert.Equal(0, file.TotalDurationSeconds);
        Assert.Equal(100, file.IntervalMs);
        Assert.Equal(8, file.ItemSizeBytes);
        Assert.Equal(1133, file.PressureUnitId);
        Assert.Equal("TEST", file.Description);
        Assert.Equal(0, file.FirstFileIndex);
        Assert.Equal(3, file.EndFileIndex);
        Assert.Equal("guid-1", file.Guid);
        Assert.Equal(0, file.TemperatureUnitId);
        Assert.Equal("RUN01", file.FileName);
        Assert.Equal("G", file.PressureType);
        Assert.Equal(2048, file.FileSizeBytes);
        Assert.Equal(4, file.RoundingDigits);
        Assert.Equal(512, file.DataOffsetAddress);

        Assert.Equal(2048, await meter.ReadDataloggerFileSizeAsync(2));
        Assert.True(await meter.ReadDataloggerRunningAsync());
        Assert.True(await meter.SetDataloggerRunningAsync(true));
        Assert.Equal(0.1, await meter.ReadDataloggerIntervalAsync());
        Assert.True(await meter.SetDataloggerIntervalAsync(0.1));
        Assert.True(await meter.SetDataloggerIntervalAsync(2.4)); // 大于等于 1 不带小数，四舍五入为 2
        Assert.False(await meter.SetDataloggerIntervalAsync(0.01));

        Const218ADataloggerInfo? info = await meter.ReadDataloggerInfoAsync();
        Assert.Equal(new Const218ADataloggerInfo(0.1, 1, 12.5, 0, 3, 100), info);

        IReadOnlyList<Const218ADataloggerFileInfo>? list = await meter.ReadDataloggerFileListAsync(0, 1);
        Assert.Equal(2, list!.Count);
        Assert.Equal(0, list[0].Index);
        Assert.Equal(1, list[1].Index);
        Assert.Equal("RUN01", list[0].FileName);
        Assert.Equal("RUN02", list[1].FileName);

        Assert.Equal("AQID", await meter.ReadDataloggerFileDataRawAsync(0, 0, 3));
        Assert.Equal(new byte[] { 1, 2, 3 }, await meter.ReadDataloggerFileDataAsync(0, 0, 3));
        Assert.Null(await meter.ReadDataloggerFileDataRawAsync(0, 0, 0));          // 非法长度不发指令
        Assert.Null(await meter.ReadDataloggerFileDataRawAsync(0, 0, 10241));      // 超过 10240 字节

        Assert.True(await meter.SetDataloggerFileNameAsync("RUN03"));
        Assert.False(await meter.SetDataloggerFileNameAsync("BAD NAME"));
        Assert.False(await meter.ReadDataloggerOverrideAsync());
        Assert.True(await meter.SetDataloggerOverrideAsync(true));

        Assert.Contains("DATalogger:TYPE?", channel.Commands);
        Assert.Contains("DATalogger:TYPE 0", channel.Commands);
        Assert.Contains("DATalogger:SPACe?", channel.Commands);
        Assert.Contains("DATalogger:SPACe 1234", channel.Commands);
        Assert.Contains("DATalogger:FILE?", channel.Commands);
        Assert.Contains("DATalogger:FILEinfo? 2", channel.Commands);
        Assert.Contains("DATalogger:FILEsize? 2", channel.Commands);
        Assert.Contains("DATalogger:RUN?", channel.Commands);
        Assert.Contains("DATalogger:RUN 1", channel.Commands);
        Assert.Contains("DATalogger:INTErval?", channel.Commands);
        Assert.Contains("DATalogger:INTErval 0.1", channel.Commands);
        Assert.Contains("DATalogger:INTErval 2", channel.Commands);
        Assert.Contains("DATalogger:INFO?", channel.Commands);
        Assert.Contains("DATalogger:LISTinfo? 0,1", channel.Commands);
        Assert.Contains("DATalogger:FILeDATa? 0,0,3", channel.Commands);
        Assert.Contains("DATalogger:FILeName RUN03", channel.Commands);
        Assert.Contains("DATalogger:OVERride?", channel.Commands);
        Assert.Contains("DATalogger:OVERride 1", channel.Commands);
    }

    [Fact]
    public async Task WriteChecked_ReturnsFalse_WhenDeviceReportsError()
    {
        var (meter, channel) = await ConnectAsync(null, "-200,\"Execution error\"");
        await using var _ = meter;

        Assert.False(await meter.SetResolutionAsync(4));
        Assert.Equal(new[] { "PRESsure:RESolution 4", "SYSTem:ERRor?" }, channel.Commands);
    }

    [Fact]
    public async Task Commands_WhenDisconnected_DoNotThrowAndReturnNull()
    {
        var channel = new ScriptedChannel();
        await using var meter = new Const218APressureMeter(channel);
        IConst218ACommunicator communicator = meter;

        Assert.Null(await communicator.ReadIdentityAsync());
        Assert.Null(await communicator.ReadDateAsync());
        Assert.Null(await communicator.ReadPressureModuleVersionAsync());
        Assert.Null(await communicator.ReadPressureDetailedAsync());
        Assert.False(await communicator.SetResolutionAsync(4));
        Assert.Empty(channel.Commands);
    }

    [Fact]
    public void TryResolvePressureUnit_MapsIdsAndNamesFromManual()
    {
        Assert.True(Const218APressureMeter.TryResolvePressureUnit("1133", out int kpaId, out PressureUnit? kpa));
        Assert.Equal(1133, kpaId);
        Assert.Equal(PressureUnit.KPa, kpa);

        Assert.True(Const218APressureMeter.TryResolvePressureUnit("inH2O@4°C", out int inH2oId, out PressureUnit? inH2o));
        Assert.Equal(1147, inH2oId);
        Assert.Equal(PressureUnit.InH2O, inH2o);

        Assert.True(Const218APressureMeter.TryResolvePressureUnit("kgf/cm2", out int kgfId, out PressureUnit? kgf));
        Assert.Equal(1145, kgfId);
        Assert.Equal(PressureUnit.KgfCm2, kgf);

        Assert.True(Const218APressureMeter.TryResolvePressureUnit("mmHg@0°C", out int mmhgId, out PressureUnit? mmhg));
        Assert.Equal(1158, mmhgId);
        Assert.Equal(PressureUnit.MmHg, mmhg);

        Assert.False(Const218APressureMeter.TryResolvePressureUnit("bogus", out _, out _));
    }

    /// <summary>记录发送指令并按队列吐出应答的假串口通道。</summary>
    private sealed class ScriptedChannel : ISerialChannel
    {
        private readonly Queue<string?> _responses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public List<string> Commands { get; } = new();

        public event Action<string>? RawFrameLogged;

        public ScriptedChannel Enqueue(params string?[] responses)
        {
            foreach (string? response in responses) _responses.Enqueue(response);
            return this;
        }

        public Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
        {
            PortName = portName;
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            IsOpen = false;
            return Task.CompletedTask;
        }

        public Task<byte[]?> SendAndReceiveBytesAsync(
            byte[] request, int expectedMinBytes, int initialDelayMs = 40, int timeoutMs = 600,
            CancellationToken ct = default, Func<byte[], int, int>? frameLengthResolver = null)
            => Task.FromResult<byte[]?>(null);

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Commands.Add(command);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {command}");
            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
