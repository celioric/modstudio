using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Tcp;
using ModStudio.Generator;

namespace ModStudio.Core.Tests;

/// <summary>
/// Testes de ida e volta com o gerador: milhares de telegramas sorteados precisam
/// ser decodificados sem erro quando limpos, e os defeitos injetados precisam ser
/// detectados. É o substituto das capturas reais enquanto elas não existem.
/// </summary>
public class GeneratorTests
{
    [Fact]
    public void Same_seed_same_traffic()
    {
        var o = new GeneratorOptions { Seed = 42 };
        var a = new TrafficGenerator(o).Generate(200).Select(t => Hex.Format(t.Raw)).ToList();
        var b = new TrafficGenerator(o).Generate(200).Select(t => Hex.Format(t.Raw)).ToList();
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(TransportKind.Rtu)]
    [InlineData(TransportKind.Tcp)]
    public void Clean_traffic_decodes_without_errors(TransportKind transport)
    {
        var o = new GeneratorOptions { Seed = 7, Transport = transport }.Clean();
        ModbusPdu? lastRequest = null;
        int n = 0;
        foreach (var g in new TrafficGenerator(o).Generate(3000))
        {
            var tg = g.ToTelegram();
            Assert.Empty(tg.FrameErrors);
            var info = tg.Decode(g.Direction == PduDirection.Response ? lastRequest : null)!;
            Assert.True(info.IsValid, $"{g.Direction} {Hex.Format(g.Raw)}: {string.Join("; ", info.Errors)}");
            if (g.Direction == PduDirection.Request) lastRequest = tg.Pdu;
            n++;
        }
        Assert.True(n >= 6000);
    }

    [Fact]
    public void Injected_faults_are_detected()
    {
        var o = new GeneratorOptions
        {
            Seed = 11, ExceptionRate = 0.1, NoResponseRate = 0.05, CrcErrorRate = 0.1,
            TruncatedRate = 0.05, NoiseRate = 0.05, WrongByteCountRate = 0.1,
        };
        ModbusPdu? lastRequest = null;
        var seen = new HashSet<InjectedFault>();
        foreach (var g in new TrafficGenerator(o).Generate(2000))
        {
            var tg = g.ToTelegram();
            var info = tg.Decode(g.Direction == PduDirection.Response ? lastRequest : null);
            if (g.Direction == PduDirection.Request) lastRequest = tg.Pdu;
            seen.Add(g.Fault);

            switch (g.Fault)
            {
                case InjectedFault.CrcError:
                    Assert.False(tg.CrcValid);
                    break;
                case InjectedFault.Truncated:
                    // Cortado: ou o CRC não confere ou nem há frame.
                    Assert.True(tg.HasFrameErrors || info?.IsValid == false, Hex.Format(g.Raw));
                    break;
                case InjectedFault.Exception:
                    Assert.True(info!.IsException);
                    break;
                case InjectedFault.WrongByteCount:
                    Assert.Contains(info!.Errors, e => e.Contains("Byte count"));
                    break;
                case InjectedFault.None when g.Direction is not null:
                    Assert.True(tg.CrcValid);
                    Assert.True(info!.IsValid, string.Join("; ", info.Errors));
                    break;
            }
        }
        // NoResponse não gera telegrama (é a ausência da resposta); todos os outros devem aparecer.
        Assert.Equal(Enum.GetValues<InjectedFault>().Except([InjectedFault.NoResponse]).OrderBy(f => f), seen.OrderBy(f => f));
    }

    [Theory]
    [InlineData(9600, "8N1", 16, 0)]
    [InlineData(19200, "8E1", 1, 0)]       // byte a byte
    [InlineData(115200, "8N1", 64, 30)]    // blocos grandes e frames colados (conversor USB)
    public void Splitter_recovers_every_clean_frame_from_serial_chunks(int baud, string fmt, int maxChunk, int mergeMs)
    {
        var o = new GeneratorOptions
        {
            Seed = baud, Serial = SerialSettings.Parse(fmt, baudRate: baud),
            PollInterval = TimeSpan.FromMilliseconds(20), MinResponseDelay = TimeSpan.FromMilliseconds(2),
            MaxResponseDelay = TimeSpan.FromMilliseconds(10),
        }.Clean();
        var gen = new TrafficGenerator(o);
        var telegrams = gen.Generate(1500).ToList();

        var splitter = new RtuFrameSplitter(gen.Timing);
        var frames = new List<RtuRawFrame>();
        foreach (var (data, ts) in TrafficGenerator.ToSerialChunks(telegrams, gen.Timing, seed: 3, maxChunk, TimeSpan.FromMilliseconds(mergeMs)))
            frames.AddRange(splitter.Push(data, ts));
        frames.AddRange(splitter.Flush());

        Assert.Equal(telegrams.Count, frames.Count);
        for (int i = 0; i < telegrams.Count; i++)
        {
            Assert.Equal(telegrams[i].Raw, frames[i].Bytes);
            Assert.Empty(frames[i].Errors);
        }
    }

    [Fact]
    public void Splitter_isolates_corrupted_frames_with_gaps()
    {
        var o = new GeneratorOptions { Seed = 99, CrcErrorRate = 0.1, NoiseRate = 0.05, ExceptionRate = 0.1, NoResponseRate = 0, TruncatedRate = 0, WrongByteCountRate = 0 };
        var gen = new TrafficGenerator(o);
        var telegrams = gen.Generate(800).ToList();

        // Limiar de 3 ms com intervalos de polling de 50 ms e atraso de resposta ≥ 5 ms.
        var splitter = new RtuFrameSplitter(gen.Timing, TimeSpan.FromMilliseconds(3));
        var frames = new List<RtuRawFrame>();
        foreach (var (data, ts) in TrafficGenerator.ToSerialChunks(telegrams, gen.Timing, seed: 5, maxChunk: 8))
            frames.AddRange(splitter.Push(data, ts));
        frames.AddRange(splitter.Flush());

        Assert.Equal(telegrams.Select(t => Hex.Format(t.Raw)), frames.Select(f => Hex.Format(f.Bytes)));
        for (int i = 0; i < telegrams.Count; i++)
        {
            bool expectBad = telegrams[i].Fault is InjectedFault.CrcError or InjectedFault.Noise;
            // Ruído aleatório pode, por acaso, ter CRC válido (1 em 65536); com esta semente não tem.
            Assert.Equal(expectBad, frames[i].Errors.Count > 0);
        }
    }

    [Fact]
    public void Tcp_stream_reassembly_of_generated_traffic()
    {
        var o = new GeneratorOptions { Seed = 5, Transport = TransportKind.Tcp }.Clean();
        var telegrams = new TrafficGenerator(o).Generate(500).Where(t => t.Direction == PduDirection.Request).ToList();
        byte[] stream = telegrams.SelectMany(t => t.Raw).ToArray();

        var rnd = new Random(1);
        var r = new TcpStreamReassembler();
        var items = new List<TcpStreamItem>();
        int pos = 0;
        while (pos < stream.Length)
        {
            int n = Math.Min(rnd.Next(1, 300), stream.Length - pos);
            items.AddRange(r.Push(stream.AsSpan(pos, n), DateTime.UtcNow));
            pos += n;
        }
        Assert.Equal(telegrams.Select(t => Hex.Format(t.Raw)), items.Select(i => Hex.Format(i.Bytes)));
        Assert.All(items, i => Assert.Null(i.Error));
    }

    [Fact]
    public void Trace_file_roundtrip()
    {
        var o = new GeneratorOptions { Seed = 3 };
        var original = new TrafficGenerator(o).Generate(100).ToList();
        var sw = new StringWriter();
        TraceFile.Write(sw, original);
        var back = TraceFile.Read(new StringReader(sw.ToString())).ToList();
        Assert.Equal(original, back, new GeneratedComparer());
    }

    private sealed class GeneratedComparer : IEqualityComparer<GeneratedTelegram>
    {
        public bool Equals(GeneratedTelegram? a, GeneratedTelegram? b) =>
            a is not null && b is not null && a.Start == b.Start && a.End == b.End && a.Transport == b.Transport &&
            a.Direction == b.Direction && a.UnitId == b.UnitId && a.TransactionId == b.TransactionId &&
            a.Fault == b.Fault && a.Transaction == b.Transaction && a.Raw.AsSpan().SequenceEqual(b.Raw);
        public int GetHashCode(GeneratedTelegram t) => t.Start.GetHashCode();
    }
}
