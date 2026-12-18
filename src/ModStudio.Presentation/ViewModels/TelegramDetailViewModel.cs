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
        Title = UiLanguage.F(Strings.Det_Title, row.Seq);
        Status = row.Status;
        Kind = row.Kind;
        Subtitle = $"{(a.Direction == PduDirection.Request ? Strings.Det_Request : a.Direction == PduDirection.Response ? Strings.Det_Response : Strings.Det_UnknownDir)} · Slave (Data Server) {row.Unit} · {row.Function}";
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
                ? i == 0 ? (ByteRole.Unit, Strings.Det_SlaveAddress)
                : i == 1 ? (ByteRole.Function, Strings.Det_FunctionCode)
                : i >= raw.Length - 2 && raw.Length >= 4 ? (ByteRole.Crc, Strings.Det_CrcLowFirst)
                : exception && i == 2 ? (ByteRole.Error, Strings.Det_ExceptionCode)
                : (ByteRole.Data, Strings.Det_Data)
                : i < 2 ? (ByteRole.Header, "Transaction ID")
                : i < 4 ? (ByteRole.Header, "Protocol ID (0)")
                : i < 6 ? (ByteRole.Header, "Length")
                : i == 6 ? (ByteRole.Unit, "Unit ID")
                : i == 7 ? (ByteRole.Function, Strings.Det_FunctionCode)
                : exception && i == 8 ? (ByteRole.Error, Strings.Det_ExceptionCode)
                : (ByteRole.Data, Strings.Det_Data);
            cells.Add(new ByteCell(raw[i].ToString("X2", CultureInfo.InvariantCulture), role, UiLanguage.F(Strings.Det_Byte, i, tip)));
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
            new(Strings.Det_Channel, row.Channel),
            new(Strings.Det_Source, t.Source switch
            {
                TelegramSource.Captured => Strings.Src_Captured,
                TelegramSource.MasterTx => Strings.Src_MasterTx,
                TelegramSource.MasterRx => Strings.Src_MasterRx,
                TelegramSource.SlaveRx  => Strings.Src_SlaveRx,
                TelegramSource.SlaveTx  => Strings.Src_SlaveTx,
                _ => t.Source.ToString(),
            }),
        };
        if (t.TransactionId is { } tid) f.Add(new("Transaction ID", $"{tid} (0x{tid:X4})"));

        if (i is not null)
        {
            var table = TelegramRowViewModel.TableOf(i.Function);
            string Addr(ushort ad) => table is { } tb ? $"{AddressFormat.Format(tb, ad, n)} (0x{ad:X4})" : $"{ad} (0x{ad:X4})";
            f.Add(new(Strings.Det_Function, TelegramRowViewModel.FunctionText(i)));
            if (i.IsException && i.Exception is { } ex) f.Add(new(Strings.Det_ExceptionCode, ExceptionCodeInfo.Describe((byte)ex), true));
            if (i.Address is { } ad) f.Add(new(Strings.Det_StartAddress, Addr(ad)));
            if (i.Quantity is { } q) f.Add(new(Strings.Det_Quantity, q.ToString(CultureInfo.InvariantCulture)));
            if (i.WriteAddress is { } wa) f.Add(new(Strings.Det_WriteAddress, Addr(wa)));
            if (i.WriteQuantity is { } wq) f.Add(new(Strings.Det_WriteQuantity, wq.ToString(CultureInfo.InvariantCulture)));
            if (i.ByteCount is { } bc) f.Add(new("Byte count", bc.ToString(CultureInfo.InvariantCulture)));
            if (i.SubFunction is { } sf) f.Add(new(Strings.Det_SubFunction, $"{sf} (0x{sf:X4})"));
            if (i.Registers is { Length: > 0 } regs)
                f.Add(new(UiLanguage.F(Strings.Det_Values, regs.Length), string.Join(", ", regs.Take(24).Select(r => r.ToString(CultureInfo.InvariantCulture))) + (regs.Length > 24 ? " …" : "")));
            if (i.Bits is { Length: > 0 } bits)
                f.Add(new($"Bits ({bits.Length})", string.Concat(bits.Take(64).Select(b => b ? '1' : '0')) + (bits.Length > 64 ? " …" : "")));
        }

        if (t.Transport == TransportKind.Rtu && t.Raw.Length >= 4)
        {
            ushort got = Crc16.Read(t.Raw), calc = Crc16.Compute(t.Raw.AsSpan(0, t.Raw.Length - 2));
            f.Add(got == calc
                ? new("CRC", UiLanguage.F(Strings.Det_CrcValid, got))
                : new("CRC", UiLanguage.F(Strings.Det_CrcBad, got, calc), true));
        }

        if (row.Transaction is { } tr)
        {
            f.Add(new(Strings.Det_Transaction, $"#{tr.Id}"));
            if (tr.ResponseTime is { } rt) f.Add(new(Strings.Det_ResponseTime, $"{rt.TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        }
        if (t.EndTimestamp is { } end) f.Add(new(Strings.Det_BusDuration, $"{(end - t.Timestamp).TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        if (t.GapBefore is { } gap) f.Add(new(Strings.Det_SilenceBefore, $"{gap.TotalMilliseconds.ToString("0.0", PtBr)} ms"));
        f.Add(new(Strings.Det_Size, $"{t.Raw.Length} bytes"));
        f.Add(new(Strings.Det_Time, t.Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss.ffffff", CultureInfo.InvariantCulture)));

        foreach (var e in a.Errors.Distinct()) f.Add(new(Strings.Det_Problem, e, true));
        return f;
    }
}
