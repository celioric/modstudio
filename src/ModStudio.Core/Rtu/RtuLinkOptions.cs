namespace ModStudio.Core.Rtu;

/// <summary>Uso do RTS da porta serial.</summary>
public enum RtsMode
{
    /// <summary>RTS desligado (padrão).</summary>
    Off,
    /// <summary>RTS ligado o tempo todo.</summary>
    On,
    /// <summary>RTS ligado só durante a transmissão (conversores RS-485 que chaveiam pelo RTS).</summary>
    Transmit,
}

/// <summary>
/// Ajustes avançados do enlace RTU. Os padrões são o comportamento de sempre do
/// ModStudio: silêncio automático, 20 ms de tolerância para conversor USB, sem atraso
/// extra, RTS e DTR desligados.
/// </summary>
public sealed record RtuLinkOptions
{
    public static RtuLinkOptions Default { get; } = new();

    /// <summary>Silêncio que fecha um frame. Nulo = automático (t3.5 com piso para a serial do Windows).</summary>
    public TimeSpan? Silence { get; init; }
    /// <summary>Espera extra quando o frame ainda está incompleto (conversores USB entregam em blocos).</summary>
    public TimeSpan UsbTolerance { get; init; } = TimeSpan.FromMilliseconds(20);
    /// <summary>Mestre: pausa mínima entre o fim de uma transação e o próximo pedido.</summary>
    public TimeSpan InterRequestDelay { get; init; }
    public RtsMode Rts { get; init; } = RtsMode.Off;
    public bool Dtr { get; init; }

    /// <summary>Silêncio automático do mestre: o maior entre t3.5 e 5 ms.</summary>
    public static TimeSpan AutoMasterSilence(RtuTiming t) => t.T35 > TimeSpan.FromMilliseconds(5) ? t.T35 : TimeSpan.FromMilliseconds(5);
    /// <summary>Silêncio automático do escravo: o maior entre t3.5 e 3 ms.</summary>
    public static TimeSpan AutoSlaveSilence(RtuTiming t) => t.T35 > TimeSpan.FromMilliseconds(3) ? t.T35 : TimeSpan.FromMilliseconds(3);
}
