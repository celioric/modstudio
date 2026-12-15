namespace ModStudio.Presentation.Services;

/// <summary>
/// Acesso à thread da tela. Os eventos do núcleo chegam de outras threads (rede, serial,
/// timers); tudo o que mexe em coleções ligadas à tela passa por aqui.
/// </summary>
public interface IUiDispatcher
{
    void Post(Action action);
    /// <summary>Repete <paramref name="tick"/> na thread da tela até o retorno ser descartado.</summary>
    IDisposable StartTimer(TimeSpan interval, Action tick);
}

/// <summary>Executa na hora, na mesma thread. Para testes e ferramentas sem tela.</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    private readonly List<(TimeSpan Interval, Action Tick)> _timers = [];

    public void Post(Action action) => action();

    public IDisposable StartTimer(TimeSpan interval, Action tick)
    {
        var entry = (interval, tick);
        lock (_timers) _timers.Add(entry);
        return new Remover(() => { lock (_timers) _timers.Remove(entry); });
    }

    /// <summary>Dispara uma vez todos os timers ativos (os testes chamam quando querem).</summary>
    public void TickAll()
    {
        Action[] ticks;
        lock (_timers) ticks = _timers.Select(t => t.Tick).ToArray();
        foreach (var t in ticks) t();
    }

    private sealed class Remover(Action a) : IDisposable { public void Dispose() => a(); }
}
