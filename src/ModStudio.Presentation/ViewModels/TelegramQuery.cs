using System.Globalization;
using ModStudio.Core.Protocol;

namespace ModStudio.Presentation.ViewModels;

public enum QuickFilter { All, Errors, Exceptions, Crc, Timeouts }

/// <summary>
/// Filtro digitado na análise: "escravo=3 fc=03 end=40001 canal=CLP" e texto livre
/// (procura no hex, no resumo e no canal). Os termos se somam (E).
/// </summary>
public sealed class TelegramQuery
{
    private readonly List<Func<TelegramRowViewModel, bool>> _terms = [];

    public string? Error { get; private set; }
    public bool IsEmpty => _terms.Count == 0;

    public static TelegramQuery Parse(string? text, Services.AddressNotation notation)
    {
        var q = new TelegramQuery();
        if (string.IsNullOrWhiteSpace(text)) return q;
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = token.IndexOfAny(['=', ':']);
            if (eq <= 0) { q.AddFree(token); continue; }
            string key = token[..eq].ToLowerInvariant(), val = token[(eq + 1)..];
            switch (key)
            {
                case "escravo" or "id" or "unit" or "slave":
                    var ids = ParseList(val, s => byte.TryParse(s, out var b) ? b : (byte?)null);
                    if (ids is null) { q.Error = UiLanguage.F(Strings.Query_BadSlave, val); break; }
                    q._terms.Add(r => r.Telegram.UnitId is { } u && ids.Contains(u));
                    break;
                case "fc" or "funcao" or "função" or "function" or "func" or "funcion" or "función":
                    var fcs = ParseList(val, ParseFc);
                    if (fcs is null) { q.Error = UiLanguage.F(Strings.Query_BadFunction, val); break; }
                    q._terms.Add(r => r.Analyzed.Info is { } i && fcs.Contains((byte)(i.RawFunction & 0x7F)));
                    break;
                case "end" or "endereco" or "endereço" or "addr" or "address" or "direccion" or "dirección":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int typed)) { q.Error = UiLanguage.F(Strings.Query_BadAddress, val); break; }
                    q._terms.Add(r => CoversAddress(r, typed, notation));
                    break;
                case "canal" or "device" or "ch" or "channel":
                    q._terms.Add(r => r.Channel.Contains(val, StringComparison.CurrentCultureIgnoreCase));
                    break;
                case "dir":
                    bool req = val.StartsWith("req", StringComparison.OrdinalIgnoreCase) || val.StartsWith("ped", StringComparison.OrdinalIgnoreCase);
                    q._terms.Add(r => r.IsRequest == req);
                    break;
                default:
                    q.AddFree(token);
                    break;
            }
        }
        return q;
    }

    public bool Matches(TelegramRowViewModel r)
    {
        foreach (var t in _terms) if (!t(r)) return false;
        return true;
    }

    public static bool Matches(TelegramRowViewModel r, QuickFilter f) => f switch
    {
        QuickFilter.Errors     => r.Kind is StatusKind.Error or StatusKind.Warning || r.Analyzed.HasErrors,
        QuickFilter.Exceptions => r.IsExceptionResponse || r.Transaction?.Status == Core.Analysis.TransactionStatus.Exception,
        QuickFilter.Crc        => r.IsCrc,
        QuickFilter.Timeouts   => r.IsTimeout,
        _ => true,
    };

    private void AddFree(string token)
    {
        string hex = token.Replace(" ", "", StringComparison.Ordinal);
        _terms.Add(r =>
            r.HexText.Replace(" ", "", StringComparison.Ordinal).Contains(hex, StringComparison.OrdinalIgnoreCase)
            || r.Channel.Contains(token, StringComparison.CurrentCultureIgnoreCase)
            || r.Function.Contains(token, StringComparison.CurrentCultureIgnoreCase)
            || r.Status.Contains(token, StringComparison.CurrentCultureIgnoreCase)
            || r.Address.Contains(token, StringComparison.CurrentCultureIgnoreCase));
    }

    private static bool CoversAddress(TelegramRowViewModel r, int typed, Services.AddressNotation n)
    {
        // A resposta de leitura não traz o endereço: usa o do pedido da transação.
        var info = r.Analyzed.Info?.Address is not null ? r.Analyzed.Info : r.Transaction?.RequestInfo;
        if (info?.Address is not { } start) return false;
        var table = TelegramRowViewModel.TableOf(info.Function);
        if (table is null || !Services.AddressFormat.TryParse(typed.ToString(CultureInfo.InvariantCulture), table.Value, n, out var addr)) return false;
        int count = info.Quantity ?? 1;
        if (info.WriteAddress is { } wa && addr >= wa && addr < wa + (info.WriteQuantity ?? 1)) return true;
        return addr >= start && addr < start + count;
    }

    private static byte? ParseFc(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        // "03", "16" (decimal, como o técnico fala) e "10" ambíguo: decimal.
        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static HashSet<T>? ParseList<T>(string val, Func<string, T?> parse) where T : struct
    {
        var set = new HashSet<T>();
        foreach (var p in val.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (parse(p) is not { } v) return null;
            set.Add(v);
        }
        return set.Count > 0 ? set : null;
    }
}
