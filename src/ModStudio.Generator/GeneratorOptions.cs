using ModStudio.Core.Capture;
using ModStudio.Core.Rtu;

namespace ModStudio.Generator;

/// <summary>Falha injetada num telegrama gerado. É o "gabarito" para testar o analisador.</summary>
public enum InjectedFault
{
    None,
    /// <summary>Resposta de exceção.</summary>
    Exception,
    /// <summary>Escravo não respondeu.</summary>
    NoResponse,
    /// <summary>RTU: um byte da resposta foi alterado (CRC não confere).</summary>
    CrcError,
    /// <summary>Resposta cortada no meio.</summary>
    Truncated,
    /// <summary>Ruído no barramento entre transações.</summary>
    Noise,
    /// <summary>Resposta com byte count incoerente com o pedido.</summary>
    WrongByteCount,
}

public sealed record GeneratorOptions
{
    public int           Seed      { get; init; } = 1;
    public TransportKind Transport { get; init; } = TransportKind.Rtu;
    public SerialSettings Serial   { get; init; } = new() { BaudRate = 9600 };
    public DateTime      StartTime { get; init; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Escravos que o mestre consulta.</summary>
    public IReadOnlyList<byte> UnitIds { get; init; } = [1, 2, 3];
    /// <summary>Intervalo entre o fim de uma transação e o próximo pedido.</summary>
    public TimeSpan PollInterval     { get; init; } = TimeSpan.FromMilliseconds(50);
    /// <summary>Tempo de processamento do escravo (sorteado entre os dois).</summary>
    public TimeSpan MinResponseDelay { get; init; } = TimeSpan.FromMilliseconds(5);
    public TimeSpan MaxResponseDelay { get; init; } = TimeSpan.FromMilliseconds(30);
    /// <summary>Tempo que o mestre espera antes de desistir (NoResponse).</summary>
    public TimeSpan ResponseTimeout  { get; init; } = TimeSpan.FromMilliseconds(500);

    // Probabilidades por transação (0 a 1).
    public double ExceptionRate      { get; init; } = 0.05;
    public double NoResponseRate     { get; init; } = 0.02;
    public double CrcErrorRate       { get; init; } = 0.02;
    public double TruncatedRate      { get; init; } = 0.01;
    public double NoiseRate          { get; init; } = 0.01;
    public double WrongByteCountRate { get; init; } = 0.01;

    /// <summary>Opções sem nenhuma falha: todo telegrama sai válido.</summary>
    public GeneratorOptions Clean() => this with
    {
        ExceptionRate = 0, NoResponseRate = 0, CrcErrorRate = 0, TruncatedRate = 0, NoiseRate = 0, WrongByteCountRate = 0,
    };
}
