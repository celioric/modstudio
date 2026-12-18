using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Devices;
using ModStudio.Storage;

namespace ModStudio.Presentation.Services;

/// <summary>
/// A sessão de trabalho: devices, analisador e banco temporário. Todo telegrama — dos
/// devices (mestre/escravo) e da captura passiva — passa por <see cref="Feed"/>, que
/// serializa o analisador (ele não é thread-safe) e grava no banco pelo recorder.
/// </summary>
public sealed class Workspace : IAsyncDisposable
{
    private readonly Lock _analyzerGate = new();
    private readonly Timer _tick;
    private CaptureRecorder _recorder;
    private DateTime _lastPurge = DateTime.UtcNow;

    public Workspace(AppSettings settings, CaptureStore? store = null, string? tempDirectory = null)
    {
        Settings = settings;
        Analyzer = new TelegramAnalyzer(BuildAnalyzerOptions(settings));
        Store = store ?? CaptureStore.CreateTemporary(tempDirectory);
        _recorder = NewRecorder();
        Devices = new DeviceManager();
        Devices.TelegramObserved += Feed;
        Analyzer.TelegramAnalyzed += a => TelegramAnalyzed?.Invoke(a);
        Analyzer.TransactionCompleted += t => TransactionCompleted?.Invoke(t);
        // Timeouts só são decididos quando o tempo passa sem resposta: o analisador precisa de "tique".
        _tick = new Timer(_ => OnTick(), null, 200, 200);
    }

    public AppSettings      Settings { get; }
    public DeviceManager    Devices  { get; }
    public TelegramAnalyzer Analyzer { get; private set; }
    public CaptureStore     Store    { get; }

    /// <summary>Telegrama analisado (thread qualquer).</summary>
    public event Action<AnalyzedTelegram>? TelegramAnalyzed;
    /// <summary>Transação fechada: resposta chegou, exceção ou timeout (thread qualquer).</summary>
    public event Action<Transaction>? TransactionCompleted;
    /// <summary>Análise zerada (lista e estatísticas).</summary>
    public event Action? AnalysisCleared;
    public event Action<Exception>? StorageFailed;

    // ── Projeto ──────────────────────────────────────────────────────────────

    public string? ProjectPath { get; private set; }
    public string  ProjectName { get; private set; } = Strings.Ws_Untitled;
    public bool    IsDirty     { get; private set; }
    public event Action? ProjectChanged;

    public void MarkDirty()
    {
        if (IsDirty) return;
        IsDirty = true;
        ProjectChanged?.Invoke();
    }

    public async Task NewProjectAsync()
    {
        await Devices.LoadAsync(new ProjectFile()).ConfigureAwait(false);
        ProjectPath = null;
        ProjectName = Strings.Ws_Untitled;
        IsDirty = false;
        ProjectChanged?.Invoke();
    }

    public async Task OpenProjectAsync(string path)
    {
        var p = ProjectFile.Load(path);
        await Devices.LoadAsync(p).ConfigureAwait(false);
        ProjectPath = path;
        ProjectName = string.IsNullOrWhiteSpace(p.Name) ? Path.GetFileNameWithoutExtension(path) : p.Name;
        IsDirty = false;
        Settings.AddRecent(path);
        Settings.Save();
        ProjectChanged?.Invoke();
    }

    public void SaveProject(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        foreach (var d in Devices.Devices) d.SnapshotMap();
        Devices.ToProject(name).Save(path);
        ProjectPath = path;
        ProjectName = name;
        IsDirty = false;
        Settings.AddRecent(path);
        Settings.Save();
        ProjectChanged?.Invoke();
    }

    // ── Análise ──────────────────────────────────────────────────────────────

    public void Feed(Telegram t)
    {
        lock (_analyzerGate) Analyzer.Process(t);
    }

    public void FeedMany(IEnumerable<Telegram> telegrams)
    {
        lock (_analyzerGate)
        {
            foreach (var t in telegrams) Analyzer.Process(t);
            Analyzer.Complete();   // importação: o que ficou sem resposta é timeout
        }
    }

    /// <summary>Estatísticas copiadas sob o lock (a tela lê enquanto a captura escreve).</summary>
    public T ReadAnalyzer<T>(Func<TelegramAnalyzer, T> read)
    {
        lock (_analyzerGate) return read(Analyzer);
    }

    /// <summary>Zera a análise (lista, estatísticas). O banco temporário continua com o histórico dos gráficos.</summary>
    public void ClearAnalysis()
    {
        lock (_analyzerGate) Analyzer.Reset();
        AnalysisCleared?.Invoke();
    }

    /// <summary>Aplica timeout e "resposta lenta" novos de Configurações.</summary>
    public async Task ApplySettingsAsync()
    {
        TelegramAnalyzer old;
        lock (_analyzerGate)
        {
            old = Analyzer;
            Analyzer = new TelegramAnalyzer(BuildAnalyzerOptions(Settings));
            Analyzer.TelegramAnalyzed += a => TelegramAnalyzed?.Invoke(a);
            Analyzer.TransactionCompleted += t => TransactionCompleted?.Invoke(t);
        }
        var oldRecorder = _recorder;
        _recorder = NewRecorder();
        await oldRecorder.DisposeAsync().ConfigureAwait(false);
        AnalysisCleared?.Invoke();
        _ = old;
    }

    private static AnalyzerOptions BuildAnalyzerOptions(AppSettings s) => new()
    {
        ResponseTimeout = TimeSpan.FromMilliseconds(Math.Max(10, s.AnalyzerTimeoutMs)),
        SlowResponseWarning = TimeSpan.FromMilliseconds(Math.Max(0, s.SlowResponseMs)),
    };

    private CaptureRecorder NewRecorder()
    {
        var r = new CaptureRecorder(Store, Analyzer);
        r.WriteFailed += e => StorageFailed?.Invoke(e);
        return r;
    }

    private void OnTick()
    {
        try
        {
            lock (_analyzerGate) Analyzer.Tick(DateTime.UtcNow);
            if (Settings.RetentionMinutes > 0 && DateTime.UtcNow - _lastPurge > TimeSpan.FromMinutes(1))
            {
                _lastPurge = DateTime.UtcNow;
                Store.PurgeOlderThan(DateTime.UtcNow.AddMinutes(-Settings.RetentionMinutes));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            StorageFailed?.Invoke(e);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _tick.DisposeAsync().ConfigureAwait(false);
        await Devices.DisposeAsync().ConfigureAwait(false);
        await _recorder.DisposeAsync().ConfigureAwait(false);
        Store.Dispose();
    }
}
