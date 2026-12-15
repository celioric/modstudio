using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Tcp;

namespace ModStudio.Generator;

/// <summary>
/// Simula um mestre fazendo polling em vários escravos, com horários realistas
/// (tempo de transmissão pela taxa serial, atraso do escravo, intervalo de polling)
/// e falhas sorteadas conforme <see cref="GeneratorOptions"/>.
/// </summary>
public sealed class TrafficGenerator
{
    private readonly GeneratorOptions _o;
    private readonly FrameGenerator   _gen;
    private readonly RtuTiming        _timing;
    private DateTime _now;
    private ushort   _tid;
    private int      _transaction;

    public TrafficGenerator(GeneratorOptions options)
    {
        _o = options;
        _gen = new FrameGenerator(options.Seed);
        _timing = RtuTiming.From(options.Serial);
        _now = options.StartTime;
    }

    public RtuTiming Timing => _timing;

    /// <summary>Gera <paramref name="transactions"/> transações (pedido + resposta, ou só pedido em timeout/broadcast).</summary>
    public IEnumerable<GeneratedTelegram> Generate(int transactions)
    {
        var rnd = _gen.Random;
        for (int t = 0; t < transactions; t++)
        {
            _transaction++;

            if (_o.Transport == TransportKind.Rtu && rnd.NextDouble() < _o.NoiseRate)
            {
                var noise = _gen.Noise();
                yield return Emit(noise, null, null, InjectedFault.Noise);
                _now += _o.PollInterval;
            }

            byte unit = _o.UnitIds[rnd.Next(_o.UnitIds.Count)];
            var request = _gen.RandomRequest();
            ushort tid = ++_tid;
            yield return Emit(Encode(unit, tid, request), unit, PduDirection.Request, InjectedFault.None, tid);

            var fault = DrawFault(rnd, request);
            if (fault == InjectedFault.NoResponse)
            {
                _now += _o.ResponseTimeout + _o.PollInterval;
                continue;
            }

            _now += _o.MinResponseDelay + (_o.MaxResponseDelay - _o.MinResponseDelay) * rnd.NextDouble();

            var response = fault switch
            {
                InjectedFault.Exception      => _gen.ExceptionFor(request),
                InjectedFault.WrongByteCount => _gen.WrongByteCountFor(request),
                _                            => _gen.ResponseFor(request),
            };
            byte[] raw = Encode(unit, tid, response);
            if (fault == InjectedFault.CrcError)  raw = _gen.CorruptByte(raw);
            if (fault == InjectedFault.Truncated) raw = _gen.Truncate(raw);
            yield return Emit(raw, unit, PduDirection.Response, fault, tid);

            _now += _o.PollInterval;
        }
    }

    private InjectedFault DrawFault(Random rnd, ModbusPdu request)
    {
        double x = rnd.NextDouble();
        if ((x -= _o.ExceptionRate) < 0) return InjectedFault.Exception;
        if ((x -= _o.NoResponseRate) < 0) return InjectedFault.NoResponse;
        if (_o.Transport == TransportKind.Rtu && (x -= _o.CrcErrorRate) < 0) return InjectedFault.CrcError;
        if ((x -= _o.TruncatedRate) < 0) return InjectedFault.Truncated;
        if (request.Function is FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters &&
            (x -= _o.WrongByteCountRate) < 0) return InjectedFault.WrongByteCount;
        return InjectedFault.None;
    }

    private byte[] Encode(byte unit, ushort tid, ModbusPdu pdu) =>
        _o.Transport == TransportKind.Rtu ? RtuFrame.Encode(unit, pdu) : TcpFrame.Encode(tid, unit, pdu);

    private GeneratedTelegram Emit(byte[] raw, byte? unit, PduDirection? dir, InjectedFault fault, ushort? tid = null)
    {
        DateTime start = _now;
        // Horário do último byte: no RTU conta o tempo de transmissão na linha.
        DateTime end = _o.Transport == TransportKind.Rtu ? start + _timing.TransmissionTime(raw.Length - 1) : start;
        _now = end + (_o.Transport == TransportKind.Rtu ? _timing.CharacterTime : TimeSpan.Zero);
        return new GeneratedTelegram
        {
            Start = start, End = end, Transport = _o.Transport, Direction = dir, Raw = raw, UnitId = unit,
            TransactionId = _o.Transport == TransportKind.Tcp ? tid : null, Fault = fault, Transaction = _transaction,
        };
    }

    /// <summary>
    /// Converte telegramas RTU no que a porta serial do PC entregaria: blocos de bytes
    /// com horário de chegada, partidos em pedaços aleatórios (até <paramref name="maxChunk"/>
    /// bytes) e, se <paramref name="mergeWithin"/> > 0, juntando frames que chegam mais
    /// próximos que isso num só bloco (como faz o buffer de um conversor USB).
    /// </summary>
    public static IEnumerable<(byte[] Data, DateTime Timestamp)> ToSerialChunks(
        IEnumerable<GeneratedTelegram> telegrams, RtuTiming timing, int seed = 1, int maxChunk = 16, TimeSpan mergeWithin = default)
    {
        var rnd = new Random(seed);
        var pending = new List<byte>();
        DateTime pendingEnd = default;

        foreach (var t in telegrams)
        {
            if (pending.Count > 0 && t.Start - pendingEnd > mergeWithin)
            {
                foreach (var c in Split(pending, pendingEnd, timing, rnd, maxChunk)) yield return c;
                pending.Clear();
            }
            pending.AddRange(t.Raw);
            pendingEnd = t.End;
        }
        if (pending.Count > 0)
            foreach (var c in Split(pending, pendingEnd, timing, rnd, maxChunk)) yield return c;
    }

    private static IEnumerable<(byte[], DateTime)> Split(List<byte> bytes, DateTime lastByteTime, RtuTiming timing, Random rnd, int maxChunk)
    {
        int pos = 0;
        while (pos < bytes.Count)
        {
            int n = Math.Min(rnd.Next(1, maxChunk + 1), bytes.Count - pos);
            int remainingAfter = bytes.Count - pos - n;
            // Bytes contíguos na linha: o último deste bloco chega 'remainingAfter' caracteres antes do fim.
            yield return (bytes.GetRange(pos, n).ToArray(), lastByteTime - timing.CharacterTime * remainingAfter);
            pos += n;
        }
    }
}
