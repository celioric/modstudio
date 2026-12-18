using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Analysis;

public enum TransactionStatus
{
    /// <summary>Pedido aguardando resposta.</summary>
    Pending,
    Ok,
    Exception,
    /// <summary>Pedido sem resposta dentro do tempo limite (ou outro pedido veio antes).</summary>
    Timeout,
    /// <summary>Resposta com CRC errado.</summary>
    CrcError,
    /// <summary>Resposta malformada ou incoerente com o pedido.</summary>
    Invalid,
    /// <summary>Pedido em broadcast: não tem resposta.</summary>
    Broadcast,
    /// <summary>Resposta sem pedido correspondente.</summary>
    Unsolicited,
}

/// <summary>Par pedido/resposta montado pelo analisador.</summary>
public sealed class Transaction
{
    public long               Id        { get; init; }
    public Telegram?          Request   { get; init; }
    public Telegram?          Response  { get; internal set; }
    public PduInfo?           RequestInfo  { get; init; }
    public PduInfo?           ResponseInfo { get; internal set; }
    public TransactionStatus  Status    { get; internal set; } = TransactionStatus.Pending;
    public List<string>       Errors    { get; } = [];
    public string?            Channel   { get; init; }
    /// <summary>Respondeu, mas acima do aviso de resposta lenta (o texto do erro depende do idioma).</summary>
    public bool               IsSlow    { get; internal set; }

    public byte?        UnitId   => Request?.UnitId ?? Response?.UnitId;
    public FunctionCode? Function => (RequestInfo ?? ResponseInfo)?.Function;
    public DateTime     Timestamp => (Request ?? Response)!.Timestamp;

    /// <summary>Do fim do pedido ao fim da resposta.</summary>
    public TimeSpan? ResponseTime =>
        Request is null || Response is null ? null
        : (Response.EndTimestamp ?? Response.Timestamp) - (Request.EndTimestamp ?? Request.Timestamp);

    public bool IsComplete => Status != TransactionStatus.Pending;

    public override string ToString() =>
        $"#{Id} {Status} unidade={UnitId} {Function} {ResponseTime?.TotalMilliseconds:0.0} ms";
}

/// <summary>Telegrama já analisado: sentido resolvido, campos decodificados e a transação a que pertence.</summary>
public sealed class AnalyzedTelegram
{
    public required Telegram      Telegram    { get; init; }
    public PduDirection?          Direction   { get; init; }
    public PduInfo?               Info        { get; init; }
    public Transaction?           Transaction { get; init; }

    /// <summary>Erros de enquadramento + de conteúdo + do par.</summary>
    public IEnumerable<string> Errors =>
        Telegram.FrameErrors
            .Concat(Info?.Errors ?? [])
            .Concat(Direction == PduDirection.Response && Transaction is not null
                ? Transaction.Errors.Where(e => Info is null || !Info.Errors.Contains(e))
                : []);

    public bool HasErrors => Errors.Any();
    public bool IsException => Info?.IsException == true;

    public override string ToString() => $"{Telegram.Timestamp:HH:mm:ss.ffffff} {Direction} {Info?.Summary ?? Hex.Format(Telegram.Raw)}";
}
