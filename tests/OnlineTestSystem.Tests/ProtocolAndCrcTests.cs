using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;

namespace OnlineTestSystem.Tests;

public class ProtocolAndCrcTests
{
    [Theory]
    [InlineData("01050010FF008DFF")]
    [InlineData("0105001100009DCF")]
    [InlineData("010F0010000455CD")]
    [InlineData("01031000000AC10D")]
    [InlineData("010300010005D409")]
    public void VerifyModbusCrc_MatchesVb6HardcodedFrames(string hexFrame)
    {
        var bytes = Crc16Helper.HexToBytes(hexFrame);
        Assert.True(Crc16Helper.VerifyModbusCrc(bytes));
    }

    [Fact]
    public void HhcR4I4DAllOffStatus_RequiresAllSixteenCoilsOff()
    {
        // FC01 读 16 路线圈回读：01 01 02 00 00 + CRC（Y1~Y16 全部释放）
        Assert.True(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("0101020000B9FC")));

        // 任一路仍闭合都不能确认安全：低字节 Y1、高字节 Y9
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("0101020100B86C")));
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("0101020001783C")));

        // CRC 错误 / 功能码错误 / 截断帧 / 旧 8 路单字节帧一律不认
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("0101020000B9FD")));
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("0102020000B9B8")));
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("01010200")));
        Assert.False(HhcR4I4DController.IsAllOffStatusResponse(Crc16Helper.HexToBytes("010101005188")));
    }

    [Fact]
    public void Zwd415ParseResponse_ParsesBigEndianFloats()
    {
        // 构造 25 字节返回帧（默认从站 2）：V=220.0, I=3.5, P=770.0, PF=50.0
        var payload = new byte[23];
        payload[0] = Zwd415ElectricMeter.DefaultSlaveAddress;
        payload[1] = 0x03;
        payload[2] = 0x14;
        WriteBigEndianFloat(payload.AsSpan(3, 4), 220.0f);
        WriteBigEndianFloat(payload.AsSpan(7, 4), 3.5f);
        WriteBigEndianFloat(payload.AsSpan(11, 4), 770.0f);
        WriteBigEndianFloat(payload.AsSpan(19, 4), 50.0f);

        var full = Crc16Helper.AppendModbusCrc(payload);
        var parsed = Zwd415ElectricMeter.ParseResponse(full);

        Assert.NotNull(parsed);
        Assert.Equal(220.0, parsed.Value.Voltage, 2);
        Assert.Equal(3.5, parsed.Value.Current, 2);
        Assert.Equal(770.0, parsed.Value.Power, 2);
        Assert.Equal(50.0, parsed.Value.Frequency, 0);
    }

    [Fact]
    public void Zwd415ParseResponse_SlaveAddressIsConfigurableAndDefaultsToTwo()
    {
        Assert.Equal((byte)0x02, Zwd415ElectricMeter.DefaultSlaveAddress);

        // 从站 1 的应答按默认（从站 2）不认，显式指定期望从站 1 才认
        var payload = new byte[23];
        payload[0] = 0x01;
        payload[1] = 0x03;
        payload[2] = 0x14;
        WriteBigEndianFloat(payload.AsSpan(3, 4), 220.0f);
        WriteBigEndianFloat(payload.AsSpan(7, 4), 3.5f);
        WriteBigEndianFloat(payload.AsSpan(11, 4), 770.0f);
        WriteBigEndianFloat(payload.AsSpan(19, 4), 50.0f);
        var full = Crc16Helper.AppendModbusCrc(payload);

        Assert.Null(Zwd415ElectricMeter.ParseResponse(full));
        Assert.NotNull(Zwd415ElectricMeter.ParseResponse(full, expectedSlaveAddress: 0x01));
    }

    [Fact]
    public void Const218AParsePressureResponse_ParsesCommaColonAndRejectsInvalid()
    {
        Assert.Equal(16.82, Const218APressureMeter.ParsePressureResponse("-16.820,KPA\r\n"));
        Assert.Equal(0.137, Const218APressureMeter.ParsePressureResponse("001:F:MRMD:-000.137:KPA\r\n"));
        Assert.Null(Const218APressureMeter.ParsePressureResponse("NaN,KPA"));
        Assert.Null(Const218APressureMeter.ParsePressureResponse(""));
    }

    [Theory]
    [InlineData("-16.820,KPA\r\n", PressureUnit.KPa)]
    [InlineData("001:F:MRMD:-000.137:INH2O\r\n", PressureUnit.InH2O)]
    [InlineData("1133\r\n", PressureUnit.KPa)]
    [InlineData("PRESsure:UNIT 1147\r\n", PressureUnit.InH2O)]
    public void Const218AParsePressureUnit_RecognizesInstrumentReply(
        string raw,
        PressureUnit expected)
    {
        Assert.True(Const218APressureMeter.TryParsePressureUnit(raw, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Const218AParsePressureUnit_RejectsUnitlessReply()
    {
        Assert.False(Const218APressureMeter.TryParsePressureUnit("-16.820", out _));
        Assert.False(Const218APressureMeter.TryParsePressureUnit("-113.3", out _));
        Assert.False(Const218APressureMeter.TryParsePressureUnit("1133", out _, allowNumericCode: false));
    }

    [Fact]
    public void Zwd415ParseResponse_RejectsNonFiniteFloats()
    {
        var payload = new byte[23];
        payload[0] = Zwd415ElectricMeter.DefaultSlaveAddress;
        payload[1] = 0x03;
        payload[2] = 0x14;
        WriteBigEndianFloat(payload.AsSpan(3, 4), float.NaN);
        WriteBigEndianFloat(payload.AsSpan(7, 4), 3.5f);
        WriteBigEndianFloat(payload.AsSpan(11, 4), 770.0f);
        WriteBigEndianFloat(payload.AsSpan(19, 4), 50.0f);

        var full = Crc16Helper.AppendModbusCrc(payload);
        Assert.Null(Zwd415ElectricMeter.ParseResponse(full));
    }

    [Fact]
    public void BdswlParseResponse_ParsesTempHumiPress()
    {
        // Temp=25.00C -> 4500 (0x1194), Humi=55.00% -> 5500 (0x157C), Press=101.30kPa -> 10130 (0x2792)
        var payload = new byte[13];
        payload[0] = 0x01;
        payload[1] = 0x03;
        payload[2] = 0x0A;
        payload[3] = 0x11; payload[4] = 0x94;
        payload[5] = 0x15; payload[6] = 0x7C;
        payload[11] = 0x27; payload[12] = 0x92;

        var full = Crc16Helper.AppendModbusCrc(payload);
        var env = BdswlTempHumiSensor.ParseResponse(full);

        Assert.NotNull(env);
        Assert.Equal(25.0, env.Value.Temperature, 2);
        Assert.Equal(55.0, env.Value.Humidity, 2);
        Assert.Equal(101.3, env.Value.AtmosphericPressure, 2);
    }

    [Fact]
    public void BdswlParseResponse_DoesNotReplaceImplausiblePressureWithAValidLookingValue()
    {
        var payload = new byte[13];
        payload[0] = 0x01;
        payload[1] = 0x03;
        payload[2] = 0x0A;
        payload[3] = 0x11;
        payload[4] = 0x94;
        payload[5] = 0x15;
        payload[6] = 0x7C;
        payload[11] = 0xFF;
        payload[12] = 0xFF;

        var env = BdswlTempHumiSensor.ParseResponse(Crc16Helper.AppendModbusCrc(payload));

        Assert.NotNull(env);
        Assert.True(env.Value.AtmosphericPressure > 107);
    }

    [Fact]
    public void BdswlParseResponse_AcceptsFrameLengthDerivedFromByteCount()
    {
        // 回归 P0-10：设备返回 12 个数据字节（整帧 17 字节），与 VB6 注释一致，
        // 但与读指令 010300010005 请求的 5 个寄存器（15 字节）不符。
        // 旧实现写死 15 字节 → 拿前 15 字节验 CRC 必然失败 → 温湿度永久读不到。
        var payload = new byte[15];              // 3 字节头 + 12 数据字节
        payload[0] = 0x01;
        payload[1] = 0x03;
        payload[2] = 0x0C;                      // 12 个数据字节
        payload[3] = 0x0F; payload[4] = 0xD2;   // 温度 raw 4050 → 20.50 ℃
        payload[5] = 0x17; payload[6] = 0x70;   // 湿度 raw 6000 → 60.00 %RH
        payload[11] = 0x27; payload[12] = 0x92; // 气压 raw 10130 → 101.30 kPa

        var full = Crc16Helper.AppendModbusCrc(payload);
        Assert.Equal(17, full.Length);

        var env = BdswlTempHumiSensor.ParseResponse(full);

        Assert.NotNull(env);
        Assert.Equal(20.5, env.Value.Temperature, 2);
        Assert.Equal(60.0, env.Value.Humidity, 2);
        Assert.Equal(101.3, env.Value.AtmosphericPressure, 2);
    }

    [Fact]
    public void ModbusReadResponse_RejectsTruncatedBadCrcAndWrongFunction()
    {
        var payload = new byte[15];
        payload[0] = 0x01;
        payload[1] = 0x03;
        payload[2] = 0x0C;
        var full = Crc16Helper.AppendModbusCrc(payload);

        // 帧被截断（不足推导出的 17 字节）
        var truncated = new byte[full.Length - 2];
        Array.Copy(full, truncated, truncated.Length);
        Assert.Null(BdswlTempHumiSensor.ParseResponse(truncated));

        // CRC 被破坏
        var badCrc = (byte[])full.Clone();
        badCrc[5] ^= 0xFF;
        Assert.Null(BdswlTempHumiSensor.ParseResponse(badCrc));

        // 功能码不是 0x03
        var wrongFunc = (byte[])full.Clone();
        wrongFunc[1] = 0x04;
        Assert.Null(BdswlTempHumiSensor.ParseResponse(wrongFunc));

        // 数据字节数不足以覆盖要解析的字段（需要至少 10 个）
        var tooShort = new byte[15];
        tooShort[0] = 0x01;
        tooShort[1] = 0x03;
        tooShort[2] = 0x04;
        Assert.Null(BdswlTempHumiSensor.ParseResponse(Crc16Helper.AppendModbusCrc(tooShort)));

        // 尾部多余字节不影响解析（按字节数推导帧长，只取前缀）
        var withTrailing = new byte[full.Length + 2];
        Array.Copy(full, withTrailing, full.Length);
        withTrailing[^2] = 0xAA;
        withTrailing[^1] = 0xBB;
        Assert.NotNull(BdswlTempHumiSensor.ParseResponse(withTrailing));
    }

    private static void WriteBigEndianFloat(Span<byte> dest, float val)
    {
        Span<byte> le = stackalloc byte[4];
        BitConverter.TryWriteBytes(le, val);
        dest[0] = le[3];
        dest[1] = le[2];
        dest[2] = le[1];
        dest[3] = le[0];
    }
}
