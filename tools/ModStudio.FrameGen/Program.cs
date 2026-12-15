using System.Globalization;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Generator;

// Gera tráfego Modbus sintético num arquivo CSV de rastreio.
//   ModStudio.FrameGen --transporte rtu --transacoes 1000 --baud 19200 --formato 8E1 --seed 7 --saida rtu.csv
//   ModStudio.FrameGen --transporte tcp --transacoes 500 --sem-falhas --saida tcp.csv

var args2 = ParseArgs(args);
if (args2.ContainsKey("ajuda") || args2.ContainsKey("help") || args2.ContainsKey("h"))
{
    Console.WriteLine("""
        ModStudio.FrameGen — gerador de tráfego Modbus para testes

          --transporte rtu|tcp     (padrão rtu)
          --transacoes N           (padrão 100)
          --seed N                 (padrão 1; a mesma semente gera o mesmo arquivo)
          --baud N                 (RTU, padrão 9600)
          --formato 8N1|8E1|...    (RTU, padrão 8N1)
          --escravos 1,2,3         (padrão 1,2,3)
          --intervalo-ms N         (intervalo de polling, padrão 50)
          --sem-falhas             (nenhuma falha injetada)
          --taxa-falhas X          (multiplica as taxas padrão de falha; ex.: 2 = o dobro)
          --saida arquivo.csv      (padrão: saída na tela)
          --pcap arquivo.pcap      (também grava em pcap, para o Wireshark ou o importador)
        """);
    return 0;
}

try
{
    var transport = Get("transporte", "rtu").Equals("tcp", StringComparison.OrdinalIgnoreCase) ? TransportKind.Tcp : TransportKind.Rtu;
    var serial = SerialSettings.Parse(Get("formato", "8N1"), "COM1", int.Parse(Get("baud", "9600"), CultureInfo.InvariantCulture));
    var o = new GeneratorOptions
    {
        Seed = int.Parse(Get("seed", "1"), CultureInfo.InvariantCulture),
        Transport = transport,
        Serial = serial,
        UnitIds = Get("escravos", "1,2,3").Split(',').Select(s => byte.Parse(s, CultureInfo.InvariantCulture)).ToArray(),
        PollInterval = TimeSpan.FromMilliseconds(double.Parse(Get("intervalo-ms", "50"), CultureInfo.InvariantCulture)),
        StartTime = DateTime.UtcNow,
    };
    if (args2.ContainsKey("sem-falhas")) o = o.Clean();
    else if (args2.TryGetValue("taxa-falhas", out var m))
    {
        double k = double.Parse(m, CultureInfo.InvariantCulture);
        o = o with
        {
            ExceptionRate = o.ExceptionRate * k, NoResponseRate = o.NoResponseRate * k, CrcErrorRate = o.CrcErrorRate * k,
            TruncatedRate = o.TruncatedRate * k, NoiseRate = o.NoiseRate * k, WrongByteCountRate = o.WrongByteCountRate * k,
        };
    }

    var telegrams = new TrafficGenerator(o).Generate(int.Parse(Get("transacoes", "100"), CultureInfo.InvariantCulture)).ToList();

    if (args2.TryGetValue("saida", out var path))
    {
        using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        TraceFile.Write(w, telegrams);
        Console.Error.WriteLine($"{telegrams.Count} telegramas gravados em {path}");
    }
    else
    {
        TraceFile.Write(Console.Out, telegrams);
    }

    if (args2.TryGetValue("pcap", out var pcapPath))
    {
        using var fs = File.Create(pcapPath);
        var tgs = telegrams.Select(t => t.ToTelegram()).ToList();
        int n = transport == TransportKind.Tcp ? ModStudio.Core.Export.PcapExporter.ExportTcp(fs, tgs) : ModStudio.Core.Export.PcapExporter.ExportRtu(fs, tgs);
        Console.Error.WriteLine($"{n} pacotes gravados em {pcapPath}");
    }

    foreach (var g in telegrams.GroupBy(t => t.Fault).OrderBy(g => g.Key))
        Console.Error.WriteLine($"  {g.Key,-15} {g.Count(),6}");
    return 0;
}
catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
{
    Console.Error.WriteLine($"Erro: {ex.Message}  (use --ajuda)");
    return 1;
}

string Get(string key, string def) => args2.TryGetValue(key, out var v) ? v : def;

static Dictionary<string, string> ParseArgs(string[] a)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith('-')) continue;
        string k = a[i].TrimStart('-');
        d[k] = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "";
    }
    return d;
}
