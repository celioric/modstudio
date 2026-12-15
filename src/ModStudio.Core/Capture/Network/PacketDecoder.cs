using System.Buffers.Binary;
using System.Net;

namespace ModStudio.Core.Capture.Network;

/// <summary>Tipos de enlace de pcap usados aqui (LINKTYPE_*).</summary>
public static class LinkType
{
    /// <summary>Loopback do BSD/Npcap: 4 bytes de família de protocolo.</summary>
    public const uint Null     = 0;
    public const uint Ethernet = 1;
    /// <summary>IP sem cabeçalho de enlace.</summary>
    public const uint Raw      = 101;
    /// <summary>Linux "cooked" (captura em "any").</summary>
    public const uint LinuxSll = 113;
    /// <summary>Uso privado: guardamos frames Modbus RTU aqui (no Wireshark: DLT User 0 → mbrtu).</summary>
    public const uint User0    = 147;
}

/// <summary>Segmento TCP extraído de um pacote capturado.</summary>
public sealed record TcpSegment(
    DateTime Timestamp, IPEndPoint Source, IPEndPoint Destination,
    uint Sequence, bool Syn, bool Fin, bool Rst, ReadOnlyMemory<byte> Payload);

/// <summary>
/// Decodifica Ethernet (com VLAN), loopback, IPv4/IPv6 e TCP o bastante para achar o
/// payload Modbus. Pacotes de outro protocolo, fragmentados ou truncados são ignorados.
/// </summary>
public static class PacketDecoder
{
    public static TcpSegment? DecodeTcp(ReadOnlyMemory<byte> packet, uint linkType, DateTime timestamp)
    {
        var p = packet.Span;
        int offset;
        ushort etherType;

        switch (linkType)
        {
            case LinkType.Ethernet:
                if (p.Length < 14) return null;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(p[12..]);
                offset = 14;
                while (etherType is 0x8100 or 0x88A8)   // VLAN / QinQ
                {
                    if (p.Length < offset + 4) return null;
                    etherType = BinaryPrimitives.ReadUInt16BigEndian(p[(offset + 2)..]);
                    offset += 4;
                }
                break;
            case LinkType.Null:
                if (p.Length < 4) return null;
                uint family = BinaryPrimitives.ReadUInt32LittleEndian(p);
                if (family > 0xFFFF) family = BinaryPrimitives.ReadUInt32BigEndian(p);
                etherType = family == 2 ? (ushort)0x0800 : family is 24 or 28 or 30 ? (ushort)0x86DD : (ushort)0;
                offset = 4;
                break;
            case LinkType.Raw:
                if (p.Length < 1) return null;
                etherType = (p[0] >> 4) == 6 ? (ushort)0x86DD : (ushort)0x0800;
                offset = 0;
                break;
            case LinkType.LinuxSll:
                if (p.Length < 16) return null;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(p[14..]);
                offset = 16;
                break;
            default:
                return null;
        }

        IPAddress src, dst;
        int tcpOffset, ipEnd;
        if (etherType == 0x0800)
        {
            if (p.Length < offset + 20 || (p[offset] >> 4) != 4) return null;
            int ihl = (p[offset] & 0x0F) * 4;
            int total = BinaryPrimitives.ReadUInt16BigEndian(p[(offset + 2)..]);
            ushort frag = BinaryPrimitives.ReadUInt16BigEndian(p[(offset + 6)..]);
            if ((frag & 0x3FFF) != 0) return null;          // fragmentado
            if (p[offset + 9] != 6) return null;             // não é TCP
            src = new IPAddress(p.Slice(offset + 12, 4));
            dst = new IPAddress(p.Slice(offset + 16, 4));
            tcpOffset = offset + ihl;
            // total = 0 acontece com TSO na captura local: usa o tamanho do pacote.
            ipEnd = total == 0 ? p.Length : Math.Min(p.Length, offset + total);
        }
        else if (etherType == 0x86DD)
        {
            if (p.Length < offset + 40) return null;
            if (p[offset + 6] != 6) return null;             // extensões de cabeçalho não tratadas
            int payloadLen = BinaryPrimitives.ReadUInt16BigEndian(p[(offset + 4)..]);
            src = new IPAddress(p.Slice(offset + 8, 16));
            dst = new IPAddress(p.Slice(offset + 24, 16));
            tcpOffset = offset + 40;
            ipEnd = payloadLen == 0 ? p.Length : Math.Min(p.Length, tcpOffset + payloadLen);
        }
        else return null;

        if (ipEnd < tcpOffset + 20) return null;
        var tcp = p[tcpOffset..];
        ushort sport = BinaryPrimitives.ReadUInt16BigEndian(tcp);
        ushort dport = BinaryPrimitives.ReadUInt16BigEndian(tcp[2..]);
        uint   seq   = BinaryPrimitives.ReadUInt32BigEndian(tcp[4..]);
        int    dataOffset = (tcp[12] >> 4) * 4;
        byte   flags = tcp[13];
        int    payloadStart = tcpOffset + dataOffset;
        if (payloadStart > ipEnd) return null;

        return new TcpSegment(timestamp, new IPEndPoint(src, sport), new IPEndPoint(dst, dport), seq,
            Syn: (flags & 0x02) != 0, Fin: (flags & 0x01) != 0, Rst: (flags & 0x04) != 0,
            packet[payloadStart..ipEnd]);
    }
}
