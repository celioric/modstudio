using ModStudio.Core.Protocol;

namespace ModStudio.Core.Tcp;

/// <summary>ADU Modbus TCP: cabeçalho MBAP + PDU.</summary>
public sealed class TcpFrame
{
    public MbapHeader Header { get; }
    public ModbusPdu  Pdu    { get; }
    public byte[]     Raw    { get; }

    public ushort TransactionId => Header.TransactionId;
    public byte   UnitId        => Header.UnitId;

    private TcpFrame(MbapHeader header, byte[] raw)
    {
        Header = header;
        Raw    = raw;
        Pdu    = new ModbusPdu(raw.AsSpan(MbapHeader.Size));
    }

    public static byte[] Encode(ushort transactionId, byte unitId, ModbusPdu pdu)
    {
        var raw = new byte[MbapHeader.Size + pdu.Length];
        new MbapHeader(transactionId, 0, (ushort)(pdu.Length + 1), unitId).Write(raw);
        pdu.Span.CopyTo(raw.AsSpan(MbapHeader.Size));
        return raw;
    }

    /// <summary>Interpreta um ADU completo. Falha se o cabeçalho for inválido ou o tamanho não bater.</summary>
    public static bool TryParse(ReadOnlySpan<byte> raw, out TcpFrame? frame, out string? error)
    {
        frame = null;
        if (raw.Length < MbapHeader.Size + 1) { error = $"ADU TCP com {raw.Length} bytes (mínimo 8)."; return false; }
        var h = MbapHeader.Read(raw);
        error = h.Validate();
        if (error is not null) return false;
        if (raw.Length != h.FrameLength) { error = $"Length do MBAP indica {h.FrameLength} bytes, recebidos {raw.Length}."; return false; }
        frame = new TcpFrame(h, raw.ToArray());
        return true;
    }

    public static TcpFrame Parse(ReadOnlySpan<byte> raw) =>
        TryParse(raw, out var f, out var e) ? f! : throw new FormatException(e);

    public override string ToString() => Hex.Format(Raw);
}
