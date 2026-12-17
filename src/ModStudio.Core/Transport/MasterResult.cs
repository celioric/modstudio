using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Transport;

public enum MasterStatus
{
    /// <summary>Resposta normal e consistente com o pedido.</summary>
    Ok,
    /// <summary>O escravo respondeu com exceção.</summary>
    Exception,
    /// <summary>Nenhuma resposta dentro do tempo limite.</summary>
    Timeout,
    /// <summary>RTU: resposta com CRC errado.</summary>
    CrcError,
    /// <summary>Resposta com formato inválido, de outro escravo ou incoerente com o pedido.</summary>
    InvalidResponse,
    /// <summary>Pedido em broadcast (endereço 0): não há resposta.</summary>
    Broadcast,
}

/// <summary>Resultado de uma transação do mestre.</summary>
public sealed record MasterResult
{
    public required MasterStatus Status   { get; init; }
    public required Telegram     Request  { get; init; }
    public Telegram?             Response { get; init; }
    /// <summary>Do último byte enviado ao último byte recebido.</summary>
    public TimeSpan?             ResponseTime { get; init; }
    public PduInfo?              Decoded  { get; init; }
    public IReadOnlyList<string> Errors   { get; init; } = [];

    public bool IsSuccess => Status is MasterStatus.Ok or MasterStatus.Broadcast;
}

/// <summary>Mestre Modbus (cliente). A mesma interface serve TCP e RTU.</summary>
public interface IModbusMaster : IAsyncDisposable
{
    /// <summary>Todo telegrama enviado ou recebido, inclusive lixo e respostas atrasadas: alimenta o analisador.</summary>
    event Action<Telegram>? TelegramObserved;

    TimeSpan ResponseTimeout { get; set; }

    /// <summary>Executa uma transação. Transações simultâneas são serializadas.</summary>
    Task<MasterResult> ExecuteAsync(byte unitId, ModbusPdu request, CancellationToken ct = default);
}

internal static class MasterResultBuilder
{
    /// <summary>Classifica a resposta recebida (CRC já conferido por quem chama).</summary>
    public static MasterResult FromResponse(Telegram request, Telegram response, ModbusPdu requestPdu, DateTime sentAt)
    {
        var errors = new List<string>(response.FrameErrors);
        PduInfo? info = response.Pdu is null ? null : PduDecoder.DecodeResponse(response.Pdu, requestPdu);
        if (info is not null) errors.AddRange(info.Errors);
        if (response.UnitId != request.UnitId)
            errors.Add($"Resposta do Slave (Data Server) {response.UnitId}, pedido foi para {request.UnitId}.");

        var status = response.CrcValid == false ? MasterStatus.CrcError
                   : errors.Count > 0 || info is null ? MasterStatus.InvalidResponse
                   : info.IsException ? MasterStatus.Exception
                   : MasterStatus.Ok;

        return new MasterResult
        {
            Status = status, Request = request, Response = response, Decoded = info, Errors = errors,
            ResponseTime = (response.EndTimestamp ?? response.Timestamp) - sentAt,
        };
    }
}
