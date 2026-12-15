using ModStudio.Core.Protocol;

namespace ModStudio.Core.Rtu;

/// <summary>ADU Modbus RTU: endereço do escravo + PDU + CRC (low byte primeiro).</summary>
public sealed class RtuFrame
{
    /// <summary>Menor frame possível: endereço + função + CRC.</summary>
    public const int MinLength = 4;
    public const int MaxLength = 256;
    public const byte BroadcastAddress = 0;

    public byte      Address     { get; }
    public ModbusPdu Pdu         { get; }
    public ushort    ReceivedCrc { get; }
    public ushort    ComputedCrc { get; }
    public bool      CrcValid    => ReceivedCrc == ComputedCrc;
    public bool      IsBroadcast => Address == BroadcastAddress;
    public byte[]    Raw         { get; }

    private RtuFrame(byte[] raw)
    {
        Raw         = raw;
        Address     = raw[0];
        Pdu         = new ModbusPdu(raw.AsSpan(1, raw.Length - 3));
        ReceivedCrc = Crc16.Read(raw);
        ComputedCrc = Crc16.Compute(raw.AsSpan(0, raw.Length - 2));
    }

    /// <summary>Interpreta bytes recebidos; o CRC errado não impede a leitura (veja <see cref="CrcValid"/>).</summary>
    public static bool TryParse(ReadOnlySpan<byte> raw, out RtuFrame? frame)
    {
        frame = raw.Length is >= MinLength and <= MaxLength ? new RtuFrame(raw.ToArray()) : null;
        return frame is not null;
    }

    public static RtuFrame Parse(ReadOnlySpan<byte> raw) =>
        TryParse(raw, out var f) ? f! : throw new FormatException($"Frame RTU com {raw.Length} bytes (mínimo {MinLength}, máximo {MaxLength}).");

    /// <summary>Monta o frame para a linha: endereço + PDU + CRC.</summary>
    public static byte[] Encode(byte address, ModbusPdu pdu)
    {
        var raw = new byte[pdu.Length + 3];
        raw[0] = address;
        pdu.Span.CopyTo(raw.AsSpan(1));
        ushort crc = Crc16.Compute(raw.AsSpan(0, raw.Length - 2));
        raw[^2] = (byte)crc;
        raw[^1] = (byte)(crc >> 8);
        return raw;
    }

    public override string ToString() => Hex.Format(Raw);
}
