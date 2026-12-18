using System.Buffers.Binary;

namespace ModStudio.Core.Data;

/// <summary>Tipo de dado para interpretar registradores no analisador e no mestre.</summary>
public enum RegisterDataType { UInt16, Int16, UInt32, Int32, Float32, UInt64, Int64, Float64, Hex16, Binary16 }

/// <summary>
/// Ordem dos bytes em valores de 32/64 bits. A letra A é o byte mais significativo.
/// ABCD = big-endian (padrão Modbus); CDAB = word swap (muito comum em CLPs);
/// BADC = byte swap; DCBA = little-endian.
/// </summary>
public enum WordOrder { ABCD, CDAB, BADC, DCBA }

/// <summary>Converte registradores em valores e vice-versa (como o "Display" do Modbus Poll).</summary>
public static class RegisterCodec
{
    public static int RegisterCount(RegisterDataType t) => t switch
    {
        RegisterDataType.UInt32 or RegisterDataType.Int32 or RegisterDataType.Float32 => 2,
        RegisterDataType.UInt64 or RegisterDataType.Int64 or RegisterDataType.Float64 => 4,
        _ => 1,
    };

    /// <summary>Bytes big-endian (ABCD...) dos registradores, já na ordem pedida.</summary>
    private static byte[] Arrange(ReadOnlySpan<ushort> regs, WordOrder order)
    {
        int n = regs.Length;
        var words = regs.ToArray();
        if (order is WordOrder.CDAB or WordOrder.DCBA) Array.Reverse(words);
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            ushort w = words[i];
            if (order is WordOrder.BADC or WordOrder.DCBA) w = BinaryPrimitives.ReverseEndianness(w);
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(i * 2), w);
        }
        return b;
    }

    private static ushort[] Disarrange(byte[] b, WordOrder order)
    {
        int n = b.Length / 2;
        var words = new ushort[n];
        for (int i = 0; i < n; i++)
        {
            ushort w = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i * 2));
            if (order is WordOrder.BADC or WordOrder.DCBA) w = BinaryPrimitives.ReverseEndianness(w);
            words[i] = w;
        }
        if (order is WordOrder.CDAB or WordOrder.DCBA) Array.Reverse(words);
        return words;
    }

    /// <summary>Lê um valor a partir de <paramref name="regs"/>[0..]. Retorna double (inteiros de 64 bits podem perder precisão).</summary>
    public static double Decode(ReadOnlySpan<ushort> regs, RegisterDataType type, WordOrder order = WordOrder.ABCD)
    {
        int count = RegisterCount(type);
        if (regs.Length < count) throw new ArgumentException(UiLanguage.F(Strings.Codec_NeedRegs, type, count), nameof(regs));
        var b = Arrange(regs[..count], order);
        return type switch
        {
            RegisterDataType.UInt16 or RegisterDataType.Hex16 or RegisterDataType.Binary16 => BinaryPrimitives.ReadUInt16BigEndian(b),
            RegisterDataType.Int16   => BinaryPrimitives.ReadInt16BigEndian(b),
            RegisterDataType.UInt32  => BinaryPrimitives.ReadUInt32BigEndian(b),
            RegisterDataType.Int32   => BinaryPrimitives.ReadInt32BigEndian(b),
            RegisterDataType.Float32 => BinaryPrimitives.ReadSingleBigEndian(b),
            RegisterDataType.UInt64  => BinaryPrimitives.ReadUInt64BigEndian(b),
            RegisterDataType.Int64   => BinaryPrimitives.ReadInt64BigEndian(b),
            RegisterDataType.Float64 => BinaryPrimitives.ReadDoubleBigEndian(b),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    /// <summary>Texto para exibição (hex e binário formatados, floats com até 7 dígitos).</summary>
    public static string Format(ReadOnlySpan<ushort> regs, RegisterDataType type, WordOrder order = WordOrder.ABCD)
    {
        double v = Decode(regs, type, order);
        return type switch
        {
            RegisterDataType.Hex16    => $"0x{(ushort)v:X4}",
            RegisterDataType.Binary16 => Convert.ToString((ushort)v, 2).PadLeft(16, '0').Insert(8, " "),
            RegisterDataType.Float32  => ((float)v).ToString("G7", System.Globalization.CultureInfo.InvariantCulture),
            RegisterDataType.Float64  => v.ToString("G15", System.Globalization.CultureInfo.InvariantCulture),
            RegisterDataType.UInt64   => Decode64U(regs, order).ToString(System.Globalization.CultureInfo.InvariantCulture),
            RegisterDataType.Int64    => ((long)Decode64U(regs, order)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => v.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    private static ulong Decode64U(ReadOnlySpan<ushort> regs, WordOrder order) =>
        BinaryPrimitives.ReadUInt64BigEndian(Arrange(regs[..4], order));

    /// <summary>Converte um valor em registradores para escrita.</summary>
    public static ushort[] Encode(double value, RegisterDataType type, WordOrder order = WordOrder.ABCD)
    {
        var b = new byte[RegisterCount(type) * 2];
        switch (type)
        {
            case RegisterDataType.UInt16: case RegisterDataType.Hex16: case RegisterDataType.Binary16:
                BinaryPrimitives.WriteUInt16BigEndian(b, checked((ushort)value)); break;
            case RegisterDataType.Int16:   BinaryPrimitives.WriteInt16BigEndian(b, checked((short)value)); break;
            case RegisterDataType.UInt32:  BinaryPrimitives.WriteUInt32BigEndian(b, checked((uint)value)); break;
            case RegisterDataType.Int32:   BinaryPrimitives.WriteInt32BigEndian(b, checked((int)value)); break;
            case RegisterDataType.Float32: BinaryPrimitives.WriteSingleBigEndian(b, (float)value); break;
            case RegisterDataType.UInt64:  BinaryPrimitives.WriteUInt64BigEndian(b, checked((ulong)value)); break;
            case RegisterDataType.Int64:   BinaryPrimitives.WriteInt64BigEndian(b, checked((long)value)); break;
            case RegisterDataType.Float64: BinaryPrimitives.WriteDoubleBigEndian(b, value); break;
        }
        return Disarrange(b, order);
    }
}
