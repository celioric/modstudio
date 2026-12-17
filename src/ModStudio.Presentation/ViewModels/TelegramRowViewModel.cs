using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Cor do estado na lista (o XAML escolhe o pincel).</summary>
public enum StatusKind { Neutral, Ok, Warning, Error }

/// <summary>Uma linha da lista de telegramas.</summary>
public sealed class TelegramRowViewModel : ObservableObject
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal

    public TelegramRowViewModel(AnalyzedTelegram a, long seq, AddressNotation notation)
    {
        Analyzed = a;
        Seq = seq;
        var t = a.Telegram;
        Time = t.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        Channel = t.Channel ?? t.Endpoint ?? "";
        Direction = a.Direction switch { PduDirection.Request => "Req", PduDirection.Response => "Resp", _ => "?" };
        Unit = t.UnitId?.ToString(CultureInfo.InvariantCulture) ?? "—";
        Function = a.Info is { } i ? FunctionText(i) : t.Pdu is { } p ? $"{p.RawFunction:X2}" : "—";
        Address = AddressText(a, notation);
        HexText = Hex.Format(t.Raw);
        Refresh();
    }

    public AnalyzedTelegram Analyzed { get; }
    public Telegram Telegram => Analyzed.Telegram;
    public Transaction? Transaction => Analyzed.Transaction;

    public long   Seq { get; }
    public string Time { get; }
    public string Channel { get; }
    public string Direction { get; }
    public bool   IsRequest => Analyzed.Direction == PduDirection.Request;
    public string Unit { get; }
    public string Function { get; }
    public string Address { get; }
    public string HexText { get; }

    public string ResponseTime { get; private set; } = "";
    public string Status { get; private set; } = "";
    public StatusKind Kind { get; private set; }

    public bool IsError => Kind == StatusKind.Error;
    public bool IsExceptionResponse => Analyzed.IsException;
    public bool IsCrc => Telegram.CrcValid == false || Transaction?.Status == TransactionStatus.CrcError;
    public bool IsTimeout => Transaction?.Status == TransactionStatus.Timeout && IsRequest;

    /// <summary>Reavalia o estado (a transação de um pedido fecha depois: resposta ou timeout).</summary>
    public void Refresh()
    {
        var tr = Transaction;
        bool slow = tr?.Errors.Any(e => e.StartsWith("Resposta lenta", StringComparison.Ordinal)) == true;
        ResponseTime = !IsRequest && tr?.ResponseTime is TimeSpan rt ? $"{rt.TotalMilliseconds.ToString("0.#", PtBr)} ms" : "";

        (Status, Kind) = tr?.Status switch
        {
            _ when Telegram.HasFrameErrors && tr is null => ("Erro de quadro", StatusKind.Error),
            TransactionStatus.Pending   => ("Aguardando", StatusKind.Neutral),
            TransactionStatus.Ok        => slow ? ("Lenta", StatusKind.Warning) : ("OK", StatusKind.Ok),
            TransactionStatus.Exception => ("Exceção", StatusKind.Error),
            TransactionStatus.Timeout   => IsRequest ? ("Sem resposta", StatusKind.Error) : ("Atrasada", StatusKind.Warning),
            TransactionStatus.CrcError  => ("CRC inválido", StatusKind.Error),
            TransactionStatus.Invalid   => ("Inválida", StatusKind.Error),
            TransactionStatus.Broadcast => ("Broadcast", StatusKind.Neutral),
            null when Telegram.CrcValid == false => ("CRC inválido", StatusKind.Error),
            null                        => (Analyzed.HasErrors ? "Erro" : "—", Analyzed.HasErrors ? StatusKind.Error : StatusKind.Neutral),
            _                           => ("Sem pedido", StatusKind.Warning),
        };
        OnPropertyChanged(nameof(ResponseTime));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Kind));
    }

    internal static string FunctionText(PduInfo i) =>
        i.IsException ? $"{i.RawFunction:X2} Exceção ({FunctionCodeInfo.Describe((byte)(i.RawFunction & 0x7F))})" : FunctionCodeInfo.Describe(i.RawFunction);

    internal static DataTable? TableOf(FunctionCode f) => f switch
    {
        FunctionCode.ReadCoils or FunctionCode.WriteSingleCoil or FunctionCode.WriteMultipleCoils => DataTable.Coil,
        FunctionCode.ReadDiscreteInputs => DataTable.DiscreteInput,
        FunctionCode.ReadInputRegisters => DataTable.InputRegister,
        FunctionCode.ReadHoldingRegisters or FunctionCode.WriteSingleRegister or FunctionCode.WriteMultipleRegisters
            or FunctionCode.MaskWriteRegister or FunctionCode.ReadWriteMultipleRegisters => DataTable.HoldingRegister,
        _ => null,
    };

    private static string AddressText(AnalyzedTelegram a, AddressNotation n)
    {
        if (a.Info is not { } i) return a.Errors.FirstOrDefault() ?? "";
        if (i.IsException) return i.Exception is { } ex ? ExceptionCodeInfo.Describe((byte)ex) : "";
        var table = TableOf(i.Function);
        string F(ushort addr) => table is { } t ? AddressFormat.Format(t, addr, n) : addr.ToString(CultureInfo.InvariantCulture);

        if (a.Direction == PduDirection.Request)
        {
            if (i.Function == FunctionCode.WriteSingleRegister && i.Address is { } wa && i.Registers is [var v])
                return $"{F(wa)} = {v}";
            if (i.Function == FunctionCode.WriteSingleCoil && i.Address is { } ca && i.Bits is [var b])
                return $"{F(ca)} = {(b ? "ON" : "OFF")}";
            if (i.Address is { } ad) return i.Quantity is { } q ? $"{F(ad)} · {q}" : F(ad);
        }
        else
        {
            if (i.ByteCount is { } bc) return $"{bc} bytes";
            if (i.Address is { } ad) return i.Quantity is { } q ? $"{F(ad)} · {q}" : F(ad);
        }
        return i.Summary;
    }
}
