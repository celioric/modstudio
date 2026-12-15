using System.Net;
using ModStudio.Core.Protocol;
using ModStudio.Core.Tcp;

namespace ModStudio.Core.Capture.Network;

/// <summary>
/// Acompanha conexões TCP capturadas e transforma o payload em telegramas Modbus.
/// Cada sentido de cada conexão tem seu remontador. Retransmissões (sequência já
/// vista) são descartadas; segmentos fora de ordem esperam o buraco ser preenchido.
/// O lado servidor é o que usa uma das <see cref="ServerPorts"/> (padrão 502): dele
/// saem respostas, para ele vão pedidos.
/// </summary>
public sealed class TcpFlowTracker
{
    private sealed class Direction
    {
        public readonly TcpStreamReassembler Reassembler = new();
        public uint? NextSeq;
        public readonly SortedDictionary<uint, TcpSegment> OutOfOrder = [];
    }

    private sealed class Flow
    {
        public required string Channel;
        public required IPEndPoint Server;
        public readonly Direction ToServer = new();
        public readonly Direction ToClient = new();
    }

    private readonly Dictionary<(IPEndPoint, IPEndPoint), Flow> _flows = [];
    private long _seq;

    public TcpFlowTracker(IEnumerable<int>? serverPorts = null) =>
        ServerPorts = new HashSet<int>(serverPorts ?? [502]);

    public ISet<int> ServerPorts { get; }

    /// <summary>Limite de segmentos guardados à espera de um buraco ser preenchido.</summary>
    public int MaxOutOfOrderSegments { get; init; } = 64;

    public int ActiveFlows => _flows.Count;

    public IReadOnlyList<Telegram> Process(TcpSegment s)
    {
        bool toServer = ServerPorts.Contains(s.Destination.Port);
        bool fromServer = ServerPorts.Contains(s.Source.Port);
        if (!toServer && !fromServer) return [];
        if (toServer && fromServer) toServer = s.Destination.Port <= s.Source.Port;   // os dois em 502: escolhe um

        var server = toServer ? s.Destination : s.Source;
        var client = toServer ? s.Source : s.Destination;
        var key = (client, server);
        if (!_flows.TryGetValue(key, out var flow))
            _flows[key] = flow = new Flow { Channel = $"{client} ↔ {server}", Server = server };

        var dir = toServer ? flow.ToServer : flow.ToClient;
        var output = new List<Telegram>();

        if (s.Syn) { dir.NextSeq = s.Sequence + 1; dir.OutOfOrder.Clear(); }
        if (!s.Payload.IsEmpty) Accept(flow, dir, toServer, s, output);

        if (s.Rst || s.Fin)
        {
            foreach (var it in dir.Reassembler.Flush()) output.Add(ToTelegram(flow, toServer, it, s.Source, s.Destination));
            if (s.Rst) _flows.Remove(key);
        }
        return output;
    }

    private void Accept(Flow flow, Direction dir, bool toServer, TcpSegment s, List<Telegram> output)
    {
        // Captura que começou no meio da conexão: adota a primeira sequência vista.
        dir.NextSeq ??= s.Sequence;

        int diff = unchecked((int)(s.Sequence - dir.NextSeq.Value));
        if (diff < 0)
        {
            // Retransmissão (total ou parcial).
            int skip = -diff;
            if (skip >= s.Payload.Length) return;
            s = s with { Sequence = dir.NextSeq.Value, Payload = s.Payload[skip..] };
        }
        else if (diff > 0)
        {
            if (dir.OutOfOrder.Count < MaxOutOfOrderSegments) dir.OutOfOrder[s.Sequence] = s;
            else
            {
                // Perdemos bytes de vez: recomeça a partir daqui, avisando.
                foreach (var it in dir.Reassembler.Flush()) output.Add(ToTelegram(flow, toServer, it, s.Source, s.Destination));
                dir.OutOfOrder.Clear();
                dir.NextSeq = s.Sequence;
                Deliver(flow, dir, toServer, s, output);
            }
            return;
        }

        Deliver(flow, dir, toServer, s, output);
        while (dir.OutOfOrder.Count > 0)
        {
            var first = dir.OutOfOrder.First();
            int d = unchecked((int)(first.Key - dir.NextSeq.Value));
            if (d > 0) break;
            dir.OutOfOrder.Remove(first.Key);
            var seg = first.Value;
            if (d < 0)
            {
                if (-d >= seg.Payload.Length) continue;
                seg = seg with { Sequence = dir.NextSeq.Value, Payload = seg.Payload[(-d)..] };
            }
            Deliver(flow, dir, toServer, seg, output);
        }
    }

    private void Deliver(Flow flow, Direction dir, bool toServer, TcpSegment s, List<Telegram> output)
    {
        dir.NextSeq = unchecked(s.Sequence + (uint)s.Payload.Length);
        foreach (var it in dir.Reassembler.Push(s.Payload.Span, s.Timestamp))
            output.Add(ToTelegram(flow, toServer, it, s.Source, s.Destination));
    }

    private Telegram ToTelegram(Flow flow, bool toServer, TcpStreamItem item, IPEndPoint src, IPEndPoint dst) =>
        Telegram.FromTcp(item, TelegramSource.Captured, toServer ? PduDirection.Request : PduDirection.Response,
                         $"{src} → {dst}", ++_seq) with { Channel = flow.Channel };

    /// <summary>Fim da captura: ADUs incompletos viram telegramas com erro.</summary>
    public IReadOnlyList<Telegram> Flush()
    {
        var output = new List<Telegram>();
        foreach (var f in _flows.Values)
        {
            foreach (var it in f.ToServer.Reassembler.Flush()) output.Add(ToTelegram(f, true, it, f.Server, f.Server));
            foreach (var it in f.ToClient.Reassembler.Flush()) output.Add(ToTelegram(f, false, it, f.Server, f.Server));
        }
        _flows.Clear();
        return output;
    }
}
