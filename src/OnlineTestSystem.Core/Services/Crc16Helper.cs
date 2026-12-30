namespace OnlineTestSystem.Core.Services;

public static class Crc16Helper
{
    public static (byte Lo, byte Hi) ComputeModbusCrc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
            {
                bool lsb = (crc & 0x0001) != 0;
                crc >>= 1;
                if (lsb)
                {
                    crc ^= 0xA001;
                }
            }
        }
        return ((byte)(crc & 0xFF), (byte)((crc >> 8) & 0xFF));
    }

    public static byte[] AppendModbusCrc(ReadOnlySpan<byte> frameWithoutCrc)
    {
        var result = new byte[frameWithoutCrc.Length + 2];
        frameWithoutCrc.CopyTo(result);
        var (lo, hi) = ComputeModbusCrc(frameWithoutCrc);
        result[^2] = lo;
        result[^1] = hi;
        return result;
    }

    public static bool VerifyModbusCrc(ReadOnlySpan<byte> fullFrame)
    {
        if (fullFrame.Length < 4) return false;
        var (lo, hi) = ComputeModbusCrc(fullFrame[..^2]);
        return fullFrame[^2] == lo && fullFrame[^1] == hi;
    }

    /// <summary>
    /// 按 Modbus RTU 读响应自描述的字节数推导整帧长度：
    /// 地址(1) + 功能码(1) + 字节数(1) + 数据(N) + CRC(2) = N + 5。
    /// 不再把帧长写死：设备实际返回的寄存器数量可能与读指令请求的不一致
    /// （VB6 注释里毕达斯就自相矛盾：读 5 个寄存器应返回 15 字节，注释却写 17 字节），
    /// 写死帧长会导致 CRC 必然校验失败、永久读不到值。
    /// </summary>
    /// <summary>
    /// 只按响应头（地址 + 功能码 + 字节数）推算整帧长度，**不要求帧已经收全**。
    ///
    /// 供串口的两段式读取使用：先等 3 字节读头、推算出真实帧长，再等余下字节。
    /// 写死「等够 N 字节就取走」在设备实际返回更多字节时会把一帧截成两截，
    /// 而且截断后的 CRC 必然失败，表现为「这台设备偶尔读不到值」。
    /// </summary>
    /// <param name="header">至少 3 字节的响应头（多传无妨，只读前 3 字节）</param>
    /// <param name="minDataBytes">解析所需的最少数据字节数</param>
    /// <param name="frameLength">推导出的整帧长度（地址+功能码+字节数+数据+CRC）</param>
    /// <param name="expectedSlaveAddress">期望的从站地址；null 表示不校验</param>
    /// <param name="functionCode">期望的读功能码：默认 0x03 读保持寄存器，直流电源等设备用 0x04 读输入寄存器</param>
    public static bool TryPeekReadResponseLength(
        ReadOnlySpan<byte> header,
        int minDataBytes,
        out int frameLength,
        byte? expectedSlaveAddress = null,
        byte functionCode = 0x03)
    {
        frameLength = 0;
        if (header.Length < 3) return false;         // 连响应头都不完整
        if (header[1] != functionCode) return false; // 功能码不符（异常响应 0x8x 也在此被拒）
        if (expectedSlaveAddress.HasValue && header[0] != expectedSlaveAddress.Value) return false;

        int dataBytes = header[2];
        if (dataBytes < minDataBytes) return false;

        frameLength = 3 + dataBytes + 2;
        return true;
    }

    /// <param name="resp">收到的原始字节（可能含尾部多余字节）</param>
    /// <param name="minDataBytes">解析所需的最少数据字节数</param>
    /// <param name="frameLength">推导出的整帧长度</param>
    /// <param name="expectedSlaveAddress">
    /// 期望的从站地址；传 null 跳过校验。
    /// 同一工艺段里如果以后把多个从站并到一条 485 总线上，只有功能码校验会把别的从站帧当自己的解析。
    /// </param>
    public static bool TryGetReadResponseFrameLength(
        ReadOnlySpan<byte> resp,
        int minDataBytes,
        out int frameLength,
        byte? expectedSlaveAddress = null,
        byte functionCode = 0x03)
    {
        // 帧长推导与「只有一个响应头」的场合共用同一份判断，避免两处对同一协议写出不同理解
        if (!TryPeekReadResponseLength(resp, minDataBytes, out frameLength, expectedSlaveAddress, functionCode))
            return false;

        return resp.Length >= frameLength;           // 帧被截断
    }

    public static byte[] HexToBytes(string hex)
    {
        var clean = hex.Replace(" ", string.Empty).Trim();
        if (clean.Length % 2 != 0)
            throw new ArgumentException("Hex string length must be even.", nameof(hex));

        var bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
        }
        return bytes;
    }

    public static string BytesToHex(ReadOnlySpan<byte> bytes)
        => string.Join(" ", bytes.ToArray().Select(b => b.ToString("X2")));

    /// <summary>
    /// 对应 VB6 modZWD415.bas 中的 Big-Endian 4 字节 IEEE-754 单精度浮点解析。
    /// </summary>
    public static float ParseBigEndianFloat(ReadOnlySpan<byte> fourBytes)
    {
        if (fourBytes.Length < 4)
            throw new ArgumentException("Need 4 bytes for IEEE-754 single float.", nameof(fourBytes));
        Span<byte> le = stackalloc byte[4];
        le[0] = fourBytes[3];
        le[1] = fourBytes[2];
        le[2] = fourBytes[1];
        le[3] = fourBytes[0];
        return BitConverter.ToSingle(le);
    }
}
