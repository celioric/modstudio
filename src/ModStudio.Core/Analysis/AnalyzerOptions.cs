namespace ModStudio.Core.Analysis;

public sealed record AnalyzerOptions
{
    /// <summary>Sem resposta depois disso, o pedido vira Timeout.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Respostas mais lentas que isso ganham aviso (0 desliga).</summary>
    public TimeSpan SlowResponseWarning { get; init; } = TimeSpan.Zero;
}
