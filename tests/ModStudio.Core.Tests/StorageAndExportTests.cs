using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Export;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Generator;
using ModStudio.Storage;

namespace ModStudio.Core.Tests;

public class StorageTests
{
    private static List<AnalyzedTelegram> Analyze(TelegramAnalyzer a, int n, int seed = 6)
    {
        var o = new GeneratorOptions { Seed = seed, UnitIds = [1] };
        return new TrafficGenerator(o).Generate(n).Select(g => a.Process(g.ToTelegram() with { Channel = "COM1" })).ToList();
    }

    [Fact]
    public async Task Recorder_writes_telegrams_and_samples_for_charts()
    {
        string path = Path.Combine(Path.GetTempPath(), $"modstudio-test-{Guid.NewGuid():N}.db");
        using (var store = new CaptureStore(path, deleteOnDispose: true))
        {
            var analyzer = new TelegramAnalyzer();
            var done = new List<Transaction>();
            analyzer.TransactionCompleted += done.Add;
            List<AnalyzedTelegram> list;
            await using (new CaptureRecorder(store, analyzer, TimeSpan.FromMilliseconds(10)))
            {
                list = Analyze(analyzer, 300);
                analyzer.Complete();
            }

            Assert.Equal(list.Count, store.CountTelegrams());
            var series = store.ListSeries();
            long expectedSamples = done.Sum(t => ValueExtractor.Extract(t).LongCount());
            Assert.Equal(expectedSamples, series.Sum(s => s.Count));

            var s0 = series.OrderByDescending(s => s.Count).First();
            var pts = store.GetSeries(s0.Channel, s0.UnitId, s0.Table, s0.Address);
            Assert.Equal(s0.Count, pts.Count);
            Assert.True(pts.Zip(pts.Skip(1)).All(p => p.First.Timestamp <= p.Second.Timestamp));

            var errs = store.QueryTelegrams(onlyErrors: true, limit: 10_000);
            Assert.NotEmpty(errs);
            Assert.All(errs, e => Assert.False(string.IsNullOrEmpty(e.Errors)));
            Assert.Contains(store.QueryTelegrams(limit: 10_000), t => t.Status == TransactionStatus.Timeout);
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Downsampling_keeps_extremes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"modstudio-test-{Guid.NewGuid():N}.db");
        using var store = new CaptureStore(path, deleteOnDispose: true);
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        store.AddSamples(Enumerable.Range(0, 10_000).Select(i =>
            new ValueSample(t0.AddMilliseconds(i), "c", 1, DataTable.HoldingRegister, 0, (ushort)(i == 5000 ? 60000 : i % 100))));
        var pts = store.GetSeries("c", 1, DataTable.HoldingRegister, 0, maxPoints: 200);
        Assert.True(pts.Count <= 200);
        Assert.Contains(pts, p => p.Value == 60000);
        Assert.Contains(pts, p => p.Value == 0);
    }
}

public class CsvExportTests
{
    [Fact]
    public void Csv_has_header_one_line_per_telegram_and_quotes_separators()
    {
        var a = new TelegramAnalyzer();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var list = new List<AnalyzedTelegram>
        {
            a.Process(Telegram.FromRtuBytes(RtuFrame.Encode(1, PduBuilder.ReadHoldingRegisters(0, 2)), t0, TelegramSource.Captured, null, "COM1") with { Channel = "COM;1" }),
            a.Process(Telegram.FromRtuBytes(RtuFrame.Encode(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [1, 2])), t0.AddMilliseconds(12.5), TelegramSource.Captured, null, "COM1") with { Channel = "COM;1" }),
        };
        var sw = new StringWriter();
        CsvExporter.Write(sw, list);
        var lines = sw.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(CsvExporter.Header, lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains("\"COM;1\"", lines[1]);
        Assert.Contains("Resposta", lines[2]);
        Assert.Contains("12,500", lines[2]);
        Assert.EndsWith(Hex.Format(list[1].Telegram.Raw), lines[2]);
    }
}

public class RtuBusCaptureTests
{
    [Fact]
    public async Task Captures_frames_from_stream_and_feeds_analyzer()
    {
        var gen = new TrafficGenerator(new GeneratorOptions { Seed = 12, UnitIds = [1, 2] }.Clean());
        var telegrams = gen.Generate(20).ToList();
        byte[] all = telegrams.SelectMany(t => t.Raw).ToArray();

        // Stream com tudo de uma vez: só o critério de tamanho+CRC consegue separar.
        var capture = new RtuBusCapture(new MemoryStream(all), gen.Timing, "COM9");
        var analyzer = new TelegramAnalyzer();
        var got = new List<AnalyzedTelegram>();
        capture.TelegramCaptured += t => { lock (got) got.Add(analyzer.Process(t)); };
        capture.Start();
        for (int i = 0; i < 100 && got.Count < telegrams.Count; i++) await Task.Delay(20);
        await capture.DisposeAsync();

        Assert.Equal(telegrams.Select(t => Hex.Format(t.Raw)), got.Select(g => Hex.Format(g.Telegram.Raw)));
        Assert.Equal(telegrams.Select(t => t.Direction), got.Select(g => g.Direction));
        Assert.All(got, g => Assert.Equal("COM9", g.Telegram.Channel));
    }
}
