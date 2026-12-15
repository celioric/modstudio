using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Tcp;
using ModStudio.Generator;

namespace ModStudio.Core.Tests;

public class AnalyzerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Telegram Rtu(byte unit, ModbusPdu pdu, double ms, PduDirection? dir = null) =>
        Telegram.FromRtuBytes(RtuFrame.Encode(unit, pdu), T0.AddMilliseconds(ms), TelegramSource.Captured, dir, "COM1") with { Channel = "COM1" };

    [Fact]
    public void Pairs_rtu_request_and_response_without_direction_hints()
    {
        var a = new TelegramAnalyzer();
        var req = PduBuilder.ReadHoldingRegisters(0, 2);
        var r1 = a.Process(Rtu(1, req, 0));
        var r2 = a.Process(Rtu(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [5, 6]), 20));

        Assert.Equal(PduDirection.Request, r1.Direction);
        Assert.Equal(PduDirection.Response, r2.Direction);
        Assert.Same(r1.Transaction, r2.Transaction);
        Assert.Equal(TransactionStatus.Ok, r2.Transaction!.Status);
        Assert.Equal(new ushort[] { 5, 6 }, r2.Info!.Registers);
        Assert.Equal((ushort)0, r2.Info.Address);   // endereço vem do pedido
    }

    [Fact]
    public void Write_single_register_echo_is_recognized_as_response()
    {
        // Pedido e resposta idênticos: só o contexto decide.
        var a = new TelegramAnalyzer();
        var w = PduBuilder.WriteSingleRegister(10, 99);
        a.Process(Rtu(3, w, 0));
        var rsp = a.Process(Rtu(3, w, 15));
        Assert.Equal(PduDirection.Response, rsp.Direction);
        Assert.Equal(TransactionStatus.Ok, rsp.Transaction!.Status);
    }

    [Fact]
    public void New_request_before_response_times_out_previous()
    {
        var a = new TelegramAnalyzer();
        var completed = new List<Transaction>();
        a.TransactionCompleted += completed.Add;
        a.Process(Rtu(1, PduBuilder.ReadCoils(0, 8), 0));
        a.Process(Rtu(2, PduBuilder.ReadCoils(0, 8), 300));
        Assert.Single(completed);
        Assert.Equal(TransactionStatus.Timeout, completed[0].Status);
        Assert.Equal((byte)1, completed[0].UnitId);
    }

    [Fact]
    public void Tick_times_out_after_configured_time()
    {
        var a = new TelegramAnalyzer(new AnalyzerOptions { ResponseTimeout = TimeSpan.FromMilliseconds(100) });
        var completed = new List<Transaction>();
        a.TransactionCompleted += completed.Add;
        a.Process(Rtu(1, PduBuilder.ReadCoils(0, 8), 0));
        a.Tick(T0.AddMilliseconds(50));
        Assert.Empty(completed);
        a.Tick(T0.AddMilliseconds(200));
        Assert.Equal(TransactionStatus.Timeout, Assert.Single(completed).Status);
    }

    [Fact]
    public void Exception_crc_and_broadcast()
    {
        var a = new TelegramAnalyzer();
        a.Process(Rtu(1, PduBuilder.ReadHoldingRegisters(0, 1), 0));
        var ex = a.Process(Rtu(1, PduBuilder.ExceptionResponse(FunctionCode.ReadHoldingRegisters, ExceptionCode.IllegalDataAddress), 10));
        Assert.Equal(TransactionStatus.Exception, ex.Transaction!.Status);

        a.Process(Rtu(1, PduBuilder.ReadHoldingRegisters(0, 1), 100));
        var bad = RtuFrame.Encode(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [7]));
        bad[3] ^= 0x10;
        var crc = a.Process(Telegram.FromRtuBytes(bad, T0.AddMilliseconds(110), TelegramSource.Captured, null, "COM1") with { Channel = "COM1" });
        Assert.Equal(TransactionStatus.CrcError, crc.Transaction!.Status);

        var bc = a.Process(Rtu(0, PduBuilder.WriteSingleRegister(1, 1), 200));
        Assert.Equal(TransactionStatus.Broadcast, bc.Transaction!.Status);

        var stats = a.Statistics.Unit(1)!;
        Assert.Equal(1, stats.Exceptions);
        Assert.Equal(1, stats.CrcErrors);
        Assert.Equal(1, stats.ExceptionsByCode[ExceptionCode.IllegalDataAddress]);
    }

    [Fact]
    public void Response_without_request_is_unsolicited()
    {
        var a = new TelegramAnalyzer();
        var r = a.Process(Rtu(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [1, 2, 3]), 0));
        Assert.Equal(TransactionStatus.Unsolicited, r.Transaction!.Status);
    }

    [Fact]
    public void Tcp_pairs_by_transaction_id_with_interleaved_requests()
    {
        var a = new TelegramAnalyzer();
        Telegram Tcp(ushort tid, ModbusPdu pdu, PduDirection dir, double ms) =>
            Telegram.FromTcpBytes(TcpFrame.Encode(tid, 1, pdu), T0.AddMilliseconds(ms), TelegramSource.Captured, dir) with { Channel = "c1" };

        a.Process(Tcp(1, PduBuilder.ReadHoldingRegisters(0, 1), PduDirection.Request, 0));
        a.Process(Tcp(2, PduBuilder.ReadHoldingRegisters(10, 2), PduDirection.Request, 1));
        var r2 = a.Process(Tcp(2, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [1, 2]), PduDirection.Response, 5));
        var r1 = a.Process(Tcp(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [9]), PduDirection.Response, 8));

        Assert.Equal(TransactionStatus.Ok, r2.Transaction!.Status);
        Assert.Equal((ushort)10, r2.Info!.Address);
        Assert.Equal(TransactionStatus.Ok, r1.Transaction!.Status);
        Assert.Equal(TimeSpan.FromMilliseconds(8), r1.Transaction.ResponseTime);
    }

    [Fact]
    public void Generated_rtu_bus_analysis_matches_ground_truth()
    {
        // Barramento sintético → separador (sem sentido) → analisador: as conclusões
        // têm que bater com as falhas injetadas.
        var o = new GeneratorOptions
        {
            Seed = 21, ExceptionRate = 0.08, NoResponseRate = 0.05, CrcErrorRate = 0.05,
            TruncatedRate = 0, NoiseRate = 0, WrongByteCountRate = 0.05,
        };
        var gen = new TrafficGenerator(o);
        var telegrams = gen.Generate(1500).ToList();

        var splitter = new RtuFrameSplitter(gen.Timing, TimeSpan.FromMilliseconds(3));
        var analyzer = new TelegramAnalyzer(new AnalyzerOptions { ResponseTimeout = TimeSpan.FromMilliseconds(400) });
        var results = new List<AnalyzedTelegram>();
        foreach (var (data, ts) in TrafficGenerator.ToSerialChunks(telegrams, gen.Timing, seed: 2, maxChunk: 12))
            foreach (var f in splitter.Push(data, ts))
                results.Add(analyzer.Process(Telegram.FromRtu(f, TelegramSource.Captured, null, "COM1") with { Channel = "COM1" }));
        foreach (var f in splitter.Flush())
            results.Add(analyzer.Process(Telegram.FromRtu(f, TelegramSource.Captured, null, "COM1") with { Channel = "COM1" }));
        analyzer.Complete();

        Assert.Equal(telegrams.Count, results.Count);
        for (int i = 0; i < telegrams.Count; i++)
        {
            var g = telegrams[i];
            var r = results[i];
            Assert.True(g.Direction == r.Direction, $"#{i} {g.Fault} esperado {g.Direction} obtido {r.Direction}: {Hex.Format(g.Raw)} (anterior {Hex.Format(telegrams[Math.Max(0, i - 1)].Raw)})");
            if (g.Direction != PduDirection.Response) continue;
            var expected = g.Fault switch
            {
                InjectedFault.None           => TransactionStatus.Ok,
                InjectedFault.Exception      => TransactionStatus.Exception,
                InjectedFault.CrcError       => TransactionStatus.CrcError,
                InjectedFault.WrongByteCount => TransactionStatus.Invalid,
                _ => throw new InvalidOperationException(),
            };
            Assert.True(expected == r.Transaction!.Status, $"#{i} {g.Fault} → {r.Transaction.Status}: {Hex.Format(g.Raw)}");
        }

        int timeouts = telegrams.GroupBy(t => t.Transaction).Count(g => g.Count() == 1);
        Assert.Equal(timeouts, analyzer.Statistics.Total.Timeouts);
    }

    [Fact]
    public void Filter_by_unit_function_errors_address_and_hex()
    {
        var a = new TelegramAnalyzer();
        var list = new List<AnalyzedTelegram>
        {
            a.Process(Rtu(1, PduBuilder.ReadHoldingRegisters(100, 10), 0)),
            a.Process(Rtu(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, new ushort[10]), 10)),
            a.Process(Rtu(2, PduBuilder.ReadCoils(0, 8), 100)),
            a.Process(Rtu(2, PduBuilder.ExceptionResponse(FunctionCode.ReadCoils, ExceptionCode.IllegalFunction), 110)),
        };

        Assert.Equal(2, list.Count(new TelegramFilter { UnitIds = new HashSet<byte> { 2 } }.Matches));
        Assert.Equal(2, list.Count(new TelegramFilter { Functions = new HashSet<FunctionCode> { FunctionCode.ReadHoldingRegisters } }.Matches));
        Assert.Single(list, new TelegramFilter { OnlyExceptions = true }.Matches);
        Assert.Equal(2, list.Count(new TelegramFilter { Address = 105 }.Matches));     // pedido e resposta do par
        Assert.DoesNotContain(list, new TelegramFilter { Address = 110 }.Matches);
        Assert.Single(list, new TelegramFilter { HexContains = "00 64 00 0A" }.Matches);
        Assert.Equal(2, list.Count(new TelegramFilter { Direction = PduDirection.Response }.Matches));
    }

    [Fact]
    public void Value_extractor_produces_samples_from_reads_and_writes()
    {
        var a = new TelegramAnalyzer();
        var done = new List<Transaction>();
        a.TransactionCompleted += done.Add;
        a.Process(Rtu(1, PduBuilder.ReadHoldingRegisters(40, 3), 0));
        a.Process(Rtu(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [7, 8, 9]), 10));
        a.Process(Rtu(1, PduBuilder.WriteMultipleCoils(5, [true, false, true]), 50));
        a.Process(Rtu(1, PduBuilder.WriteMultipleResponse(FunctionCode.WriteMultipleCoils, 5, 3), 60));

        var samples = done.SelectMany(ValueExtractor.Extract).ToList();
        Assert.Equal(6, samples.Count);
        Assert.Contains(new ValueSample(T0.AddMilliseconds(10), "COM1", 1, DataTable.HoldingRegister, 41, 8), samples);
        Assert.Contains(samples, s => s.Table == DataTable.Coil && s.Address == 7 && s.Value == 1);
    }
}
