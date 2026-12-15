using System.Net;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Capture.Network;
using ModStudio.Core.Export;
using ModStudio.Core.Protocol;
using ModStudio.Core.Tcp;
using ModStudio.Generator;

namespace ModStudio.Core.Tests;

public class NetworkCaptureTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly IPEndPoint Client = IPEndPoint.Parse("192.168.0.10:50000");
    private static readonly IPEndPoint Server = IPEndPoint.Parse("192.168.0.5:502");

    private static TcpSegment Seg(IPEndPoint s, IPEndPoint d, uint seq, byte[] payload, double ms = 0) =>
        new(T0.AddMilliseconds(ms), s, d, seq, false, false, false, payload);

    [Fact]
    public void Tracker_assigns_direction_by_server_port_and_channel()
    {
        var tr = new TcpFlowTracker();
        var req = TcpFrame.Encode(1, 1, PduBuilder.ReadHoldingRegisters(0, 1));
        var rsp = TcpFrame.Encode(1, 1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [42]));
        var a = Assert.Single(tr.Process(Seg(Client, Server, 100, req)));
        var b = Assert.Single(tr.Process(Seg(Server, Client, 900, rsp, 3)));
        Assert.Equal(PduDirection.Request, a.Direction);
        Assert.Equal(PduDirection.Response, b.Direction);
        Assert.Equal(a.Channel, b.Channel);
        Assert.Equal("192.168.0.10:50000 → 192.168.0.5:502", a.Endpoint);
    }

    [Fact]
    public void Tracker_handles_retransmission_and_out_of_order()
    {
        var tr = new TcpFlowTracker();
        var f1 = TcpFrame.Encode(1, 1, PduBuilder.ReadHoldingRegisters(0, 1));
        var f2 = TcpFrame.Encode(2, 1, PduBuilder.ReadHoldingRegisters(5, 1));
        var all = new List<Telegram>();
        all.AddRange(tr.Process(Seg(Client, Server, 1000, f1)));
        all.AddRange(tr.Process(Seg(Client, Server, 1000, f1)));                       // retransmissão
        all.AddRange(tr.Process(Seg(Client, Server, 1000u + 12 + 6, f2[6..])));         // fora de ordem
        all.AddRange(tr.Process(Seg(Client, Server, 1000u + 12, f2[..6])));             // buraco preenchido
        Assert.Equal(2, all.Count);
        Assert.Equal(f1, all[0].Raw);
        Assert.Equal(f2, all[1].Raw);
    }

    [Fact]
    public void Tracker_ignores_other_ports()
    {
        var tr = new TcpFlowTracker();
        Assert.Empty(tr.Process(Seg(IPEndPoint.Parse("1.1.1.1:80"), IPEndPoint.Parse("2.2.2.2:5000"), 1, [1, 2, 3])));
    }

    [Fact]
    public void Pcap_export_then_import_roundtrip_with_analysis()
    {
        var o = new GeneratorOptions { Seed = 8, Transport = TransportKind.Tcp, NoResponseRate = 0.05, ExceptionRate = 0.1 };
        var gen = new TrafficGenerator(o).Generate(300).ToList();
        var telegrams = gen.Select(g => g.ToTelegram()).ToList();

        var ms = new MemoryStream();
        Assert.Equal(telegrams.Count, PcapExporter.ExportTcp(ms, telegrams));
        ms.Position = 0;
        var imported = PcapImporter.Import(ms).ToList();

        Assert.Equal(telegrams.Select(t => Hex.Format(t.Raw)), imported.Select(t => Hex.Format(t.Raw)));
        Assert.Equal(telegrams.Select(t => t.Direction), imported.Select(t => t.Direction));
        Assert.Equal(telegrams.Select(t => t.Timestamp.Ticks / 10), imported.Select(t => t.Timestamp.Ticks / 10));   // pcap guarda µs

        var analyzer = new TelegramAnalyzer();
        foreach (var t in imported) analyzer.Process(t);
        analyzer.Complete();
        Assert.Equal(gen.Count(g => g.Fault == InjectedFault.Exception), analyzer.Statistics.Total.Exceptions);
        Assert.Equal(gen.GroupBy(g => g.Transaction).Count(g => g.Count() == 1), analyzer.Statistics.Total.Timeouts);
    }

    [Fact]
    public void Exported_tcp_packet_checksums_are_valid()
    {
        var t = Telegram.FromTcpBytes(TcpFrame.Encode(1, 1, PduBuilder.ReadCoils(0, 8)), T0, TelegramSource.Captured, PduDirection.Request,
                                      "192.168.0.10:50000 → 192.168.0.5:502");
        var ms = new MemoryStream();
        PcapExporter.ExportTcp(ms, [t]);
        ms.Position = 0;
        var pkt = Assert.Single(PcapFile.Read(ms));
        Assert.Equal(0, PcapExporter.Checksum(pkt.Data.AsSpan(14, 20)));                    // IP
        var seg = PacketDecoder.DecodeTcp(pkt.Data, pkt.LinkType, pkt.Timestamp)!;
        Assert.Equal(Server, seg.Destination);
        Assert.Equal(t.Raw, seg.Payload.ToArray());
    }

    [Fact]
    public void Rtu_pcap_roundtrip()
    {
        var gen = new TrafficGenerator(new GeneratorOptions { Seed = 4 }).Generate(50).Select(g => g.ToTelegram()).ToList();
        var ms = new MemoryStream();
        PcapExporter.ExportRtu(ms, gen);
        ms.Position = 0;
        var back = PcapImporter.Import(ms).ToList();
        Assert.Equal(gen.Select(t => Hex.Format(t.Raw)), back.Select(t => Hex.Format(t.Raw)));
    }

    [Fact]
    public void Pcap_reader_rejects_pcapng_with_clear_message()
    {
        var ms = new MemoryStream([0x0A, 0x0D, 0x0D, 0x0A, .. new byte[20]]);
        var ex = Assert.Throws<FormatException>(() => PcapFile.Read(ms).ToList());
        Assert.Contains("pcapng", ex.Message);
    }

    [Fact]
    public void Decoder_handles_vlan_and_loopback()
    {
        var t = Telegram.FromTcpBytes(TcpFrame.Encode(1, 1, PduBuilder.ReadCoils(0, 8)), T0, TelegramSource.Captured, PduDirection.Request,
                                      "192.168.0.10:50000 → 192.168.0.5:502");
        var ms = new MemoryStream();
        PcapExporter.ExportTcp(ms, [t]);
        ms.Position = 0;
        var eth = Assert.Single(PcapFile.Read(ms)).Data;

        byte[] vlan = [.. eth[..12], 0x81, 0x00, 0x00, 0x05, .. eth[12..]];
        Assert.NotNull(PacketDecoder.DecodeTcp(vlan, LinkType.Ethernet, T0));

        byte[] loop = [2, 0, 0, 0, .. eth[14..]];
        var seg = PacketDecoder.DecodeTcp(loop, LinkType.Null, T0);
        Assert.Equal(t.Raw, seg!.Payload.ToArray());
    }
}
