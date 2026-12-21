namespace JiaoLongControl.Server.Core.Utils;

/// <summary>
/// Win32_Processor.CurrentVoltage 的解码。bit7 表示电压在高字节；旧实现直接取低字节，
/// 会把高字节电压读成 12V 以上。返回 0 表示不是有效读数。
/// </summary>
public static class CpuVoltageCodec
{
    public static double DecodeWmiCurrentVoltage(ushort raw)
    {
        if (raw == 0)
            return 0;
        if ((raw & 0x80) != 0)
            raw >>= 8;
        else
            raw &= 0x7F;
        return raw / 10.0;
    }
}
