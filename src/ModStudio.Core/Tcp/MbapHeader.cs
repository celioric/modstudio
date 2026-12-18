using System.Buffers.Binary;

namespace ModStudio.Core.Tcp;

/// <summary>
/// Cabeçalho MBAP do Modbus TCP (7 bytes): Transaction ID, Protocol ID (sempre 0),
/// Length (bytes que seguem: Unit ID + PDU) e Unit ID.
/// </summary>
public readonly record struct MbapHeader(ushort TransactionId, ushort ProtocolId, ushort Length, byte UnitId)
{
    public const int Size = 7;
    /// <summary>Length mínimo: Unit ID + código de função.</summary>
    public const int MinLength = 2;
    /// <summary>Length máximo: Unit ID + PDU de 253 bytes.</summary>
    public const int MaxLength = 254;

    public int PduLength => Length - 1;
    public int FrameLength => 6 + Length;

    public static MbapHeader Read(ReadOnlySpan<byte> s) => new(
        BinaryPrimitives.ReadUInt16BigEndian(s),
        BinaryPrimitives.ReadUInt16BigEndian(s[2..]),
        BinaryPrimitives.ReadUInt16BigEndian(s[4..]),
        s[6]);

    public void Write(Span<byte> s)
    {
        BinaryPrimitives.WriteUInt16BigEndian(s, TransactionId);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], ProtocolId);
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], Length);
        s[6] = UnitId;
    }

    /// <summary>Erro de cabeçalho que impede seguir o fluxo, ou nulo se o cabeçalho é aceitável.</summary>
    public string? Validate()
    {
        if (ProtocolId != 0) return UiLanguage.F(Strings.Mbap_ProtocolId, ProtocolId);
        if (Length < MinLength || Length > MaxLength) return UiLanguage.F(Strings.Mbap_Length, Length, MinLength, MaxLength);
        return null;
    }
}
