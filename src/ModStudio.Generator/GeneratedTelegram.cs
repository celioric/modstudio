using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Generator;

/// <summary>Telegrama gerado, com o que se espera que o analisador conclua sobre ele.</summary>
public sealed record GeneratedTelegram
{
    public required DateTime      Start     { get; init; }
    public required DateTime      End       { get; init; }
    public required TransportKind Transport { get; init; }
    /// <summary>Nulo para ruído.</summary>
    public PduDirection?          Direction { get; init; }
    public required byte[]        Raw       { get; init; }
    public byte?                  UnitId    { get; init; }
    public ushort?                TransactionId { get; init; }
    public InjectedFault          Fault     { get; init; }
    /// <summary>Número da transação (pedido e resposta compartilham).</summary>
    public int                    Transaction { get; init; }

    public Telegram ToTelegram(long sequence = 0) => Transport == TransportKind.Rtu
        ? Telegram.FromRtuBytes(Raw, Start, TelegramSource.Generated, Direction, "Gerador", sequence, End)
        : Telegram.FromTcpBytes(Raw, Start, TelegramSource.Generated, Direction, "Gerador", sequence);
}
