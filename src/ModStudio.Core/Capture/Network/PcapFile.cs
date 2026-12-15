using System.Buffers.Binary;

namespace ModStudio.Core.Capture.Network;

public sealed record PcapPacket(DateTime Timestamp, uint LinkType, byte[] Data, int OriginalLength);

/// <summary>
/// Leitura e escrita de pcap clássico (o que Wireshark, tcpdump e Npcap gravam por
/// padrão em ".pcap"). Lê micro e nanossegundos, little e big-endian. pcapng não é
/// lido aqui: salve como "pcap" no Wireshark.
/// </summary>
public static class PcapFile
{
    private const uint MagicMicro = 0xA1B2C3D4;
    private const uint MagicNano  = 0xA1B23C4D;

    public static IEnumerable<PcapPacket> Read(Stream s)
    {
        var header = new byte[24];
        ReadExact(s, header, "cabeçalho do arquivo");
        uint magicLe = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint magicBe = BinaryPrimitives.ReadUInt32BigEndian(header);
        bool le; bool nano;
        if (magicLe is MagicMicro or MagicNano) { le = true; nano = magicLe == MagicNano; }
        else if (magicBe is MagicMicro or MagicNano) { le = false; nano = magicBe == MagicNano; }
        else if (magicLe == 0x0A0D0D0A) throw new FormatException("Arquivo pcapng: salve como pcap (Wireshark: Arquivo › Salvar como › pcap).");
        else throw new FormatException("Não é um arquivo pcap.");

        uint U32(ReadOnlySpan<byte> b) => le ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
        uint linkType = U32(header.AsSpan(20)) & 0x0FFFFFFF;

        var rec = new byte[16];
        while (true)
        {
            int got = ReadUpTo(s, rec);
            if (got == 0) yield break;
            if (got < 16) throw new FormatException("Arquivo pcap truncado no cabeçalho de um pacote.");
            uint sec = U32(rec), frac = U32(rec.AsSpan(4)), incl = U32(rec.AsSpan(8)), orig = U32(rec.AsSpan(12));
            if (incl > 256 * 1024) throw new FormatException($"Pacote de {incl} bytes: arquivo corrompido?");
            var data = new byte[incl];
            ReadExact(s, data, "pacote");
            var ts = DateTime.UnixEpoch.AddSeconds(sec).AddTicks(nano ? frac / 100 : frac * 10L);
            yield return new PcapPacket(ts, linkType, data, (int)orig);
        }
    }

    /// <summary>Escritor de pcap (microssegundos, little-endian). Um tipo de enlace por arquivo.</summary>
    public sealed class Writer : IDisposable
    {
        private readonly Stream _s;
        private readonly bool _leaveOpen;
        public uint LinkType { get; }

        public Writer(Stream s, uint linkType, bool leaveOpen = false)
        {
            _s = s; _leaveOpen = leaveOpen; LinkType = linkType;
            var h = new byte[24];
            BinaryPrimitives.WriteUInt32LittleEndian(h, MagicMicro);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), 65535);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(20), linkType);
            _s.Write(h);
        }

        public void Write(DateTime timestampUtc, ReadOnlySpan<byte> data)
        {
            var since = timestampUtc - DateTime.UnixEpoch;
            long micros = since.Ticks / 10;
            var r = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(r, (uint)(micros / 1_000_000));
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(4), (uint)(micros % 1_000_000));
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(8), (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(12), (uint)data.Length);
            _s.Write(r);
            _s.Write(data);
        }

        public void Dispose()
        {
            _s.Flush();
            if (!_leaveOpen) _s.Dispose();
        }
    }

    private static int ReadUpTo(Stream s, byte[] buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = s.Read(buf, got, buf.Length - got);
            if (n == 0) break;
            got += n;
        }
        return got;
    }

    private static void ReadExact(Stream s, byte[] buf, string what)
    {
        if (ReadUpTo(s, buf) != buf.Length) throw new FormatException($"Arquivo pcap truncado ({what}).");
    }
}
