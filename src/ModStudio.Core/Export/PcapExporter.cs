using System.Buffers.Binary;
using System.Net;
using ModStudio.Core.Capture;
using ModStudio.Core.Capture.Network;

namespace ModStudio.Core.Export;

/// <summary>
/// Exporta telegramas em pcap para abrir no Wireshark.
/// <list type="bullet">
///   <item>TCP: cada ADU vira um pacote Ethernet/IPv4/TCP com os endereços da conexão
///   (quando o telegrama não tem endereço conhecido, usa 10.0.0.1 → 10.0.0.2:502).
///   Os números de sequência são coerentes, então o Wireshark decodifica como Modbus/TCP.</item>
///   <item>RTU: cada frame vai cru com DLT User 0 (147). No Wireshark: Preferências ›
///   Protocolos › DLT_USER › User 0 = "mbrtu".</item>
/// </list>
/// </summary>
public static class PcapExporter
{
    public static int ExportRtu(Stream output, IEnumerable<Telegram> telegrams)
    {
        using var w = new PcapFile.Writer(output, LinkType.User0, leaveOpen: true);
        int n = 0;
        foreach (var t in telegrams.Where(t => t.Transport == TransportKind.Rtu))
        {
            w.Write(t.Timestamp, t.Raw);
            n++;
        }
        return n;
    }

    public static int ExportTcp(Stream output, IEnumerable<Telegram> telegrams)
    {
        using var w = new PcapFile.Writer(output, LinkType.Ethernet, leaveOpen: true);
        var seqs = new Dictionary<(IPEndPoint, IPEndPoint), uint>();
        int n = 0;
        foreach (var t in telegrams.Where(t => t.Transport == TransportKind.Tcp))
        {
            var (src, dst) = Endpoints(t);
            uint seq = seqs.GetValueOrDefault((src, dst), 1000u);
            uint ack = seqs.GetValueOrDefault((dst, src), 1000u);
            w.Write(t.Timestamp, BuildPacket(src, dst, seq, ack, t.Raw));
            seqs[(src, dst)] = unchecked(seq + (uint)t.Raw.Length);
            n++;
        }
        return n;
    }

    private static readonly IPEndPoint DefaultClient = new(IPAddress.Parse("10.0.0.1"), 49152);
    private static readonly IPEndPoint DefaultServer = new(IPAddress.Parse("10.0.0.2"), 502);

    /// <summary>Lê "a:p → b:q" de <see cref="Telegram.Endpoint"/>.</summary>
    private static (IPEndPoint, IPEndPoint) Endpoints(Telegram t)
    {
        var parts = t.Endpoint?.Split('→', StringSplitOptions.TrimEntries);
        if (parts is { Length: 2 } && IPEndPoint.TryParse(parts[0], out var a) && IPEndPoint.TryParse(parts[1], out var b) &&
            a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && b.AddressFamily == a.AddressFamily)
        {
            // O mestre grava "local → remoto" nos dois sentidos: no que ele recebe, a origem é o remoto.
            return t.Source == TelegramSource.MasterRx ? (b, a) : (a, b);
        }
        return t.Direction == Protocol.PduDirection.Response ? (DefaultServer, DefaultClient) : (DefaultClient, DefaultServer);
    }

    private static byte[] BuildPacket(IPEndPoint src, IPEndPoint dst, uint seq, uint ack, ReadOnlySpan<byte> payload)
    {
        const int eth = 14, ip = 20, tcp = 20;
        var p = new byte[eth + ip + tcp + payload.Length];
        // Ethernet: MACs locais administrados, derivados do IP para ficarem estáveis.
        Mac(src.Address).CopyTo(p.AsSpan(6));
        Mac(dst.Address).CopyTo(p.AsSpan(0));
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(12), 0x0800);

        var iph = p.AsSpan(eth, ip);
        iph[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(iph[2..], (ushort)(ip + tcp + payload.Length));
        iph[6] = 0x40;            // Don't Fragment
        iph[8] = 64;              // TTL
        iph[9] = 6;               // TCP
        src.Address.GetAddressBytes().CopyTo(iph[12..]);
        dst.Address.GetAddressBytes().CopyTo(iph[16..]);
        BinaryPrimitives.WriteUInt16BigEndian(iph[10..], Checksum(iph));

        var tcph = p.AsSpan(eth + ip, tcp);
        BinaryPrimitives.WriteUInt16BigEndian(tcph, (ushort)src.Port);
        BinaryPrimitives.WriteUInt16BigEndian(tcph[2..], (ushort)dst.Port);
        BinaryPrimitives.WriteUInt32BigEndian(tcph[4..], seq);
        BinaryPrimitives.WriteUInt32BigEndian(tcph[8..], ack);
        tcph[12] = 0x50;          // 20 bytes de cabeçalho
        tcph[13] = 0x18;          // PSH + ACK
        BinaryPrimitives.WriteUInt16BigEndian(tcph[14..], 65535);
        payload.CopyTo(p.AsSpan(eth + ip + tcp));

        // Checksum do TCP com pseudo-cabeçalho, para o Wireshark não marcar erro.
        var pseudo = new byte[12 + tcp + payload.Length];
        src.Address.GetAddressBytes().CopyTo(pseudo, 0);
        dst.Address.GetAddressBytes().CopyTo(pseudo, 4);
        pseudo[9] = 6;
        BinaryPrimitives.WriteUInt16BigEndian(pseudo.AsSpan(10), (ushort)(tcp + payload.Length));
        p.AsSpan(eth + ip).CopyTo(pseudo.AsSpan(12));
        BinaryPrimitives.WriteUInt16BigEndian(tcph[16..], Checksum(pseudo));
        return p;
    }

    private static byte[] Mac(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return [0x02, 0x00, b[0], b[1], b[2], b[3]];
    }

    internal static ushort Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        for (; i + 1 < data.Length; i += 2) sum += (uint)(data[i] << 8 | data[i + 1]);
        if (i < data.Length) sum += (uint)(data[i] << 8);
        while (sum >> 16 != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }
}
