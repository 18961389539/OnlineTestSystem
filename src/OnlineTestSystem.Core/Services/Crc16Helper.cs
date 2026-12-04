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
    /// <param name="resp">收到的原始字节（可能含尾部多余字节）</param>
    /// <param name="minDataBytes">解析所需的最少数据字节数</param>
    /// <param name="frameLength">推导出的整帧长度</param>
    public static bool TryGetReadResponseFrameLength(ReadOnlySpan<byte> resp, int minDataBytes, out int frameLength)
    {
        frameLength = 0;
        if (resp.Length < 5) return false;      // 至少 地址+功能码+字节数+数据+CRC
        if (resp[1] != 0x03) return false;      // 只处理读保持寄存器响应

        int dataBytes = resp[2];
        if (dataBytes < minDataBytes) return false;

        int len = 3 + dataBytes + 2;
        if (resp.Length < len) return false;     // 帧被截断

        frameLength = len;
        return true;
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
