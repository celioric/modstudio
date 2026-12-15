using System.Globalization;
using System.Text;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Uma curva no gráfico.</summary>
public sealed partial class ChartSeriesViewModel : ObservableObject
{
    public required SeriesKey Key { get; init; }
    public required string Color { get; init; }
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _unit = "";
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private string _lastValue = "—";
    public RegisterTag? Tag { get; set; }
}

public sealed record TimeRangeOption(string Label, TimeSpan? Span);

/// <summary>Pontos já convertidos para o gráfico (horário local, valor de engenharia).</summary>
public sealed record SeriesData(DateTime[] Times, double[] Values);

/// <summary>
/// Tela "Gráficos de tendência": séries de endereços lidas do banco temporário. O
/// desenho (ScottPlot) fica na tela; aqui ficam a escolha das séries e os dados.
/// </summary>
public sealed partial class ChartsViewModel : PageViewModel, IDisposable
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] Palette = ["#F5821F", "#2F7DB8", "#7A8790", "#2E9E5B", "#8E5BB5", "#C0392B", "#1A9C9C", "#9C6B3C"];
    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;
    private readonly IDisposable _timer;
    private int _colorIndex;

    public ChartsViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs)
    {
        _ws = ws;
        _dialogs = dialogs;
        _selectedRange = Ranges[1];
        _timer = ui.StartTimer(TimeSpan.FromSeconds(1), () => { if (IsVisible && IsLive) Refresh(); });
        Subtitle = "Dados da base temporária (SQLite) · atualização ao vivo";
    }

    public override string Title => "Gráficos de tendência";

    public IReadOnlyList<TimeRangeOption> Ranges { get; } =
    [
        new("5 min", TimeSpan.FromMinutes(5)), new("15 min", TimeSpan.FromMinutes(15)), new("1 h", TimeSpan.FromHours(1)),
        new("8 h", TimeSpan.FromHours(8)), new("Tudo", null),
    ];

    public ObservableCollection<ChartSeriesViewModel> Series { get; } = [];
    [ObservableProperty] private TimeRangeOption _selectedRange;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LiveLabel))] private bool _isLive = true;
    [ObservableProperty] private ChartSeriesViewModel? _selectedSeries;
    [ObservableProperty] private string _windowStats = "";

    public string LiveLabel => IsLive ? "Pausar ao vivo" : "Voltar ao vivo";
    public bool IsEmpty => Series.Count == 0;

    /// <summary>Dados mudaram: a tela redesenha. O bool diz se deve reenquadrar o eixo X.</summary>
    public event Action<bool>? Invalidated;

    partial void OnSelectedRangeChanged(TimeRangeOption value) => Refresh(refit: true);
    partial void OnSelectedSeriesChanged(ChartSeriesViewModel? value) => UpdateStats();

    protected override void OnShown() => Refresh(refit: true);

    [RelayCommand] private void SetRange(TimeRangeOption r) => SelectedRange = r;
    [RelayCommand] private void ToggleLive() { IsLive = !IsLive; if (IsLive) Refresh(refit: true); }

    public (DateTime? From, DateTime? To) Window()
    {
        var to = DateTime.UtcNow;
        return SelectedRange.Span is { } span ? (to - span, IsLive ? null : to) : (null, null);
    }

    public void Refresh(bool refit = false)
    {
        foreach (var s in Series)
        {
            var d = Load(s, 2);
            s.LastValue = d.Values.Length > 0 ? FormatValue(s, d.Values[^1]) : "—";
        }
        UpdateStats();
        Invalidated?.Invoke(refit || IsLive);
    }

    /// <summary>Pontos da série na janela atual, reduzidos a no máximo ~<paramref name="maxPoints"/>.</summary>
    public SeriesData Load(ChartSeriesViewModel s, int maxPoints = 4000)
    {
        var (from, to) = Window();
        var k = s.Key;
        bool latestOnly = maxPoints <= 2;
        var raw = _ws.Store.GetSeries(k.Channel, k.Unit, k.Table, k.Address, latestOnly ? DateTime.UtcNow.AddMinutes(-10) : from, to, latestOnly ? null : maxPoints);
        if (latestOnly && raw.Count > 1) raw = raw.Skip(raw.Count - 1).ToList();

        var tag = s.Tag;
        int count = tag?.RegisterCount ?? 1;
        if (count == 1 || k.Table is DataTable.Coil or DataTable.DiscreteInput)
        {
            var times = new DateTime[raw.Count];
            var values = new double[raw.Count];
            for (int i = 0; i < raw.Count; i++)
            {
                times[i] = raw[i].Timestamp.ToLocalTime();
                values[i] = k.Table is DataTable.Coil or DataTable.DiscreteInput ? raw[i].Value
                          : tag is null ? (short)raw[i].Value
                          : TagFormatter.Value(tag, [raw[i].Value]);
            }
            return new SeriesData(times, values);
        }

        // 32/64 bits: junta os endereços seguintes pelo mesmo instante (vieram na mesma resposta).
        var parts = new List<Dictionary<long, ushort>>();
        for (int j = 1; j < count; j++)
        {
            var more = _ws.Store.GetSeries(k.Channel, k.Unit, k.Table, (ushort)(k.Address + j), raw.Count > 0 ? raw[0].Timestamp : from, to);
            parts.Add(more.GroupBy(p => p.Timestamp.Ticks).ToDictionary(g => g.Key, g => g.Last().Value));
        }
        var t2 = new List<DateTime>(raw.Count);
        var v2 = new List<double>(raw.Count);
        var regs = new ushort[count];
        foreach (var (ts, v) in raw)
        {
            regs[0] = v;
            bool ok = true;
            for (int j = 1; j < count && ok; j++) ok = parts[j - 1].TryGetValue(ts.Ticks, out regs[j]);
            if (!ok) continue;
            t2.Add(ts.ToLocalTime());
            v2.Add(TagFormatter.Value(tag!, regs));
        }
        return new SeriesData(t2.ToArray(), v2.ToArray());
    }

    private static string FormatValue(ChartSeriesViewModel s, double v)
    {
        string txt = s.Tag?.Decimals is int d ? v.ToString("N" + d, PtBr) : v.ToString("0.###", PtBr);
        return s.Unit.Length > 0 ? $"{txt} {s.Unit}" : txt;
    }

    private void UpdateStats()
    {
        if (SelectedSeries is not { } s) { WindowStats = ""; return; }
        var d = Load(s, 20000);
        if (d.Values.Length == 0) { WindowStats = "Sem amostras na janela."; return; }
        WindowStats = $"Mín. {FormatValue(s, d.Values.Min())} · Máx. {FormatValue(s, d.Values.Max())} · Média {FormatValue(s, d.Values.Average())} · {d.Values.Length.ToString("N0", PtBr)} amostras";
    }

    // ── Séries ───────────────────────────────────────────────────────────────

    public void AddSeries(IEnumerable<SeriesKey> keys)
    {
        foreach (var k in keys)
        {
            if (Series.Any(s => s.Key == k)) continue;
            var s = new ChartSeriesViewModel { Key = k, Color = Palette[_colorIndex++ % Palette.Length] };
            Describe(s);
            Series.Add(s);
        }
        OnPropertyChanged(nameof(IsEmpty));
        SelectedSeries ??= Series.FirstOrDefault();
        Refresh(refit: true);
    }

    /// <summary>Nome e formato vêm da tag do device (se o canal for um device com tags).</summary>
    private void Describe(ChartSeriesViewModel s)
    {
        var k = s.Key;
        var device = _ws.Devices.Devices.FirstOrDefault(d => d.Config.Name == k.Channel || k.Channel.StartsWith(d.Config.Name + " · ", StringComparison.Ordinal));
        var tag = device?.Config.FindTag(k.Table, k.Address);
        string addr = AddressFormat.Format(k.Table, k.Address, _ws.Settings.AddressNotation);
        s.Tag = tag;
        s.Name = tag is { Name.Length: > 0 } ? tag.Name : addr;
        s.Unit = tag?.Unit ?? "";
        s.Source = $"{k.Channel} · escravo {k.Unit} · {addr}" + (tag is { } t && (t.HasScaling || t.RegisterCount > 1) ? $" · {DataTableViewModel.FormatLabel(k.Table, t)}" : "");
    }

    [RelayCommand]
    private void PickSeries()
    {
        var existing = Series.Select(s => s.Key).ToHashSet();
        var n = _ws.Settings.AddressNotation;
        var options = _ws.Store.ListSeries()
            .Select(i => new SeriesKey(i.Channel, i.UnitId, i.Table, i.Address))
            .Where(k => !existing.Contains(k))
            .Select(k =>
            {
                var probe = new ChartSeriesViewModel { Key = k, Color = "" };
                Describe(probe);
                return new SeriesOption { Key = k.Id, Name = probe.Name, Source = probe.Source, Points = "" };
            }).ToList();
        var dlg = new SeriesPickerViewModel(options);
        if (!_dialogs.Show(dlg)) return;
        AddSeries(dlg.Options.Where(o => o.IsChecked).Select(o => SeriesKey.TryParse(o.Key, out var k) ? k : default).Where(k => k.Channel is not null));
    }

    [RelayCommand]
    private void RemoveSeries(ChartSeriesViewModel? s)
    {
        s ??= SelectedSeries;
        if (s is null) return;
        Series.Remove(s);
        if (SelectedSeries == s) SelectedSeries = Series.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
        Refresh(refit: true);
    }

    [RelayCommand]
    private void ClearSeries()
    {
        Series.Clear();
        SelectedSeries = null;
        _colorIndex = 0;
        OnPropertyChanged(nameof(IsEmpty));
        Refresh(refit: true);
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var visible = Series.Where(s => s.IsVisible).ToList();
        if (visible.Count == 0) { _dialogs.ShowInfo("Exportar CSV", "Nenhuma série visível."); return; }
        var path = _dialogs.SaveFile("Exportar CSV", "CSV (*.csv)|*.csv", $"tendencias-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (path is null) return;
        try
        {
            using var w = new StreamWriter(path, false, new UTF8Encoding(true));
            w.WriteLine("Horario;Serie;Origem;Valor;Unidade");
            foreach (var s in visible)
            {
                var d = Load(s, int.MaxValue);
                for (int i = 0; i < d.Times.Length; i++)
                    w.WriteLine($"{d.Times[i]:dd/MM/yyyy HH:mm:ss.fff};{s.Name};{s.Source};{d.Values[i].ToString("0.######", PtBr)};{s.Unit}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError("Exportar CSV", e.Message); }
    }

    /// <summary>A tela salva a imagem (precisa do controle do gráfico).</summary>
    public event Action<string>? SaveImageRequested;

    [RelayCommand]
    private void SaveImage()
    {
        var path = _dialogs.SaveFile("Salvar imagem", "PNG (*.png)|*.png", $"tendencias-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        if (path is not null) SaveImageRequested?.Invoke(path);
    }

    /// <summary>Nomes e notação mudaram (tag editada, configurações).</summary>
    public void RefreshNames()
    {
        foreach (var s in Series) Describe(s);
        Refresh(refit: false);
    }

    public void Dispose() => _timer.Dispose();
}
