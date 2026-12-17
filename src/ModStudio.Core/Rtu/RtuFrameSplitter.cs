using ModStudio.Core.Protocol;

namespace ModStudio.Core.Rtu;

/// <summary>
/// Separa o fluxo de bytes de um barramento RTU em frames.
/// <para>
/// Usa dois critérios juntos. (1) Silêncio: um intervalo maior que
/// <see cref="SilenceThreshold"/> fecha o frame, como a norma manda. (2) Tamanho:
/// quando o formato da função permite deduzir o tamanho e o CRC confere, o frame
/// fecha na hora. O segundo critério existe porque no Windows (e com conversores
/// USB-serial) os bytes chegam em blocos com 1–16 ms de atraso: o silêncio de
/// 3,5 caracteres a 115200 bps (1,75 ms) não é visível e frames colados chegam no
/// mesmo bloco.
/// </para>
/// Não é thread-safe: alimente de uma única thread (a de leitura da porta).
/// </summary>
public sealed class RtuFrameSplitter
{
    private readonly List<byte>     _buf   = new(RtuFrame.MaxLength);
    private readonly List<DateTime> _times = new(RtuFrame.MaxLength);
    private readonly List<string>   _pendingErrors = [];
    private DateTime? _lastByteTime;
    private DateTime? _lastFrameEnd;

    public RtuFrameSplitter(RtuTiming timing, TimeSpan? silenceThreshold = null)
    {
        Timing = timing;
        SilenceThreshold = silenceThreshold ?? timing.T35;
    }

    public RtuTiming Timing           { get; }
    /// <summary>Silêncio que fecha um frame. Padrão t3,5; com conversor USB costuma ser
    /// preciso subir para alguns milissegundos.</summary>
    public TimeSpan  SilenceThreshold { get; }

    /// <summary>
    /// Confere os tempos da norma: silêncio maior que t1,5 dentro do frame e menor
    /// que t3,5 entre frames viram erro no frame. Só faz sentido com horários precisos
    /// (hardware dedicado ou dados gerados); com a serial do PC dá falso positivo.
    /// </summary>
    public bool StrictTiming { get; init; }

    /// <summary>
    /// Tolerância extra de silêncio quando os bytes pendentes são o começo de um frame
    /// cujo formato pede mais bytes. Conversores USB-serial às vezes entregam o resto
    /// do frame vários milissegundos depois; sem isso o frame seria partido em dois
    /// com CRC errado. Zero desliga.
    /// </summary>
    public TimeSpan IncompleteFrameGrace { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>Bytes recebidos que ainda não formaram frame.</summary>
    public int PendingBytes => _buf.Count;

    /// <summary>
    /// Entrega um bloco lido da porta. <paramref name="timestamp"/> é o horário do
    /// <b>último</b> byte do bloco; o dos anteriores é estimado pelo tempo de caractere.
    /// </summary>
    public IReadOnlyList<RtuRawFrame> Push(ReadOnlySpan<byte> data, DateTime timestamp)
    {
        var output = new List<RtuRawFrame>();
        if (data.IsEmpty) return output;

        var charTime = Timing.CharacterTime;
        DateTime firstTime = timestamp - charTime * (data.Length - 1);
        if (_lastByteTime is DateTime last && firstTime < last + charTime)
            firstTime = last + charTime;   // o relógio do PC não respeita a linha; não deixa os horários voltarem

        if (_buf.Count > 0 && _lastByteTime is DateTime prev)
        {
            TimeSpan gap = firstTime - prev - charTime;
            if (gap >= SilenceLimit())
                FlushSegment(output, FrameBoundary.Silence);
            else if (StrictTiming && gap > Timing.T15)
                _pendingErrors.Add($"Silêncio de {gap.TotalMilliseconds:0.###} ms dentro do frame (t1,5 = {Timing.T15.TotalMilliseconds:0.###} ms).");
        }

        for (int i = 0; i < data.Length; i++)
        {
            _buf.Add(data[i]);
            _times.Add(firstTime + charTime * i);
        }
        _lastByteTime = _times[^1];

        ExtractByLength(output);
        while (_buf.Count > RtuFrame.MaxLength)
            Emit(output, RtuFrame.MaxLength, FrameBoundary.Forced, null, "Mais de 256 bytes sem silêncio: frame cortado.");
        return output;
    }

    /// <summary>
    /// Chame periodicamente (ex.: no timeout de leitura): fecha o frame pendente se
    /// já passou o silêncio desde o último byte.
    /// </summary>
    public IReadOnlyList<RtuRawFrame> Poll(DateTime now)
    {
        var output = new List<RtuRawFrame>();
        if (_buf.Count > 0 && _lastByteTime is DateTime last && now - last >= SilenceLimit())
            FlushSegment(output, FrameBoundary.Silence);
        return output;
    }

    /// <summary>Fecha o que estiver pendente (fim da captura).</summary>
    public IReadOnlyList<RtuRawFrame> Flush()
    {
        var output = new List<RtuRawFrame>();
        FlushSegment(output, FrameBoundary.Forced);
        return output;
    }

    public void Reset()
    {
        _buf.Clear(); _times.Clear(); _pendingErrors.Clear();
        _lastByteTime = null; _lastFrameEnd = null;
    }

    // ── Separação ────────────────────────────────────────────────────────────

    /// <summary>Silêncio que fecha o frame pendente agora: maior se ele está claramente incompleto.</summary>
    private TimeSpan SilenceLimit()
    {
        if (IncompleteFrameGrace <= TimeSpan.Zero || _buf.Count == 0) return SilenceThreshold;
        // Menos que o frame mínimo nunca é frame: conversores USB (latency timer do FTDI,
        // 16 ms) costumam entregar o 1º byte sozinho e o resto depois.
        if (_buf.Count < RtuFrame.MinLength) return SilenceThreshold + IncompleteFrameGrace;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        return ExpectsMore(span, PduDirection.Request) || ExpectsMore(span, PduDirection.Response)
            ? SilenceThreshold + IncompleteFrameGrace
            : SilenceThreshold;
    }

    private static bool ExpectsMore(ReadOnlySpan<byte> buf, PduDirection dir)
    {
        var r = PduLength.Get(buf[1..], dir);
        return r.Status switch
        {
            PduLengthStatus.NeedMore => true,
            PduLengthStatus.Known    => 1 + r.Length + 2 > buf.Length && 1 + r.Length + 2 <= RtuFrame.MaxLength,
            _                        => false,
        };
    }

    /// <summary>Retira do início do buffer frames completos com CRC válido.</summary>
    private void ExtractByLength(List<RtuRawFrame> output)
    {
        while (_buf.Count >= RtuFrame.MinLength && TryMatchAtStart(out int n, out var dir))
            Emit(output, n, FrameBoundary.Length, dir);
    }

    /// <summary>Fim do segmento por silêncio: separa o que der e o resto vira frame inválido.</summary>
    private void FlushSegment(List<RtuRawFrame> output, FrameBoundary boundary)
    {
        while (_buf.Count > 0)
        {
            if (TryMatchAtStart(out int n, out var dir) || TryMatchByCrcScan(out n))
            {
                // Se o frame encaixado é tudo que sobrou, ele de fato terminou no silêncio.
                Emit(output, n, n == _buf.Count ? boundary : FrameBoundary.Length, dir);
                continue;
            }

            // Lixo seguido de um frame bom no mesmo segmento (ex.: frame truncado colado
            // no seguinte): separa o lixo e deixa o frame bom para a próxima volta.
            int len = FindNextFrameOffset() ?? _buf.Count;
            string err = len < RtuFrame.MinLength
                ? $"Fragmento de {len} byte(s): menor que o frame mínimo (4)."
                : $"CRC inválido: recebido 0x{(_buf[len - 2] | _buf[len - 1] << 8):X4}, calculado 0x{Crc16.Compute(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf)[..(len - 2)]):X4}.";
            Emit(output, len, boundary, null, err);
        }
    }

    private bool TryMatchAtStart(out int length, out PduDirection? direction)
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        int? req = Candidate(span, PduDirection.Request);
        int? rsp = Candidate(span, PduDirection.Response);

        if (req is int a && rsp is int b)
        {
            length = Math.Min(a, b);
            direction = a == b ? null : (a < b ? PduDirection.Request : PduDirection.Response);
            return true;
        }
        if (req is int r) { length = r; direction = PduDirection.Request;  return true; }
        if (rsp is int s) { length = s; direction = PduDirection.Response; return true; }
        length = 0; direction = null;
        return false;
    }

    /// <summary>Tamanho do frame se o formato o define, os bytes já chegaram e o CRC confere.</summary>
    private static int? Candidate(ReadOnlySpan<byte> buf, PduDirection dir)
    {
        if (buf.Length < 2) return null;
        var r = PduLength.Get(buf[1..], dir);
        if (r.Status != PduLengthStatus.Known) return null;
        int n = 1 + r.Length + 2;
        if (n > RtuFrame.MaxLength || n > buf.Length) return null;
        return Crc16.Check(buf[..n]) ? n : null;
    }

    /// <summary>Posição (> 0) onde começa um frame reconhecível pelo tamanho com CRC válido.</summary>
    private int? FindNextFrameOffset()
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        for (int k = 1; k + RtuFrame.MinLength <= span.Length; k++)
        {
            var rest = span[k..];
            if (Candidate(rest, PduDirection.Request) is not null || Candidate(rest, PduDirection.Response) is not null)
                return k;
        }
        return null;
    }

    /// <summary>Último recurso (função desconhecida): menor prefixo com CRC válido.</summary>
    private bool TryMatchByCrcScan(out int length)
    {
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        int max = Math.Min(span.Length, RtuFrame.MaxLength);
        for (int n = RtuFrame.MinLength; n <= max; n++)
        {
            if (Crc16.Check(span[..n])) { length = n; return true; }
        }
        length = 0;
        return false;
    }

    private void Emit(List<RtuRawFrame> output, int count, FrameBoundary boundary, PduDirection? dir, string? error = null)
    {
        var bytes = _buf.GetRange(0, count).ToArray();
        DateTime start = _times[0], end = _times[count - 1];
        _buf.RemoveRange(0, count);
        _times.RemoveRange(0, count);

        var errors = new List<string>(_pendingErrors);
        _pendingErrors.Clear();
        if (error is not null) errors.Add(error);

        TimeSpan? gap = _lastFrameEnd is DateTime prevEnd ? start - prevEnd - Timing.CharacterTime : null;
        if (StrictTiming && gap is TimeSpan g && g < Timing.T35)
            errors.Add($"Silêncio entre frames de {g.TotalMilliseconds:0.###} ms (t3,5 = {Timing.T35.TotalMilliseconds:0.###} ms).");
        _lastFrameEnd = end;

        output.Add(new RtuRawFrame
        {
            Bytes = bytes, Start = start, End = end, Boundary = boundary,
            GapBefore = gap, DirectionHint = dir, Errors = errors,
        });
    }
}
