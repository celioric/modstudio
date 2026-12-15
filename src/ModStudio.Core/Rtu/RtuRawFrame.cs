using ModStudio.Core.Protocol;

namespace ModStudio.Core.Rtu;

/// <summary>Por que o separador decidiu que o frame terminou.</summary>
public enum FrameBoundary
{
    /// <summary>Silêncio de pelo menos o limiar (t3,5 ou o configurado) depois do último byte.</summary>
    Silence,
    /// <summary>O tamanho deduzido da função fechou com CRC válido, sem esperar o silêncio.</summary>
    Length,
    /// <summary>Fim forçado: <see cref="RtuFrameSplitter.Flush"/> ou excesso de 256 bytes.</summary>
    Forced,
}

/// <summary>
/// Bytes de um frame separado do barramento RTU, com horários. Pode ser um frame
/// inválido (CRC errado, fragmento, ruído): o analisador precisa mostrá-lo também.
/// </summary>
public sealed record RtuRawFrame
{
    public required byte[]        Bytes    { get; init; }
    /// <summary>Horário estimado do primeiro byte (UTC).</summary>
    public required DateTime      Start    { get; init; }
    /// <summary>Horário do último byte (UTC).</summary>
    public required DateTime      End      { get; init; }
    public required FrameBoundary Boundary { get; init; }
    /// <summary>Silêncio desde o fim do frame anterior; nulo no primeiro.</summary>
    public TimeSpan?              GapBefore { get; init; }
    /// <summary>Sentido deduzido pelo formato, quando só um encaixa.</summary>
    public PduDirection?          DirectionHint { get; init; }
    public IReadOnlyList<string>  Errors   { get; init; } = [];

    public bool CrcValid => Bytes.Length >= RtuFrame.MinLength && Crc16.Check(Bytes);

    /// <summary>Frame interpretado, se tiver pelo menos 4 bytes.</summary>
    public RtuFrame? Frame => RtuFrame.TryParse(Bytes, out var f) ? f : null;

    public override string ToString() => $"{Start:HH:mm:ss.ffffff}  {Hex.Format(Bytes)}";
}
