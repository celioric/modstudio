using System.Globalization;
using System.Text;
using ModStudio.Core.Analysis;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Export;

/// <summary>
/// Exporta a lista de telegramas analisados em CSV com ';' e UTF-8 com BOM, que é o
/// que o Excel em português abre direto, com acentos e colunas certas.
/// </summary>
public static class CsvExporter
{
    public const string Header =
        "seq;data_hora_local;canal;transporte;sentido;unidade;tid;funcao;resumo;status;tempo_resposta_ms;erros;hex";

    public static void Write(Stream output, IEnumerable<AnalyzedTelegram> telegrams)
    {
        using var w = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);
        Write(w, telegrams);
    }

    public static void Write(TextWriter w, IEnumerable<AnalyzedTelegram> telegrams)
    {
        var inv = CultureInfo.InvariantCulture;
        w.WriteLine(Header);
        foreach (var a in telegrams)
        {
            var t = a.Telegram;
            var tr = a.Transaction;
            bool isResponse = a.Direction == PduDirection.Response;
            Field(w, t.Sequence.ToString(inv));
            Field(w, t.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff", inv));
            Field(w, t.Channel ?? t.Endpoint);
            Field(w, t.Transport.ToString().ToUpperInvariant());
            Field(w, a.Direction switch { PduDirection.Request => "Pedido", PduDirection.Response => "Resposta", _ => "" });
            Field(w, t.UnitId?.ToString(inv));
            Field(w, t.TransactionId?.ToString(inv));
            Field(w, t.Pdu is null ? "" : FunctionCodeInfo.Describe(t.Pdu.RawFunction));
            Field(w, a.Info?.Summary);
            Field(w, tr is null ? "" : tr.Status.ToString());
            // Tempo de resposta na linha da resposta, com vírgula decimal como o Excel PT-BR espera.
            Field(w, isResponse && tr?.ResponseTime is TimeSpan rt ? rt.TotalMilliseconds.ToString("0.000", CultureInfo.GetCultureInfo("pt-BR")) : "");
            Field(w, string.Join(" | ", a.Errors.Concat(!isResponse && tr?.Status == TransactionStatus.Timeout ? tr.Errors : []).Distinct()));
            Field(w, Hex.Format(t.Raw), last: true);
        }
    }

    private static void Field(TextWriter w, string? value, bool last = false)
    {
        value ??= "";
        if (value.AsSpan().IndexOfAny(";\"\r\n") >= 0)
            value = "\"" + value.Replace("\"", "\"\"") + "\"";
        w.Write(value);
        if (last) w.WriteLine(); else w.Write(';');
    }
}
