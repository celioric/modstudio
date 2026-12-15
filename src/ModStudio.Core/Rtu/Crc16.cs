namespace ModStudio.Core.Rtu;

/// <summary>CRC-16/MODBUS (polinômio 0xA001 refletido, valor inicial 0xFFFF), por tabela.</summary>
public static class Crc16
{
    private static readonly ushort[] Table = BuildTable();

    private static ushort[] BuildTable()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            ushort c = (ushort)i;
            for (int b = 0; b < 8; b++)
                c = (c & 1) != 0 ? (ushort)((c >> 1) ^ 0xA001) : (ushort)(c >> 1);
            t[i] = c;
        }
        return t;
    }

    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
            crc = (ushort)((crc >> 8) ^ Table[(crc ^ b) & 0xFF]);
        return crc;
    }

    /// <summary>Confere os 2 últimos bytes (CRC low byte primeiro, como vai na linha).</summary>
    public static bool Check(ReadOnlySpan<byte> frameWithCrc)
    {
        if (frameWithCrc.Length < 3) return false;
        int n = frameWithCrc.Length - 2;
        ushort crc = Compute(frameWithCrc[..n]);
        return frameWithCrc[n] == (byte)crc && frameWithCrc[n + 1] == (byte)(crc >> 8);
    }

    /// <summary>CRC lido do frame (low byte primeiro).</summary>
    public static ushort Read(ReadOnlySpan<byte> frameWithCrc) =>
        (ushort)(frameWithCrc[^2] | (frameWithCrc[^1] << 8));
}
