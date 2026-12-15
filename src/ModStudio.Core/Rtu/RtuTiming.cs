namespace ModStudio.Core.Rtu;

/// <summary>
/// Tempos do Modbus RTU (Modbus over Serial Line V1.02, §2.5.1.1):
/// t1.5 é o maior silêncio permitido dentro de um frame; t3.5 é o silêncio mínimo
/// entre frames. Acima de 19200 bps a norma fixa t1.5 = 750 µs e t3.5 = 1,75 ms.
/// </summary>
public sealed record RtuTiming
{
    public required double  CharacterTimeMicros { get; init; }
    public required TimeSpan T15 { get; init; }
    public required TimeSpan T35 { get; init; }

    public TimeSpan CharacterTime => TimeSpan.FromTicks((long)Math.Round(CharacterTimeMicros * 10));

    public static RtuTiming From(SerialSettings s) => From(s.BaudRate, s.BitsPerCharacter);

    /// <param name="bitsPerCharacter">Bits por caractere na linha (8N1 = 10, 8E1/8N2 = 11).
    /// O padrão 11 é o que a norma usa nos exemplos.</param>
    public static RtuTiming From(int baudRate, double bitsPerCharacter = 11)
    {
        if (baudRate <= 0) throw new ArgumentOutOfRangeException(nameof(baudRate));
        double charUs = bitsPerCharacter * 1_000_000.0 / baudRate;
        TimeSpan t15, t35;
        if (baudRate > 19200)
        {
            t15 = TimeSpan.FromMicroseconds(750);
            t35 = TimeSpan.FromMicroseconds(1750);
        }
        else
        {
            t15 = TimeSpan.FromTicks((long)Math.Round(charUs * 1.5 * 10));
            t35 = TimeSpan.FromTicks((long)Math.Round(charUs * 3.5 * 10));
        }
        return new RtuTiming { CharacterTimeMicros = charUs, T15 = t15, T35 = t35 };
    }

    /// <summary>Tempo de transmissão de <paramref name="bytes"/> caracteres na linha.</summary>
    public TimeSpan TransmissionTime(int bytes) => TimeSpan.FromTicks((long)Math.Round(CharacterTimeMicros * bytes * 10));
}
