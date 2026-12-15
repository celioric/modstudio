using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Analysis;

/// <summary>
/// Liga cada pedido à sua resposta e classifica a transação.
/// <list type="bullet">
///   <item>RTU: um pedido pendente por canal (porta). A resposta é o próximo frame do
///   mesmo escravo e função. Sem sentido conhecido, o sentido é deduzido pelo contexto
///   (há pedido pendente?) e pelo formato.</item>
///   <item>TCP: pendentes por canal + Transaction ID, então vários pedidos em voo
///   numa mesma conexão são casados corretamente.</item>
/// </list>
/// Alimente em ordem de horário. Chame <see cref="Tick"/> periodicamente (ou no fim)
/// para que pedidos sem resposta virem Timeout. Não é thread-safe.
/// </summary>
public sealed class TelegramAnalyzer
{
    private readonly Dictionary<string, Transaction> _rtuPending = [];
    private readonly Dictionary<(string, ushort), Transaction> _tcpPending = [];
    private long _nextId;

    public TelegramAnalyzer(AnalyzerOptions? options = null) => Options = options ?? new AnalyzerOptions();

    public AnalyzerOptions    Options    { get; }
    public AnalyzerStatistics Statistics { get; } = new();

    /// <summary>Cada telegrama, depois de analisado.</summary>
    public event Action<AnalyzedTelegram>? TelegramAnalyzed;
    /// <summary>Transação encerrada (com resposta, timeout, broadcast ou resposta órfã).</summary>
    public event Action<Transaction>?      TransactionCompleted;

    public AnalyzedTelegram Process(Telegram t)
    {
        Tick(t.Timestamp);
        var result = t.Transport == TransportKind.Rtu ? ProcessRtu(t) : ProcessTcp(t);
        Statistics.AddTelegram(result);
        TelegramAnalyzed?.Invoke(result);
        return result;
    }

    /// <summary>Encerra por timeout os pedidos mais antigos que <see cref="AnalyzerOptions.ResponseTimeout"/>.</summary>
    public void Tick(DateTime now)
    {
        foreach (var (k, tr) in _rtuPending.ToList())
            if (now - (tr.Request!.EndTimestamp ?? tr.Request.Timestamp) > Options.ResponseTimeout)
            { _rtuPending.Remove(k); Close(tr, TransactionStatus.Timeout, $"Sem resposta em {Options.ResponseTimeout.TotalMilliseconds:0} ms."); }
        foreach (var (k, tr) in _tcpPending.ToList())
            if (now - (tr.Request!.EndTimestamp ?? tr.Request.Timestamp) > Options.ResponseTimeout)
            { _tcpPending.Remove(k); Close(tr, TransactionStatus.Timeout, $"Sem resposta em {Options.ResponseTimeout.TotalMilliseconds:0} ms."); }
    }

    /// <summary>Fim da captura: todo pedido pendente vira Timeout.</summary>
    public void Complete()
    {
        foreach (var tr in _rtuPending.Values) Close(tr, TransactionStatus.Timeout, "Captura terminou sem a resposta.");
        foreach (var tr in _tcpPending.Values) Close(tr, TransactionStatus.Timeout, "Captura terminou sem a resposta.");
        _rtuPending.Clear(); _tcpPending.Clear();
    }

    public void Reset()
    {
        _rtuPending.Clear(); _tcpPending.Clear();
        Statistics.Reset();
        _nextId = 0;
    }

    private static string ChannelOf(Telegram t) => t.Channel ?? t.Endpoint ?? "";

    // ── RTU ──────────────────────────────────────────────────────────────────

    private AnalyzedTelegram ProcessRtu(Telegram t)
    {
        string ch = ChannelOf(t);
        _rtuPending.TryGetValue(ch, out var pending);

        if (t.Pdu is null)   // fragmento: não dá para casar
            return new AnalyzedTelegram { Telegram = t, Direction = t.Direction };

        var dir = ResolveRtuDirection(t, pending);

        if (dir == PduDirection.Response)
        {
            if (pending is not null && (t.CrcValid == false ||
                                        pending.UnitId == t.UnitId && pending.Request!.Pdu!.RawFunction == (t.Pdu.RawFunction & 0x7F)))
            {
                _rtuPending.Remove(ch);
                return CompleteWith(pending, t);
            }
            return Orphan(t, ch);
        }

        // Pedido novo: o anterior ficou sem resposta.
        if (pending is not null)
        {
            _rtuPending.Remove(ch);
            Close(pending, TransactionStatus.Timeout, "Novo pedido no barramento antes da resposta.");
        }
        return StartRequest(t, ch, isBroadcast: t.UnitId == 0, register: tr => _rtuPending[ch] = tr);
    }

    private static PduDirection ResolveRtuDirection(Telegram t, Transaction? pending)
    {
        var pdu = t.Pdu!;
        if (pdu.IsException) return PduDirection.Response;

        bool matchesPending = pending is not null && pending.UnitId == t.UnitId &&
                              pending.Request!.Pdu!.RawFunction == pdu.RawFunction;

        // Com CRC errado nem endereço nem função são confiáveis (o byte estragado pode ser
        // qualquer um): havendo pedido pendente, o mais provável é ser a resposta dele.
        if (t.CrcValid == false) return pending is not null ? PduDirection.Response : t.Direction ?? PduDirection.Request;

        bool fitsReq = FitsExactly(pdu, PduDirection.Request);
        bool fitsRsp = FitsExactly(pdu, PduDirection.Response);
        if (matchesPending && fitsRsp) return PduDirection.Response;
        if (fitsReq && !fitsRsp) return PduDirection.Request;
        if (fitsRsp && !fitsReq) return matchesPending ? PduDirection.Response : t.Direction ?? PduDirection.Response;
        return t.Direction ?? (matchesPending ? PduDirection.Response : PduDirection.Request);
    }

    private static bool FitsExactly(ModbusPdu pdu, PduDirection dir)
    {
        var r = PduLength.Get(pdu.Span, dir);
        return r.Status == PduLengthStatus.Known && r.Length == pdu.Length;
    }

    // ── TCP ──────────────────────────────────────────────────────────────────

    private AnalyzedTelegram ProcessTcp(Telegram t)
    {
        string ch = ChannelOf(t);
        if (t.Pdu is null || t.TransactionId is not ushort tid)
            return new AnalyzedTelegram { Telegram = t, Direction = t.Direction };

        var key = (ch, tid);
        _tcpPending.TryGetValue(key, out var pending);
        var dir = t.Direction
                  ?? (pending is not null && pending.Request!.Pdu!.RawFunction == (t.Pdu.RawFunction & 0x7F) ? PduDirection.Response : PduDirection.Request);

        if (dir == PduDirection.Response)
        {
            if (pending is not null)
            {
                _tcpPending.Remove(key);
                return CompleteWith(pending, t);
            }
            return Orphan(t, ch);
        }

        if (pending is not null)
        {
            _tcpPending.Remove(key);
            Close(pending, TransactionStatus.Timeout, $"Transaction ID {tid} reutilizado antes da resposta.");
        }
        return StartRequest(t, ch, isBroadcast: false, register: tr => _tcpPending[key] = tr);
    }

    // ── Comum ────────────────────────────────────────────────────────────────

    private AnalyzedTelegram StartRequest(Telegram t, string ch, bool isBroadcast, Action<Transaction> register)
    {
        var info = PduDecoder.DecodeRequest(t.Pdu!);
        var tr = new Transaction { Id = ++_nextId, Request = t, RequestInfo = info, Channel = ch };
        if (t.CrcValid == false) { tr.Errors.Add("Pedido com CRC inválido."); }
        if (isBroadcast) Close(tr, TransactionStatus.Broadcast);
        else register(tr);
        return new AnalyzedTelegram { Telegram = t, Direction = PduDirection.Request, Info = info, Transaction = tr };
    }

    private AnalyzedTelegram CompleteWith(Transaction tr, Telegram rsp)
    {
        var info = PduDecoder.DecodeResponse(rsp.Pdu!, tr.Request!.Pdu);
        tr.Response = rsp;
        tr.ResponseInfo = info;
        tr.Errors.AddRange(rsp.FrameErrors);
        tr.Errors.AddRange(info.Errors);

        var status = rsp.CrcValid == false ? TransactionStatus.CrcError
                   : tr.Errors.Count > 0   ? TransactionStatus.Invalid
                   : info.IsException      ? TransactionStatus.Exception
                   : TransactionStatus.Ok;

        if (Options.SlowResponseWarning > TimeSpan.Zero && tr.ResponseTime > Options.SlowResponseWarning)
            tr.Errors.Add($"Resposta lenta: {tr.ResponseTime.Value.TotalMilliseconds:0.0} ms.");

        Close(tr, status);
        return new AnalyzedTelegram { Telegram = rsp, Direction = PduDirection.Response, Info = info, Transaction = tr };
    }

    private AnalyzedTelegram Orphan(Telegram t, string ch)
    {
        var info = PduDecoder.DecodeResponse(t.Pdu!);
        var tr = new Transaction { Id = ++_nextId, Response = t, ResponseInfo = info, Channel = ch };
        Close(tr, TransactionStatus.Unsolicited, "Resposta sem pedido correspondente.");
        return new AnalyzedTelegram { Telegram = t, Direction = PduDirection.Response, Info = info, Transaction = tr };
    }

    private void Close(Transaction tr, TransactionStatus status, string? error = null)
    {
        tr.Status = status;
        if (error is not null) tr.Errors.Add(error);
        Statistics.AddTransaction(tr);
        TransactionCompleted?.Invoke(tr);
    }
}
