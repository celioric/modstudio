using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Tcp;

namespace ModStudio.Core.Capture;

public enum TransportKind { Rtu, Tcp }

/// <summary>De onde veio o telegrama. As etapas 2 e 3 alimentam o mesmo analisador.</summary>
public enum TelegramSource
{
    /// <summary>Captura passiva do barramento/rede.</summary>
    Captured,
    /// <summary>Enviado pelo modo mestre desta ferramenta.</summary>
    MasterTx,
    /// <summary>Recebido pelo modo mestre.</summary>
    MasterRx,
    /// <summary>Recebido pelo modo escravo.</summary>
    SlaveRx,
    /// <summary>Enviado pelo modo escravo.</summary>
    SlaveTx,
    /// <summary>Produzido pelo gerador de frames.</summary>
    Generated,
}

/// <summary>
/// Um telegrama (ADU) com horário: a unidade que o analisador, o SQLite e a exportação
/// manipulam. Guarda os bytes crus sempre, mesmo quando não deu para decodificar.
/// </summary>
public sealed record Telegram
{
    public long           Sequence  { get; init; }
    /// <summary>Horário do primeiro byte (UTC).</summary>
    public required DateTime Timestamp { get; init; }
    /// <summary>Horário do último byte (UTC), quando conhecido.</summary>
    public DateTime?      EndTimestamp { get; init; }
    public required TransportKind  Transport { get; init; }
    public required TelegramSource Source    { get; init; }
    /// <summary>ADU completo como trafegou (RTU com CRC; TCP com MBAP).</summary>
    public required byte[] Raw { get; init; }

    /// <summary>Sentido, quando conhecido (mestre/escravo sabem; a captura deduz).</summary>
    public PduDirection?  Direction { get; init; }
    /// <summary>Endereço RTU ou Unit ID TCP; nulo se o frame é curto demais.</summary>
    public byte?          UnitId    { get; init; }
    public ushort?        TransactionId { get; init; }
    public ModbusPdu?     Pdu       { get; init; }
    /// <summary>RTU: CRC confere? TCP: sempre nulo.</summary>
    public bool?          CrcValid  { get; init; }
    /// <summary>Origem/destino legível: "COM3", "192.168.0.10:502 → 192.168.0.5:50122".</summary>
    public string?        Endpoint  { get; init; }
    /// <summary>
    /// Canal onde pedido e resposta se encontram: a porta COM no RTU, a conexão TCP
    /// (nos dois sentidos) no TCP. O analisador só casa pedido com resposta do mesmo canal.
    /// Se nulo, usa <see cref="Endpoint"/>.
    /// </summary>
    public string?        Channel   { get; init; }
    /// <summary>Silêncio antes deste frame (RTU).</summary>
    public TimeSpan?      GapBefore { get; init; }
    /// <summary>Erros de enquadramento (CRC, MBAP, tempos). Erros de conteúdo do PDU vêm de <see cref="Decode"/>.</summary>
    public IReadOnlyList<string> FrameErrors { get; init; } = [];

    public bool HasFrameErrors => FrameErrors.Count > 0;

    /// <summary>Decodifica o PDU. Sem sentido conhecido, trata como pedido se <paramref name="assume"/> não for dado.</summary>
    public PduInfo? Decode(ModbusPdu? request = null, PduDirection? assume = null) =>
        Pdu is null ? null : PduDecoder.Decode(Pdu, Direction ?? assume ?? PduDirection.Request, request);

    public override string ToString() =>
        $"{Timestamp:HH:mm:ss.ffffff} {Transport} {Source} {Direction?.ToString() ?? "?"} {Hex.Format(Raw)}";

    // ── Fábricas ─────────────────────────────────────────────────────────────

    public static Telegram FromRtu(RtuRawFrame f, TelegramSource source, PduDirection? direction = null,
                                   string? endpoint = null, long sequence = 0)
    {
        var frame = f.Frame;
        return new Telegram
        {
            Sequence = sequence, Timestamp = f.Start, EndTimestamp = f.End,
            Transport = TransportKind.Rtu, Source = source, Raw = f.Bytes,
            Direction = direction ?? f.DirectionHint, UnitId = frame?.Address, Pdu = frame?.Pdu,
            CrcValid = frame?.CrcValid ?? false, Endpoint = endpoint, GapBefore = f.GapBefore,
            FrameErrors = f.Errors,
        };
    }

    public static Telegram FromRtuBytes(byte[] raw, DateTime timestamp, TelegramSource source, PduDirection? direction,
                                        string? endpoint = null, long sequence = 0, DateTime? end = null)
    {
        RtuFrame.TryParse(raw, out var frame);
        var errors = new List<string>();
        if (frame is null) errors.Add($"Frame RTU com {raw.Length} byte(s) (mínimo {RtuFrame.MinLength}).");
        else if (!frame.CrcValid) errors.Add($"CRC inválido: recebido 0x{frame.ReceivedCrc:X4}, calculado 0x{frame.ComputedCrc:X4}.");
        return new Telegram
        {
            Sequence = sequence, Timestamp = timestamp, EndTimestamp = end,
            Transport = TransportKind.Rtu, Source = source, Raw = raw, Direction = direction,
            UnitId = frame?.Address, Pdu = frame?.Pdu, CrcValid = frame?.CrcValid ?? false,
            Endpoint = endpoint, FrameErrors = errors,
        };
    }

    public static Telegram FromTcp(TcpStreamItem item, TelegramSource source, PduDirection? direction,
                                   string? endpoint = null, long sequence = 0) => new()
    {
        Sequence = sequence, Timestamp = item.Timestamp, EndTimestamp = item.CompletedAt,
        Transport = TransportKind.Tcp, Source = source, Raw = item.Bytes, Direction = direction,
        UnitId = item.Frame?.UnitId, TransactionId = item.Frame?.TransactionId, Pdu = item.Frame?.Pdu,
        Endpoint = endpoint, FrameErrors = item.Error is null ? [] : [item.Error],
    };

    public static Telegram FromTcpBytes(byte[] raw, DateTime timestamp, TelegramSource source, PduDirection? direction,
                                        string? endpoint = null, long sequence = 0)
    {
        TcpFrame.TryParse(raw, out var frame, out var error);
        return new Telegram
        {
            Sequence = sequence, Timestamp = timestamp, Transport = TransportKind.Tcp, Source = source,
            Raw = raw, Direction = direction, UnitId = frame?.UnitId, TransactionId = frame?.TransactionId,
            Pdu = frame?.Pdu, Endpoint = endpoint, FrameErrors = error is null ? [] : [error],
        };
    }
}
