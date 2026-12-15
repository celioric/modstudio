using ModStudio.Core.Rtu;

namespace ModStudio.Core.Capture.Network;

/// <summary>
/// Lê um pcap e devolve os telegramas Modbus: TCP (Ethernet, loopback, IP cru,
/// Linux SLL) e RTU gravado como DLT User 0 (o formato que o ModStudio exporta).
/// </summary>
public static class PcapImporter
{
    public static IEnumerable<Telegram> Import(Stream pcap, IEnumerable<int>? serverPorts = null)
    {
        var tracker = new TcpFlowTracker(serverPorts);
        long seq = 0;
        foreach (var pkt in PcapFile.Read(pcap))
        {
            if (pkt.LinkType == LinkType.User0)
            {
                yield return Telegram.FromRtuBytes(pkt.Data, pkt.Timestamp, TelegramSource.Captured, null, "pcap", ++seq) with { Channel = "pcap" };
                continue;
            }
            var seg = PacketDecoder.DecodeTcp(pkt.Data, pkt.LinkType, pkt.Timestamp);
            if (seg is null) continue;
            foreach (var t in tracker.Process(seg)) yield return t;
        }
        foreach (var t in tracker.Flush()) yield return t;
    }
}
