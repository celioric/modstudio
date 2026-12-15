namespace ModStudio.Core.Protocol;

public enum PduLengthStatus
{
    /// <summary>O tamanho total do PDU é <see cref="PduLengthResult.Length"/>.</summary>
    Known,
    /// <summary>Faltam bytes para decidir; é preciso ter pelo menos <see cref="PduLengthResult.Length"/>.</summary>
    NeedMore,
    /// <summary>Função desconhecida ou formato sem tamanho dedutível.</summary>
    Unknown,
}

public readonly record struct PduLengthResult(PduLengthStatus Status, int Length)
{
    public static PduLengthResult Known(int n)    => new(PduLengthStatus.Known, n);
    public static PduLengthResult NeedMore(int n) => new(PduLengthStatus.NeedMore, n);
    public static readonly PduLengthResult Unknown = new(PduLengthStatus.Unknown, 0);
}

/// <summary>
/// Deduz o tamanho de um PDU a partir dos primeiros bytes. No RTU não há campo de
/// tamanho: o mestre usa isso para saber quando a resposta terminou sem esperar o
/// silêncio de 3,5 caracteres, e o sniffer usa para separar frames colados quando
/// o relógio do PC não enxerga o intervalo.
/// </summary>
public static class PduLength
{
    public static PduLengthResult Get(ReadOnlySpan<byte> pdu, PduDirection direction)
    {
        if (pdu.Length < 1) return PduLengthResult.NeedMore(1);
        byte fc = pdu[0];

        if ((fc & FunctionCodeInfo.ExceptionFlag) != 0)
            return direction == PduDirection.Response ? PduLengthResult.Known(2) : PduLengthResult.Unknown;

        return direction == PduDirection.Request ? Request(pdu, fc) : Response(pdu, fc);
    }

    private static PduLengthResult Request(ReadOnlySpan<byte> p, byte fc) => fc switch
    {
        0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x08 => PduLengthResult.Known(5),
        0x07 or 0x0B or 0x0C or 0x11                        => PduLengthResult.Known(1),
        0x0F or 0x10 => ByteCountAt(p, 5, 6),
        0x14 or 0x15 => ByteCountAt(p, 1, 2),
        0x16         => PduLengthResult.Known(7),
        0x17         => ByteCountAt(p, 9, 10),
        0x18         => PduLengthResult.Known(3),
        0x2B         => MeiRequest(p),
        _            => PduLengthResult.Unknown,
    };

    private static PduLengthResult Response(ReadOnlySpan<byte> p, byte fc) => fc switch
    {
        0x01 or 0x02 or 0x03 or 0x04 or 0x0C or 0x11 or 0x14 or 0x15 or 0x17 => ByteCountAt(p, 1, 2),
        0x05 or 0x06 or 0x08 or 0x0B or 0x0F or 0x10 => PduLengthResult.Known(5),
        0x07 => PduLengthResult.Known(2),
        0x16 => PduLengthResult.Known(7),
        0x18 => p.Length < 3 ? PduLengthResult.NeedMore(3) : PduLengthResult.Known(3 + ((p[1] << 8) | p[2])),
        0x2B => MeiResponse(p),
        _    => PduLengthResult.Unknown,
    };

    /// <summary>Tamanho = <paramref name="headerLen"/> + valor do byte em <paramref name="index"/>.</summary>
    private static PduLengthResult ByteCountAt(ReadOnlySpan<byte> p, int index, int headerLen) =>
        p.Length <= index ? PduLengthResult.NeedMore(index + 1) : PduLengthResult.Known(headerLen + p[index]);

    private static PduLengthResult MeiRequest(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2) return PduLengthResult.NeedMore(2);
        return p[1] == 0x0E ? PduLengthResult.Known(4) : PduLengthResult.Unknown;   // Read Device Identification
    }

    private static PduLengthResult MeiResponse(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2) return PduLengthResult.NeedMore(2);
        if (p[1] != 0x0E) return PduLengthResult.Unknown;
        // FC MEI Code Conformity More NextId NumObjects { Id Len Value[Len] }*
        if (p.Length < 7) return PduLengthResult.NeedMore(7);
        int count = p[6], pos = 7;
        for (int i = 0; i < count; i++)
        {
            if (p.Length < pos + 2) return PduLengthResult.NeedMore(pos + 2);
            pos += 2 + p[pos + 1];
        }
        return PduLengthResult.Known(pos);
    }
}
