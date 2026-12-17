using System.Collections.Concurrent;
using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Capture.Network;
using ModStudio.Core.Export;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

public sealed record UnitStatRow(string Unit, long Transactions, long Timeouts, long CrcErrors, long Exceptions, string AvgResponse, double SuccessRate)
{
    public bool HasProblems => Timeouts > 0 || CrcErrors > 0 || Exceptions > 0;
}

public sealed record QuickFilterOption(QuickFilter Value, string Label);

/// <summary>Que telegramas a lista mostra.</summary>
public enum AnalysisScope
{
    /// <summary>Tráfego dos devices desta ferramenta (mestre e escravo): tela Análise de telegramas.</summary>
    Devices,
    /// <summary>O que o sniffer capturou e os arquivos .pcap abertos: lista da tela Captura.</summary>
    Capture,
}

/// <summary>
/// Lista ao vivo de telegramas com filtro, detalhe decodificado e estatística por escravo.
/// Em <see cref="AnalysisScope.Devices"/> é a tela "Análise de telegramas"; em
/// <see cref="AnalysisScope.Capture"/> fica dentro da tela Captura (sniffer).
/// </summary>
public sealed partial class AnalysisViewModel : PageViewModel, IDisposable
{
    private readonly Workspace _ws;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly ConcurrentQueue<AnalyzedTelegram> _incoming = new();
    private readonly ConcurrentQueue<Transaction> _closed = new();
    private readonly List<TelegramRowViewModel> _all = [];
    private readonly Dictionary<long, TelegramRowViewModel> _pendingRequests = [];
    private readonly IDisposable _timer;
    private TelegramQuery _query = new();
    private long _seq;
    private long _rateCount;
    private DateTime _rateSince = DateTime.UtcNow;
    private int _statsDivider;

    public AnalysisViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs, AnalysisScope scope = AnalysisScope.Devices)
    {
        Scope = scope;
        _ws = ws;
        _ui = ui;
        _dialogs = dialogs;
        ws.TelegramAnalyzed += OnAnalyzed;
        ws.TransactionCompleted += OnClosed;
        ws.AnalysisCleared += () => ui.Post(ClearRows);
        _selectedQuickFilter = QuickFilters[0];
        _timer = ui.StartTimer(TimeSpan.FromMilliseconds(200), Flush);
    }

    public AnalysisScope Scope { get; }
    public override string Title => Scope == AnalysisScope.Capture ? "Telegramas capturados" : "Telegramas Modbus";
    /// <summary>Abrir .pcap fica na tela Captura, junto com o sniffer.</summary>
    public bool CanImport => Scope == AnalysisScope.Capture;
    /// <summary>A estatística por escravo é do analisador inteiro: aparece só na Análise.</summary>
    public bool ShowUnitStats => Scope == AnalysisScope.Devices;

    private bool InScope(Telegram t) => (t.Source == TelegramSource.Captured) == (Scope == AnalysisScope.Capture);

    public IReadOnlyList<QuickFilterOption> QuickFilters { get; } =
    [
        new(QuickFilter.All, "Todos"), new(QuickFilter.Errors, "Só erros"), new(QuickFilter.Exceptions, "Exceções"),
        new(QuickFilter.Crc, "CRC"), new(QuickFilter.Timeouts, "Timeouts"),
    ];

    [ObservableProperty] private ObservableCollection<TelegramRowViewModel> _rows = [];
    [ObservableProperty] private TelegramRowViewModel? _selected;
    [ObservableProperty] private TelegramDetailViewModel? _detail;
    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private string? _filterError;
    [ObservableProperty] private QuickFilterOption _selectedQuickFilter;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private long _totalCount;
    [ObservableProperty] private long _errorCount;
    [ObservableProperty] private string _rateText = "0 telegramas/s";
    [ObservableProperty] private string _storageText = "";
    [ObservableProperty] private ObservableCollection<UnitStatRow> _unitStats = [];

    /// <summary>Erros desde a última visita à tela (o número laranja no menu).</summary>
    [ObservableProperty] private long _unseenErrors;

    /// <summary>Transações concluídas com resposta normal (inclui as lentas).</summary>
    [ObservableProperty] private long _okTransactions;
    /// <summary>Transações com exceção, timeout, CRC ou resposta inválida, e quadros com erro sem transação.</summary>
    [ObservableProperty] private long _failedTransactions;

    /// <summary>Percentual de OK e de erros abaixo do contador ("OK 99,8% · Erros 0,2%").</summary>
    public string OkPercentText => Percent(OkTransactions);
    public string ErrorPercentText => Percent(FailedTransactions);
    public bool HasQuality => OkTransactions + FailedTransactions > 0;
    public bool HasFailures => FailedTransactions > 0;

    private string Percent(long n)
    {
        long total = OkTransactions + FailedTransactions;
        return total == 0 ? "" : (100.0 * n / total).ToString("0.0", ModStudio.Core.Data.NumberCulture.Value) + "%";
    }

    partial void OnOkTransactionsChanged(long value) => NotifyQuality();
    partial void OnFailedTransactionsChanged(long value) => NotifyQuality();
    private void NotifyQuality()
    {
        OnPropertyChanged(nameof(OkPercentText));
        OnPropertyChanged(nameof(ErrorPercentText));
        OnPropertyChanged(nameof(HasQuality));
        OnPropertyChanged(nameof(HasFailures));
    }

    /// <summary>Conta a transação de um pedido já concluído (ou um quadro com erro que não tem transação).</summary>
    private void Tally(TelegramRowViewModel r)
    {
        if (r.IsRequest)
        {
            switch (r.Transaction?.Status)
            {
                case TransactionStatus.Ok: OkTransactions++; break;
                case TransactionStatus.Exception or TransactionStatus.Timeout or TransactionStatus.CrcError or TransactionStatus.Invalid: FailedTransactions++; break;
            }
        }
        else if (r.Transaction is null && r.IsError) FailedTransactions++;
    }

    public string CountText => $"{Rows.Count.ToString("N0", ModStudio.Core.Data.NumberCulture.Value)} de {TotalCount.ToString("N0", ModStudio.Core.Data.NumberCulture.Value)} telegramas";

    /// <summary>Pedido para a lista rolar até o fim (a tela assina).</summary>
    public event Action? ScrollToEndRequested;

    partial void OnSelectedChanged(TelegramRowViewModel? value) =>
        Detail = value is null ? null : new TelegramDetailViewModel(value, _ws.Settings.AddressNotation);

    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnSelectedQuickFilterChanged(QuickFilterOption value) => ApplyFilter();
    partial void OnIsPausedChanged(bool value) { if (!value) ApplyFilter(); }

    [RelayCommand] private void SetQuickFilter(QuickFilterOption option) => SelectedQuickFilter = option;

    protected override void OnShown() => UnseenErrors = 0;

    // ── Entrada (threads de captura) ─────────────────────────────────────────

    private void OnAnalyzed(AnalyzedTelegram a) { if (InScope(a.Telegram)) _incoming.Enqueue(a); }
    private void OnClosed(Transaction t) => _closed.Enqueue(t);

    /// <summary>Junta o que chegou e atualiza a tela (timer de 200 ms na thread da tela).</summary>
    internal void Flush()
    {
        var notation = _ws.Settings.AddressNotation;
        var added = new List<TelegramRowViewModel>();
        while (_incoming.TryDequeue(out var a))
        {
            var row = new TelegramRowViewModel(a, ++_seq, notation);
            _all.Add(row);
            added.Add(row);
            if (row.IsRequest && a.Transaction is { IsComplete: false } tr) _pendingRequests[tr.Id] = row;
            else Tally(row);
        }
        while (_closed.TryDequeue(out var t))
        {
            if (_pendingRequests.Remove(t.Id, out var req))
            {
                bool wasError = req.IsError;
                req.Refresh();
                Tally(req);
                if (!wasError && req.IsError) CountError();
            }
        }

        foreach (var r in added) if (r.IsError) CountError();
        TotalCount = _all.Count;
        _rateCount += added.Count;

        if (_all.Count > Math.Max(1000, _ws.Settings.MaxTelegramsInMemory))
        {
            int drop = _all.Count / 5;   // descarta os 20% mais antigos de uma vez (continuam no banco temporário)
            foreach (var r in _all.Take(drop)) if (r.Transaction is { } tr) _pendingRequests.Remove(tr.Id);
            _all.RemoveRange(0, drop);
            TotalCount = _all.Count;
            ApplyFilter();
        }
        else if (!IsPaused && added.Count > 0)
        {
            foreach (var r in added) if (Passes(r)) Rows.Add(r);
            OnPropertyChanged(nameof(CountText));
            if (AutoScroll) ScrollToEndRequested?.Invoke();
        }

        var now = DateTime.UtcNow;
        if (now - _rateSince >= TimeSpan.FromSeconds(1))
        {
            RateText = $"{(_rateCount / (now - _rateSince).TotalSeconds).ToString("0", CultureInfo.InvariantCulture)} telegramas/s";
            _rateCount = 0;
            _rateSince = now;
        }
        if (ShowUnitStats && ++_statsDivider % 5 == 0) RefreshStats();
    }

    private void CountError()
    {
        ErrorCount++;
        if (!IsVisible) UnseenErrors++;
    }

    private bool Passes(TelegramRowViewModel r) => TelegramQuery.Matches(r, SelectedQuickFilter.Value) && _query.Matches(r);

    private void ApplyFilter()
    {
        _query = TelegramQuery.Parse(FilterText, _ws.Settings.AddressNotation);
        FilterError = _query.Error;
        var keep = Selected;
        Rows = new ObservableCollection<TelegramRowViewModel>(_all.Where(Passes));
        if (keep is not null && Rows.Contains(keep)) Selected = keep;
        OnPropertyChanged(nameof(CountText));
    }

    private void ClearRows()
    {
        while (_incoming.TryDequeue(out _)) { }
        while (_closed.TryDequeue(out _)) { }
        _all.Clear();
        _pendingRequests.Clear();
        _seq = 0;
        TotalCount = 0;
        ErrorCount = 0;
        OkTransactions = 0;
        FailedTransactions = 0;
        UnseenErrors = 0;
        Selected = null;
        Rows = [];
        UnitStats = [];
        OnPropertyChanged(nameof(CountText));
    }

    private void RefreshStats()
    {
        var rows = _ws.ReadAnalyzer(an => an.Statistics.Units.OrderBy(u => u.UnitId).Select(ToRow).ToArray());
        UnitStats = new ObservableCollection<UnitStatRow>(rows);
        try
        {
            var f = new FileInfo(_ws.Store.Path);
            long size = f.Exists ? f.Length : 0;
            var wal = new FileInfo(_ws.Store.Path + "-wal");
            if (wal.Exists) size += wal.Length;
            StorageText = $"Base temporária: {(size / 1048576.0).ToString("0.0", ModStudio.Core.Data.NumberCulture.Value)} MB";
        }
        catch (IOException) { }
    }

    internal static UnitStatRow ToRow(UnitStatistics u) => new(
        u.UnitId.ToString(CultureInfo.InvariantCulture), u.Transactions, u.Timeouts, u.CrcErrors, u.Exceptions,
        u.AvgResponse is { } avg ? $"{avg.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms" : "—", u.SuccessRate);

    // ── Comandos ─────────────────────────────────────────────────────────────

    [RelayCommand]
    private void Clear()
    {
        if (_all.Count == 0) return;
        if (Scope == AnalysisScope.Capture)
        {
            // Só esta lista: a Análise dos devices e as estatísticas continuam.
            if (!_dialogs.Confirm("Limpar captura", "Apagar a lista de telegramas capturados? O histórico dos gráficos continua.")) return;
            ClearRows();
            return;
        }
        if (!_dialogs.Confirm("Limpar análise", "Apagar a lista de telegramas e as estatísticas? A lista da Captura também é apagada; o histórico dos gráficos continua.")) return;
        _ws.ClearAnalysis();
    }

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    [RelayCommand]
    private async Task ImportAsync()
    {
        var path = _dialogs.OpenFile("Abrir captura", "Capturas pcap (*.pcap;*.cap)|*.pcap;*.cap|Todos os arquivos (*.*)|*.*");
        if (path is null) return;
        try
        {
            var ports = _ws.Settings.ParseServerPorts();
            var telegrams = await Task.Run(() =>
            {
                using var fs = File.OpenRead(path);
                string name = Path.GetFileName(path);
                return PcapImporter.Import(fs, ports).Select(t => t with { Channel = t.Channel is null or "pcap" ? name : $"{name} · {t.Channel}" }).ToList();
            });
            if (telegrams.Count == 0) { _dialogs.ShowInfo("Abrir captura", "Nenhum telegrama Modbus encontrado no arquivo."); return; }
            await Task.Run(() => _ws.FeedMany(telegrams));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or NotSupportedException)
        {
            _dialogs.ShowError("Abrir captura", e.Message);
        }
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var items = Rows.Select(r => r.Analyzed).ToList();
        if (items.Count == 0) { _dialogs.ShowInfo("Exportar CSV", "A lista está vazia."); return; }
        var path = _dialogs.SaveFile("Exportar CSV", "CSV (*.csv)|*.csv", $"telegramas-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (path is null) return;
        try
        {
            using var fs = File.Create(path);
            CsvExporter.Write(fs, items);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError("Exportar CSV", e.Message); }
    }

    [RelayCommand]
    private void ExportPcap()
    {
        var items = Rows.Select(r => r.Telegram).ToList();
        if (items.Count == 0) { _dialogs.ShowInfo("Exportar pcap", "A lista está vazia."); return; }
        var path = _dialogs.SaveFile("Exportar pcap (Wireshark)", "pcap (*.pcap)|*.pcap", $"telegramas-{DateTime.Now:yyyyMMdd-HHmmss}.pcap");
        if (path is null) return;
        var rtu = items.Where(t => t.Transport == TransportKind.Rtu).ToList();
        var tcp = items.Where(t => t.Transport == TransportKind.Tcp).ToList();
        try
        {
            if (rtu.Count > 0 && tcp.Count > 0)
            {
                // Um pcap tem um tipo de enlace só: RTU e TCP vão em arquivos separados.
                string baseName = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
                using (var f1 = File.Create(baseName + "-rtu.pcap")) PcapExporter.ExportRtu(f1, rtu);
                using (var f2 = File.Create(baseName + "-tcp.pcap")) PcapExporter.ExportTcp(f2, tcp);
                _dialogs.ShowInfo("Exportar pcap", $"A lista tem RTU e TCP. Foram gravados dois arquivos:\n{baseName}-rtu.pcap\n{baseName}-tcp.pcap");
            }
            else
            {
                using var fs = File.Create(path);
                if (rtu.Count > 0) PcapExporter.ExportRtu(fs, rtu);
                else PcapExporter.ExportTcp(fs, tcp);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError("Exportar pcap", e.Message); }
    }

    [RelayCommand]
    private void CopyHex()
    {
        if (Selected is { } s) ClipboardText = s.HexText;
    }

    /// <summary>A tela copia para a área de transferência quando muda.</summary>
    [ObservableProperty] private string? _clipboardText;

    public void Dispose()
    {
        _timer.Dispose();
        _ws.TelegramAnalyzed -= OnAnalyzed;
        _ws.TransactionCompleted -= OnClosed;
    }
}
