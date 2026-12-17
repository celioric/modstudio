using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Papel de cada byte no quadro, para colorir o hex.</summary>
public enum ByteRole { Header, Unit, Function, Data, Crc, Error }

public sealed record ByteCell(string Hex, ByteRole Role, string Tip);
public sealed record DetailField(string Name, string Value, bool IsError = false);

/// <summary>Painel de detalhe do telegrama selecionado: hex anotado e campos decodificados.</summary>
public sealed class TelegramDetailViewModel
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal

    public TelegramDetailViewModel(TelegramRowViewModel row, AddressNotation notation)
    {
        var a = row.Analyzed;
        var t = a.Telegram;
        Title = $"Telegrama #{row.Seq}";
        Status = row.Status;
        Kind = row.Kind;
        Subtitle = $"{(a.Direction == PduDirection.Request ? "Pedido" : a.Direction == PduDirection.Response ? "Resposta" : "Direção desconhecida")} · Slave (Data Server) {row.Unit} · {row.Function}";
        Bytes = BuildBytes(t, a.Info);
        Fields = BuildFields(row, notation);
    }

    public string Title { get; }
    public string Subtitle { get; }
    public string Status { get; }
    public StatusKind Kind { get; }
    public IReadOnlyList<ByteCell> Bytes { get; }
    public IReadOnlyList<DetailField> Fields { get; }

    internal static IReadOnlyList<ByteCell> BuildBytes(Telegram t, PduInfo? info)
    {
        var raw = t.Raw;
        var cells = new List<ByteCell>(raw.Length);
        bool exception = info?.IsException == true;
        for (int i = 0; i < raw.Length; i++)
        {
            (ByteRole role, string tip) = t.Transport == TransportKind.Rtu
                ? i == 0 ? (ByteRole.Unit, "Endereço do Slave (Data Server)")
                : i == 1 ? (ByteRole.Function, "Código de função")
                : i >= raw.Length - 2 && raw.Length >= 4 ? (ByteRole.Crc, "CRC-16 (byte baixo primeiro)")
                : exception && i == 2 ? (ByteRole.Error, "Código de exceção")
                : (ByteRole.Data, "Dados")
                : i < 2 ? (ByteRole.Header, "Transaction ID")
                : i < 4 ? (ByteRole.Header, "Protocol ID (0)")
                : i < 6 ? (ByteRole.Header, "Length")
                : i == 6 ? (ByteRole.Unit, "Unit ID")
                : i == 7 ? (ByteRole.Function, "Código de função")
                : exception && i == 8 ? (ByteRole.Error, "Código de exceção")
                : (ByteRole.Data, "Dados");
            cells.Add(new ByteCell(raw[i].ToString("X2", CultureInfo.InvariantCulture), role, $"Byte {i}: {tip}"));
        }
        return cells;
    }

    private static IReadOnlyList<DetailField> BuildFields(TelegramRowViewModel row, AddressNotation n)
    {
        var a = row.Analyzed;
        var t = a.Telegram;
        var i = a.Info;
        var f = new List<DetailField>
        {
            new("Canal", row.Channel),
            new("Origem", t.Source switch
            {
                TelegramSource.Captured => "Captura passiva",
                TelegramSource.MasterTx => "Enviado pelo Master (Data Client)",
                TelegramSource.MasterRx => "Recebido pelo Master (Data Client)",
                TelegramSource.SlaveRx  => "Recebido pelo Slave (Data Server)",
                TelegramSource.SlaveTx  => "Enviado pelo Slave (Data Server)",
                _ => t.Source.ToString(),
            }),
        };
        if (t.TransactionId is { } tid) f.Add(new("Transaction ID", $"{tid} (0x{tid:X4})"));

        if (i is not null)
        {
            var table = TelegramRowViewModel.TableOf(i.Function);
            string Addr(ushort ad) => table is { } tb ? $"{AddressFormat.Format(tb, ad, n)} (0x{ad:X4})" : $"{ad} (0x{ad:X4})";
            f.Add(new("Função", TelegramRowViewModel.FunctionText(i)));
            if (i.IsException && i.Exception is { } ex) f.Add(new("Código de exceção", ExceptionCodeInfo.Describe((byte)ex), true));
            if (i.Address is { } ad) f.Add(new("Endereço inicial", Addr(ad)));
            if (i.Quantity is { } q) f.Add(new("Quantidade", q.ToString(CultureInfo.InvariantCulture)));
            if (i.WriteAddress is { } wa) f.Add(new("Endereço de escrita", Addr(wa)));
            if (i.WriteQuantity is { } wq) f.Add(new("Quantidade escrita", wq.ToString(CultureInfo.InvariantCulture)));
            if (i.ByteCount is { } bc) f.Add(new("Byte count", bc.ToString(CultureInfo.InvariantCulture)));
            if (i.SubFunction is { } sf) f.Add(new("Subfunção", $"{sf} (0x{sf:X4})"));
            if (i.Registers is { Length: > 0 } regs)
                f.Add(new($"Valores ({regs.Length})", string.Join(", ", regs.Take(24).Select(r => r.ToString(CultureInfo.InvariantCulture))) + (regs.Length > 24 ? " …" : "")));
            if (i.Bits is { Length: > 0 } bits)
                f.Add(new($"Bits ({bits.Length})", string.Concat(bits.Take(64).Select(b => b ? '1' : '0')) + (bits.Length > 64 ? " …" : "")));
        }

        if (t.Transport == TransportKind.Rtu && t.Raw.Length >= 4)
        {
            ushort got = Crc16.Read(t.Raw), calc = Crc16.Compute(t.Raw.AsSpan(0, t.Raw.Length - 2));
            f.Add(got == calc
                ? new("CRC", $"0x{got:X4} · válido")
                : new("CRC", $"recebido 0x{got:X4}, calculado 0x{calc:X4}", true));
        }

        if (row.Transaction is { } tr)
        {
            f.Add(new("Transação", $"#{tr.Id}"));
            if (tr.ResponseTime is { } rt) f.Add(new("Tempo de resposta", $"{rt.TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        }
        if (t.EndTimestamp is { } end) f.Add(new("Duração no barramento", $"{(end - t.Timestamp).TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        if (t.GapBefore is { } gap) f.Add(new("Silêncio antes", $"{gap.TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        f.Add(new("Tamanho", $"{t.Raw.Length} bytes"));
        f.Add(new("Horário", t.Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss.ffffff", CultureInfo.InvariantCulture)));

        foreach (var e in a.Errors.Distinct()) f.Add(new("Problema", e, true));
        return f;
    }
}
