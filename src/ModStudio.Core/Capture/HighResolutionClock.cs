using System.Diagnostics;

namespace ModStudio.Core.Capture;

/// <summary>
/// Relógio para carimbar telegramas. <see cref="DateTime.UtcNow"/> no Windows tem
/// resolução de até ~1 ms e pode saltar com ajuste de NTP; aqui o horário é ancorado
/// uma vez e avança pelo <see cref="Stopwatch"/> (resolução de ~100 ns, monotônico),
/// para que os tempos de resposta medidos sejam confiáveis.
/// </summary>
public sealed class HighResolutionClock : ITelegramClock
{
    private readonly DateTime _anchorUtc;
    private readonly long     _anchorTicks;

    public HighResolutionClock()
    {
        _anchorUtc   = DateTime.UtcNow;
        _anchorTicks = Stopwatch.GetTimestamp();
    }

    public static HighResolutionClock Shared { get; } = new();

    public DateTime UtcNow => _anchorUtc + Stopwatch.GetElapsedTime(_anchorTicks);
}

/// <summary>Fonte de horário, para que os testes possam controlar o tempo.</summary>
public interface ITelegramClock
{
    DateTime UtcNow { get; }
}

/// <summary>Relógio manual para testes e para o gerador de frames.</summary>
public sealed class ManualClock(DateTime start) : ITelegramClock
{
    public DateTime UtcNow { get; set; } = start;
    public void Advance(TimeSpan t) => UtcNow += t;
}
