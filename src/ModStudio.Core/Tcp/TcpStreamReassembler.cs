using ModStudio.Core.Protocol;

namespace ModStudio.Core.Tcp;

/// <summary>Um ADU retirado do fluxo TCP, ou bytes descartados por não formarem ADU válido.</summary>
public sealed record TcpStreamItem
{
    public required byte[]   Bytes     { get; init; }
    /// <summary>Horário do segmento que trouxe o primeiro byte.</summary>
    public required DateTime Timestamp { get; init; }
    /// <summary>Horário do segmento que completou o ADU.</summary>
    public required DateTime CompletedAt { get; init; }
    public TcpFrame?         Frame     { get; init; }
    /// <summary>Preenchido quando <see cref="Frame"/> é nulo: por que os bytes foram descartados.</summary>
    public string?           Error     { get; init; }

    public override string ToString() => $"{Timestamp:HH:mm:ss.ffffff}  {Hex.Format(Bytes)}{(Error is null ? "" : "  ! " + Error)}";
}

/// <summary>
/// Remonta ADUs Modbus TCP a partir dos segmentos de UM sentido de UMA conexão
/// (o TCP não preserva fronteiras: um ADU pode vir em vários segmentos e vários ADUs
/// num só). Se o cabeçalho ficar inválido, descarta byte a byte até reencontrar um
/// cabeçalho plausível, informando o lixo descartado.
/// </summary>
public sealed class TcpStreamReassembler
{
    private readonly List<byte>     _buf = new(512);
    private readonly List<DateTime> _segTimes = [];   // horário de cada byte (do segmento que o trouxe)
    private readonly List<byte>     _garbage = [];
    private DateTime                _garbageTime;

    public int PendingBytes => _buf.Count;

    public IReadOnlyList<TcpStreamItem> Push(ReadOnlySpan<byte> segment, DateTime timestamp)
    {
        foreach (byte b in segment) { _buf.Add(b); _segTimes.Add(timestamp); }
        var output = new List<TcpStreamItem>();

        while (_buf.Count >= MbapHeader.Size)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
            var h = MbapHeader.Read(span);
            if (h.Validate() is not null)
            {
                if (_garbage.Count == 0) _garbageTime = _segTimes[0];
                _garbage.Add(_buf[0]);
                _buf.RemoveAt(0); _segTimes.RemoveAt(0);
                continue;
            }
            if (_buf.Count < h.FrameLength) break;

            FlushGarbage(output, _segTimes[0]);
            var raw = span[..h.FrameLength].ToArray();
            DateTime first = _segTimes[0], last = _segTimes[h.FrameLength - 1];
            _buf.RemoveRange(0, h.FrameLength); _segTimes.RemoveRange(0, h.FrameLength);
            output.Add(new TcpStreamItem { Bytes = raw, Timestamp = first, CompletedAt = last, Frame = TcpFrame.Parse(raw) });
        }
        return output;
    }

    /// <summary>Fim do fluxo (conexão fechada): o que sobrou vira item com erro.</summary>
    public IReadOnlyList<TcpStreamItem> Flush()
    {
        var output = new List<TcpStreamItem>();
        if (_buf.Count > 0)
        {
            if (_garbage.Count == 0) _garbageTime = _segTimes[0];
            _garbage.AddRange(_buf);
            _buf.Clear(); _segTimes.Clear();
        }
        FlushGarbage(output, _garbageTime, "ADU incompleto no fim do fluxo.");
        return output;
    }

    private void FlushGarbage(List<TcpStreamItem> output, DateTime completedAt, string? reason = null)
    {
        if (_garbage.Count == 0) return;
        output.Add(new TcpStreamItem
        {
            Bytes = _garbage.ToArray(), Timestamp = _garbageTime, CompletedAt = completedAt,
            Error = reason ?? $"{_garbage.Count} byte(s) descartados: cabeçalho MBAP inválido.",
        });
        _garbage.Clear();
    }
}
