using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Analysis;

/// <summary>Filtro da lista de telegramas. Campos nulos não filtram.</summary>
public sealed record TelegramFilter
{
    public IReadOnlySet<byte>?         UnitIds    { get; init; }
    public IReadOnlySet<FunctionCode>? Functions  { get; init; }
    public PduDirection?               Direction  { get; init; }
    public TransportKind?              Transport  { get; init; }
    public string?                     Channel    { get; init; }
    public DateTime?                   From       { get; init; }
    public DateTime?                   To         { get; init; }
    /// <summary>Só telegramas com erro (CRC, formato, par incoerente, timeout no pedido).</summary>
    public bool                        OnlyErrors     { get; init; }
    public bool                        OnlyExceptions { get; init; }
    /// <summary>Endereço que precisa estar dentro da faixa lida/escrita.</summary>
    public ushort?                     Address    { get; init; }
    /// <summary>Sequência de bytes em hex ("00 6B") que precisa aparecer no frame.</summary>
    public string?                     HexContains { get; init; }

    public static TelegramFilter None { get; } = new();

    public bool Matches(AnalyzedTelegram a)
    {
        var t = a.Telegram;
        if (UnitIds is not null && (t.UnitId is not byte u || !UnitIds.Contains(u))) return false;
        if (Functions is not null && (t.Pdu is null || !Functions.Contains(t.Pdu.Function))) return false;
        if (Direction is not null && a.Direction != Direction) return false;
        if (Transport is not null && t.Transport != Transport) return false;
        if (Channel is not null && (t.Channel ?? t.Endpoint) != Channel) return false;
        if (From is not null && t.Timestamp < From) return false;
        if (To is not null && t.Timestamp > To) return false;
        if (OnlyExceptions && !a.IsException) return false;
        if (OnlyErrors && !a.HasErrors && a.Transaction?.Status is not (TransactionStatus.Timeout or TransactionStatus.CrcError or TransactionStatus.Invalid or TransactionStatus.Unsolicited)) return false;
        if (Address is ushort addr)
        {
            var info = a.Transaction?.RequestInfo ?? a.Info;
            if (info?.Address is not ushort start) return false;
            int qty = info.Quantity ?? 1;
            bool inRead  = addr >= start && addr < start + qty;
            bool inWrite = info.WriteAddress is ushort ws && addr >= ws && addr < ws + (info.WriteQuantity ?? 1);
            if (!inRead && !inWrite) return false;
        }
        if (HexContains is not null)
        {
            byte[] needle;
            try { needle = Hex.Parse(HexContains); } catch (FormatException) { return false; }
            if (needle.Length > 0 && t.Raw.AsSpan().IndexOf(needle) < 0) return false;
        }
        return true;
    }
}
