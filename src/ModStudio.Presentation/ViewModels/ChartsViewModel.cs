using System.Globalization;
using System.Text;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Presentation.Services;
using ModStudio.Storage;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Uma curva no gráfico (uma "pena").</summary>
public sealed partial class ChartSeriesViewModel : ObservableObject
{
    public required SeriesKey Key { get; init; }
    [ObservableProperty] private string _color = "#F5821F";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _unit = "";
    [ObservableProperty] private bool _isVisible = true;
    /// <summary>Multiplica por −1 (ex.: potência que é negativa em operação normal).</summary>
    [ObservableProperty] private bool _invert;
    [ObservableProperty] private string _lastValue = "—";
    [ObservableProperty] private string _cursor1 = "—";
    [ObservableProperty] private string _cursor2 = "—";
    [ObservableProperty] private string _delta = "—";
    [ObservableProperty] private string _min = "—";
    [ObservableProperty] private string _max = "—";
    [ObservableProperty] private string _mean = "—";
    public RegisterTag? Tag { get; set; }

    /// <summary>Faixa de engenharia da tag, já com a inversão (×−1) aplicada.</summary>
    public (double? Min, double? Max) Range => Tag is not { } t ? (null, null)
        : Invert ? (-t.Max, -t.Min) : (t.Min, t.Max);

    /// <summary>
    /// Limites fixos de um eixo Y compartilhado por <paramref name="series"/>: um lado só fica fixo
    /// quando todas as séries do eixo o definem (o mais amplo vale); senão, segue os dados.
    /// </summary>
    public static (double? Min, double? Max) AxisRange(IReadOnlyCollection<ChartSeriesViewModel> series)
    {
        if (series.Count == 0) return (null, null);
        var ranges = series.Select(s => s.Range).ToList();
        double? lo = ranges.All(r => r.Min is not null) ? ranges.Min(r => r.Min) : null;
        double? hi = ranges.All(r => r.Max is not null) ? ranges.Max(r => r.Max) : null;
        if (lo is { } a && hi is { } b && a >= b) return (null, null);
        return (lo, hi);
    }
}

/// <summary>Pontos já convertidos para o gráfico (horário local, valor de engenharia).</summary>
public sealed record SeriesData(DateTime[] Times, double[] Values)
{
    public static readonly SeriesData Empty = new([], []);

    /// <summary>Índice da amostra mais próxima de <paramref name="t"/> (−1 se vazia).</summary>
    public int Nearest(DateTime t)
    {
        if (Times.Length == 0) return -1;
        int i = Array.BinarySearch(Times, t);
        if (i >= 0) return i;
        i = ~i;
        if (i <= 0) return 0;
        if (i >= Times.Length) return Times.Length - 1;
        return t - Times[i - 1] <= Times[i] - t ? i - 1 : i;
    }
}

/// <summary>
/// Tela "Gráficos de tendência", com base de tempo (valor + s/min/h), ao vivo ou pausado, voltar/avançar uma janela, dois cursores de
/// leitura com Δ e Δt, e por pena Atual, Mín, Máx e Média do trecho visível.
/// Os dados vêm do banco temporário; o desenho (ScottPlot) fica na tela.
/// </summary>
public sealed partial class ChartsViewModel : PageViewModel, IDisposable
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal
    public static readonly IReadOnlyList<string> Palette =
        ["#F5821F", "#2F7DB8", "#2E9E5B", "#8E5BB5", "#C0392B", "#1A9C9C", "#9C6B3C", "#7A8790", "#D4A017", "#E84393", "#2F3A42", "#00A8E8"];
    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;
    private readonly IDisposable _timer;
    private readonly Dictionary<ChartSeriesViewModel, SeriesData> _data = [];
    private DateTime _loadedFrom, _loadedTo;
    private int _colorIndex;
    private DateTime? _c1, _c2;
    private Func<DateTime> _now = () => DateTime.Now;

    public ChartsViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs)
    {
        _ws = ws;
        _dialogs = dialogs;
        _viewTo = DateTime.Now;
        _viewFrom = _viewTo - TimeSpan.FromMinutes(5);
        _timer = ui.StartTimer(TimeSpan.FromSeconds(1), () => { if (IsVisible && IsLive) Refresh(); });
    }

    /// <summary>Relógio substituível nos testes.</summary>
    internal Func<DateTime> Clock { get => _now; set => _now = value; }

    public override string Title => Strings.Chart_Title;

    public ObservableCollection<ChartSeriesViewModel> Series { get; } = [];
    public IReadOnlyList<string> WindowUnits { get; } = ["s", "min", "h"];

    // ── Base de tempo ────────────────────────────────────────────────────────

    /// <summary>Largura da janela no campo "Tempo" (com <see cref="WindowUnit"/>).</summary>
    [ObservableProperty] private double _windowValue = 5;
    [ObservableProperty] private string _windowUnit = "min";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LiveLabel), nameof(StatusText))] private bool _isLive = true;
    [ObservableProperty] private ChartSeriesViewModel? _selectedSeries;
    [ObservableProperty] private string _cursorTimeText = "";
    [ObservableProperty] private string _infoText = "";
    [ObservableProperty] private bool _cursorsVisible;
    /// <summary>Posição dos cursores como fração da largura visível: ficam parados enquanto os
    /// dados rolam, e sobrevivem à troca de tela (a tela do gráfico é recriada a cada visita).</summary>
    public double CursorFrac1 { get; set; } = 1.0 / 3.0;
    public double CursorFrac2 { get; set; } = 2.0 / 3.0;
    [ObservableProperty] private bool _gridVisible = true;

    /// <summary>Trecho mostrado no eixo X (horário local).</summary>
    [ObservableProperty] private DateTime _viewFrom;
    [ObservableProperty] private DateTime _viewTo;

    public TimeSpan WindowSpan => WindowUnit switch
    {
        "s" => TimeSpan.FromSeconds(Math.Clamp(WindowValue, 1, 86400)),
        "h" => TimeSpan.FromHours(Math.Clamp(WindowValue, 1.0 / 60, 72)),
        _   => TimeSpan.FromMinutes(Math.Clamp(WindowValue, 1.0 / 60, 4320)),
    };

    public string LiveLabel => IsLive ? Strings.Chart_Pause : Strings.Chart_Live;
    public string StatusText => IsLive ? Strings.Chart_StatusLive : Strings.Chart_StatusPaused;
    public bool IsEmpty => Series.Count == 0;

    /// <summary>Dados ou trecho mudaram: a tela redesenha. O bool diz se deve reajustar o eixo Y.</summary>
    public event Action<bool>? Invalidated;

    private bool _suspendApply;
    partial void OnWindowValueChanged(double value) { if (!_suspendApply) ApplyWindow(); }
    partial void OnWindowUnitChanged(string value) { if (!_suspendApply) ApplyWindow(); }

    /// <summary>Novo valor no campo Tempo: ao vivo ancora no agora; pausado mantém a borda direita.</summary>
    private void ApplyWindow()
    {
        var right = IsLive ? _now() : ViewTo;
        SetViewCore(right - WindowSpan, right);
        Refresh(refitY: true);
    }

    protected override void OnShown() => Refresh(refitY: true);

    [RelayCommand]
    private void ToggleLive()
    {
        IsLive = !IsLive;
        if (IsLive) Refresh(refitY: true);
    }

    /// <summary>Encaixar: volta ao vivo, na largura do campo Tempo.</summary>
    [RelayCommand]
    private void Fit()
    {
        IsLive = true;
        Refresh(refitY: true);
    }

    /// <summary>Tudo o que há no banco para as séries do gráfico.</summary>
    [RelayCommand]
    private void ShowAll()
    {
        var keys = Series.Select(s => s.Key).ToHashSet();
        var infos = _ws.Store.ListSeries().Where(i => keys.Contains(new SeriesKey(i.Channel, i.UnitId, i.Table, i.Address))).ToList();
        if (infos.Count == 0) return;
        IsLive = false;
        var from = infos.Min(i => i.First).ToLocalTime();
        var to = infos.Max(i => i.Last).ToLocalTime();
        if (to - from < TimeSpan.FromSeconds(10)) to = from + TimeSpan.FromSeconds(10);
        SetViewCore(from, to);
        Refresh(refitY: true);
    }

    /// <summary>Atalhos da base de tempo (5 min, 15 min, 1 h, 8 h).</summary>
    public IReadOnlyList<string> Presets { get; } = ["1 min", "5 min", "15 min", "1 h", "8 h"];

    [RelayCommand]
    private void SetPreset(string preset)
    {
        var parts = preset.Split(' ');
        _suspendApply = true;
        WindowUnit = parts[1];
        WindowValue = double.Parse(parts[0], CultureInfo.InvariantCulture);
        _suspendApply = false;
        ApplyWindow();
    }

    /// <summary>Seleção de período De / Até.</summary>
    [RelayCommand]
    private void PickPeriod()
    {
        var keys = Series.Select(s => s.Key).ToHashSet();
        var infos = _ws.Store.ListSeries().Where(i => keys.Contains(new SeriesKey(i.Channel, i.UnitId, i.Table, i.Address))).ToList();
        var dlg = new PeriodPickerViewModel(ViewFrom, ViewTo,
            infos.Count > 0 ? infos.Min(i => i.First).ToLocalTime() : null,
            infos.Count > 0 ? infos.Max(i => i.Last).ToLocalTime() : null);
        if (!_dialogs.Show(dlg)) return;
        SetPeriod(dlg.FromValue, dlg.ToValue);
    }

    /// <summary>Mostra um período fixo (pausa o ao vivo e recarrega do banco).</summary>
    public void SetPeriod(DateTime from, DateTime to)
    {
        if (to <= from) return;
        IsLive = false;
        SetViewCore(from, to);
        Refresh(refitY: true);
    }

    [RelayCommand] private void StepBack() => StepWindow(-1);
    [RelayCommand] private void StepForward() => StepWindow(+1);

    /// <summary>◄ ►: anda uma largura de janela; ao alcançar o presente, volta ao vivo.</summary>
    private void StepWindow(int dir)
    {
        var span = ViewTo - ViewFrom;
        var from = ViewFrom + dir * span;
        var to = from + span;
        var now = _now();
        if (dir > 0 && to >= now)
        {
            IsLive = true;
            Refresh(refitY: true);
            return;
        }
        IsLive = false;
        SetViewCore(from, to);
        Refresh(refitY: true);
    }

    /// <summary>
    /// A tela mudou o trecho (zoom, arrasto, roda do mouse, zoom por área). Sai do ao vivo
    /// e recarrega só se o trecho saiu do que já está carregado ou mudou muito de escala.
    /// </summary>
    public void SetView(DateTime from, DateTime to)
    {
        if (to <= from) return;
        IsLive = false;
        SetViewCore(from, to);
        var span = to - from;
        var loaded = _loadedTo - _loadedFrom;
        bool reload = from < _loadedFrom || to > _loadedTo || span.Ticks * 6 < loaded.Ticks;
        if (reload) Reload();
        UpdateReadings();
        Invalidated?.Invoke(false);
    }

    private void SetViewCore(DateTime from, DateTime to)
    {
        ViewFrom = from;
        ViewTo = to;
    }

    // ── Dados ────────────────────────────────────────────────────────────────

    public void Refresh(bool refitY = false)
    {
        if (IsLive)
        {
            var now = _now();
            SetViewCore(now - WindowSpan, now);
        }
        Reload();
        UpdateReadings();
        Invalidated?.Invoke(refitY || IsLive);
    }

    /// <summary>Carrega o trecho visível com folga de uma janela para cada lado (pan sem recarregar).</summary>
    private void Reload()
    {
        var span = ViewTo - ViewFrom;
        _loadedFrom = ViewFrom - span;
        _loadedTo = IsLive ? ViewTo : ViewTo + span;
        _data.Clear();
        foreach (var s in Series) _data[s] = LoadRange(s, _loadedFrom, _loadedTo, 6000);
    }

    /// <summary>Pontos já carregados da série (horário local, valor exibido).</summary>
    public SeriesData DataOf(ChartSeriesViewModel s) => _data.TryGetValue(s, out var d) ? d : SeriesData.Empty;

    /// <summary>Pontos da série no trecho visível (testes e exportação).</summary>
    public SeriesData Load(ChartSeriesViewModel s, int maxPoints = 4000) =>
        LoadRange(s, IsLive ? _now() - WindowSpan : ViewFrom, IsLive ? null : ViewTo, maxPoints);

    private SeriesData LoadRange(ChartSeriesViewModel s, DateTime fromLocal, DateTime? toLocal, int maxPoints)
    {
        DateTime from = fromLocal.ToUniversalTime();
        DateTime? to = toLocal?.ToUniversalTime();
        var k = s.Key;
        var raw = _ws.Store.GetSeries(k.Channel, k.Unit, k.Table, k.Address, from, to, maxPoints == int.MaxValue ? null : maxPoints);
        double sign = s.Invert ? -1 : 1;

        var tag = s.Tag;
        int count = tag?.RegisterCount ?? 1;
        if (count == 1 || k.Table is DataTable.Coil or DataTable.DiscreteInput)
        {
            var times = new DateTime[raw.Count];
            var values = new double[raw.Count];
            for (int i = 0; i < raw.Count; i++)
            {
                times[i] = raw[i].Timestamp.ToLocalTime();
                values[i] = sign * (k.Table is DataTable.Coil or DataTable.DiscreteInput ? raw[i].Value
                          : tag is null ? (short)raw[i].Value
                          : TagFormatter.Value(tag, [raw[i].Value]));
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
            v2.Add(sign * TagFormatter.Value(tag!, regs));
        }
        return new SeriesData(t2.ToArray(), v2.ToArray());
    }

    public string FormatValue(ChartSeriesViewModel s, double v)
    {
        string txt = s.Tag?.Decimals is int d ? v.ToString("N" + d, PtBr) : v.ToString("0.###", PtBr);
        return s.Unit.Length > 0 ? $"{txt} {s.Unit}" : txt;
    }

    // ── Cursores de leitura e estatísticas do trecho visível ─────────────────

    /// <summary>A tela informa onde estão os dois cursores (null = escondidos).</summary>
    public void SetCursors(DateTime? c1, DateTime? c2)
    {
        _c1 = c1;
        _c2 = c2;
        CursorsVisible = c1 is not null && c2 is not null;
        UpdateCursorReadings();
    }

    private void UpdateReadings()
    {
        // "Atual" é a última leitura gravada, mesmo com o gráfico pausado mostrando o passado.
        var infos = IsLive ? null : _ws.Store.ListSeries();
        foreach (var s in Series)
        {
            var d = DataOf(s);
            s.LastValue = IsLive
                ? (d.Values.Length > 0 ? FormatValue(s, d.Values[^1]) : "—")
                : LatestText(s, infos!);
            double mn = double.MaxValue, mx = double.MinValue, sum = 0;
            int n = 0;
            for (int i = 0; i < d.Times.Length; i++)
            {
                if (d.Times[i] < ViewFrom || d.Times[i] > ViewTo) continue;
                double v = d.Values[i];
                if (v < mn) mn = v;
                if (v > mx) mx = v;
                sum += v;
                n++;
            }
            s.Min = n > 0 ? FormatValue(s, mn) : "—";
            s.Max = n > 0 ? FormatValue(s, mx) : "—";
            s.Mean = n > 0 ? FormatValue(s, sum / n) : "—";
        }
        UpdateCursorReadings();
        int visible = Series.Count(s => s.IsVisible);
        long points = Series.Sum(s => (long)DataOf(s).Times.Length);
        InfoText = UiLanguage.F(Strings.Chart_Info, visible, Series.Count, FormatSpan(ViewTo - ViewFrom), points);
    }

    private string LatestText(ChartSeriesViewModel s, IReadOnlyList<SeriesInfo> infos)
    {
        var k = s.Key;
        var info = infos.FirstOrDefault(i => i.Channel == k.Channel && i.UnitId == k.Unit && i.Table == k.Table && i.Address == k.Address);
        if (info is null) return "—";
        var last = LoadRange(s, info.Last.ToLocalTime().AddSeconds(-2), null, int.MaxValue);
        return last.Values.Length > 0 ? FormatValue(s, last.Values[^1]) : "—";
    }

    private void UpdateCursorReadings()
    {
        if (_c1 is not { } c1 || _c2 is not { } c2)
        {
            CursorTimeText = "";
            foreach (var s in Series) { s.Cursor1 = "—"; s.Cursor2 = "—"; s.Delta = "—"; }
            return;
        }
        foreach (var s in Series)
        {
            var d = DataOf(s);
            int i1 = d.Nearest(c1), i2 = d.Nearest(c2);
            if (i1 < 0 || i2 < 0) { s.Cursor1 = "—"; s.Cursor2 = "—"; s.Delta = "—"; continue; }
            s.Cursor1 = FormatValue(s, d.Values[i1]);
            s.Cursor2 = FormatValue(s, d.Values[i2]);
            // Sinal preservado: C2 − C1 diz também a direção da variação.
            s.Delta = FormatValue(s, d.Values[i2] - d.Values[i1]);
        }
        var dt = c2 > c1 ? c2 - c1 : c1 - c2;
        CursorTimeText = $"C1 {c1:HH:mm:ss.f}  ·  C2 {c2:HH:mm:ss.f}  ·  Δt {FormatSpan(dt)}";
    }

    /// <summary>Intervalo curto: 2,4 s · 1m 38s · 1h 05m.</summary>
    public static string FormatSpan(TimeSpan d)
    {
        if (d.TotalSeconds < 60) return d.TotalSeconds.ToString("0.#", PtBr) + " s";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}m {d.Seconds:00}s";
        return $"{(int)d.TotalHours}h {d.Minutes:00}m";
    }

    partial void OnSelectedSeriesChanged(ChartSeriesViewModel? value) { }

    // ── Séries ───────────────────────────────────────────────────────────────

    public void AddSeries(IEnumerable<SeriesKey> keys)
    {
        foreach (var k in keys)
        {
            if (Series.Any(s => s.Key == k)) continue;
            var s = new ChartSeriesViewModel { Key = k, Color = Palette[_colorIndex++ % Palette.Count] };
            Describe(s);
            s.PropertyChanged += OnSeriesPropertyChanged;
            Series.Add(s);
        }
        OnPropertyChanged(nameof(IsEmpty));
        SelectedSeries ??= Series.FirstOrDefault();
        Refresh(refitY: true);
    }

    private void OnSeriesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not ChartSeriesViewModel s) return;
        switch (e.PropertyName)
        {
            case nameof(ChartSeriesViewModel.Invert):
                _data[s] = LoadRange(s, _loadedFrom, _loadedTo, 6000);
                UpdateReadings();
                Invalidated?.Invoke(true);
                break;
            case nameof(ChartSeriesViewModel.IsVisible):
                UpdateReadings();
                Invalidated?.Invoke(true);
                break;
            case nameof(ChartSeriesViewModel.Color):
                Invalidated?.Invoke(false);
                break;
        }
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
        s.Source = $"{k.Channel} · Slave (Data Server) {k.Unit} · {addr}" + (tag is { } t && (t.HasScaling || t.RegisterCount > 1) ? $" · {DataTableViewModel.FormatLabel(k.Table, t)}" : "");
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
                var probe = new ChartSeriesViewModel { Key = k };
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
        s.PropertyChanged -= OnSeriesPropertyChanged;
        Series.Remove(s);
        _data.Remove(s);
        if (SelectedSeries == s) SelectedSeries = Series.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
        Refresh(refitY: true);
    }

    [RelayCommand]
    private void ClearSeries()
    {
        foreach (var s in Series) s.PropertyChanged -= OnSeriesPropertyChanged;
        Series.Clear();
        _data.Clear();
        SelectedSeries = null;
        _colorIndex = 0;
        OnPropertyChanged(nameof(IsEmpty));
        Refresh(refitY: true);
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var visible = Series.Where(s => s.IsVisible).ToList();
        if (visible.Count == 0) { _dialogs.ShowInfo(Strings.Common_ExportCsv, Strings.Chart_NoVisible); return; }
        // Exporta o trecho visível (o que está na tela), com todas as amostras, sem redução.
        var path = _dialogs.SaveFile(Strings.Common_ExportCsv, "CSV (*.csv)|*.csv", $"tendencias-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (path is null) return;
        try
        {
            using var w = new StreamWriter(path, false, new UTF8Encoding(true));
            w.WriteLine("Horario;Serie;Origem;Valor;Unidade");
            foreach (var s in visible)
            {
                var d = LoadRange(s, ViewFrom, IsLive ? null : ViewTo, int.MaxValue);
                for (int i = 0; i < d.Times.Length; i++)
                    w.WriteLine($"{d.Times[i]:dd/MM/yyyy HH:mm:ss.fff};{s.Name};{s.Source};{d.Values[i].ToString("0.######", CultureInfo.GetCultureInfo("pt-BR"))};{s.Unit}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError(Strings.Common_ExportCsv, e.Message); }
    }

    /// <summary>A tela salva a imagem (precisa do controle do gráfico).</summary>
    public event Action<string>? SaveImageRequested;

    [RelayCommand]
    private void SaveImage()
    {
        var path = _dialogs.SaveFile(Strings.Chart_SaveImage, "PNG (*.png)|*.png", $"tendencias-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        if (path is not null) SaveImageRequested?.Invoke(path);
    }

    /// <summary>Nomes e notação mudaram (tag editada, configurações).</summary>
    public void RefreshNames()
    {
        foreach (var s in Series) Describe(s);
        Refresh(refitY: false);
    }

    public void Dispose() => _timer.Dispose();
}
