using System.Globalization;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Generator;

/// <summary>
/// Arquivo de rastreio em texto (CSV com ';'), legível no Excel e fácil de comparar:
/// <c>inicio_utc;fim_utc;transporte;sentido;unidade;tid;transacao;falha;hex</c>.
/// Serve para guardar cenários gerados e reutilizá-los nos testes das próximas etapas.
/// </summary>
public static class TraceFile
{
    public const string Header = "inicio_utc;fim_utc;transporte;sentido;unidade;tid;transacao;falha;hex";
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";

    public static void Write(TextWriter w, IEnumerable<GeneratedTelegram> telegrams)
    {
        w.WriteLine(Header);
        foreach (var t in telegrams)
        {
            w.Write(t.Start.ToString(TimeFormat, CultureInfo.InvariantCulture)); w.Write(';');
            w.Write(t.End.ToString(TimeFormat, CultureInfo.InvariantCulture));   w.Write(';');
            w.Write(t.Transport == TransportKind.Rtu ? "RTU" : "TCP");          w.Write(';');
            w.Write(t.Direction switch { PduDirection.Request => "REQ", PduDirection.Response => "RSP", _ => "" }); w.Write(';');
            w.Write(t.UnitId?.ToString(CultureInfo.InvariantCulture));           w.Write(';');
            w.Write(t.TransactionId?.ToString(CultureInfo.InvariantCulture));    w.Write(';');
            w.Write(t.Transaction.ToString(CultureInfo.InvariantCulture));       w.Write(';');
            w.Write(t.Fault);                                                    w.Write(';');
            w.WriteLine(Hex.Format(t.Raw));
        }
    }

    public static IEnumerable<GeneratedTelegram> Read(TextReader r)
    {
        string? line = r.ReadLine();
        if (line != Header) throw new FormatException("Cabeçalho do arquivo de rastreio não reconhecido.");
        int n = 1;
        while ((line = r.ReadLine()) is not null)
        {
            n++;
            if (line.Length == 0) continue;
            var f = line.Split(';');
            if (f.Length != 9) throw new FormatException($"Linha {n}: esperado 9 campos, encontrados {f.Length}.");
            yield return new GeneratedTelegram
            {
                Start = DateTime.Parse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                End   = DateTime.Parse(f[1], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                Transport = f[2] == "RTU" ? TransportKind.Rtu : TransportKind.Tcp,
                Direction = f[3] switch { "REQ" => PduDirection.Request, "RSP" => PduDirection.Response, _ => null },
                UnitId = f[4].Length > 0 ? byte.Parse(f[4], CultureInfo.InvariantCulture) : null,
                TransactionId = f[5].Length > 0 ? ushort.Parse(f[5], CultureInfo.InvariantCulture) : null,
                Transaction = int.Parse(f[6], CultureInfo.InvariantCulture),
                Fault = Enum.Parse<InjectedFault>(f[7]),
                Raw = Hex.Parse(f[8]),
            };
        }
    }
}
