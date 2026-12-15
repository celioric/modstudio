using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModStudio.Presentation.ViewModels;
using ScottPlot;

namespace ModStudio.App.Views;

/// <summary>
/// Desenho das tendências com o ScottPlot (o mesmo do GRTD2000): uma curva por série,
/// eixo X em hora, um eixo Y por unidade (a primeira à esquerda, as outras à direita).
/// </summary>
public partial class ChartsView : UserControl
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private ChartsViewModel? _vm;
    private readonly List<(ChartSeriesViewModel Series, SeriesData Data)> _drawn = [];
    /// <summary>Eixos à direita criados para unidades extras. O eixo direito padrão do ScottPlot
    /// fica sempre (escondido): sem ele, <c>Axes.Right</c> lança "Sequence contains no matching element".</summary>
    private readonly List<IYAxis> _extraAxes = [];
    private bool _dragging;
    private Point _downAt;

    public ChartsView()
    {
        InitializeComponent();
        StylePlot();
        DataContextChanged += (_, _) => Attach(DataContext as ChartsViewModel);
        Loaded += (_, _) => { Attach(DataContext as ChartsViewModel); Redraw(true); };
        Unloaded += (_, _) => Attach(null);

        Plot.PreviewMouseWheel += (_, _) => StopLive();
        Plot.PreviewMouseLeftButtonDown += (_, e) => { _dragging = true; _downAt = e.GetPosition(Plot); };
        Plot.PreviewMouseLeftButtonUp += (_, _) => _dragging = false;
        Plot.MouseMove += OnPlotMouseMove;
        Plot.MouseDoubleClick += (_, _) => { Plot.Plot.Axes.AutoScale(); Plot.Refresh(); };
    }

    private void Attach(ChartsViewModel? vm)
    {
        if (_vm == vm) return;
        if (_vm is not null) { _vm.Invalidated -= Redraw; _vm.SaveImageRequested -= SaveImage; }
        _vm = vm;
        if (_vm is not null) { _vm.Invalidated += Redraw; _vm.SaveImageRequested += SaveImage; }
    }

    private void StylePlot()
    {
        var p = Plot.Plot;
        p.FigureBackground.Color = Colors.White;
        p.DataBackground.Color = Colors.White;
        p.Axes.Color(Color.FromHex("#6B7780"));
        p.Grid.MajorLineColor = Color.FromHex("#E6E9EC");
        p.Axes.DateTimeTicksBottom();
        Plot.Refresh();
    }

    private void Redraw(bool refit)
    {
        if (_vm is null) return;
        var p = Plot.Plot;
        p.Clear();
        foreach (var axis in _extraAxes) p.Axes.Remove(axis);
        _extraAxes.Clear();
        p.Axes.Right.IsVisible = false;
        p.Axes.Left.Label.Text = "";
        _drawn.Clear();

        var axes = new Dictionary<string, IYAxis>();
        foreach (var s in _vm.Series.Where(s => s.IsVisible))
        {
            var d = _vm.Load(s);
            _drawn.Add((s, d));
            if (d.Times.Length == 0) continue;
            var xs = d.Times.Select(t => t.ToOADate()).ToArray();
            var sc = p.Add.Scatter(xs, d.Values);
            sc.Color = Color.FromHex(s.Color);
            sc.LineWidth = 1.6f;
            sc.MarkerSize = 0;
            sc.ConnectStyle = s.Key.Table is ModStudio.Core.Analysis.DataTable.Coil or ModStudio.Core.Analysis.DataTable.DiscreteInput
                ? ConnectStyle.StepHorizontal : ConnectStyle.Straight;

            string unit = s.Unit;
            if (!axes.TryGetValue(unit, out var y))
            {
                if (axes.Count == 0) { y = p.Axes.Left; }
                else { y = p.Axes.AddRightAxis(); _extraAxes.Add(y); }
                y.Label.Text = unit;
                axes[unit] = y;
            }
            sc.Axes.YAxis = y;
        }

        if (refit || _vm.IsLive)
        {
            p.Axes.AutoScale();
            var (from, to) = _vm.Window();
            if (from is { } f) p.Axes.SetLimitsX(f.ToLocalTime().ToOADate(), (to ?? DateTime.UtcNow).ToLocalTime().ToOADate());
        }
        Plot.Refresh();
    }

    private void StopLive()
    {
        if (_vm is { IsLive: true }) _vm.ToggleLiveCommand.Execute(null);
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(Plot);
        if (_dragging && (pos - _downAt).Length > 4) StopLive();
        if (_drawn.Count == 0) return;

        float scale = (float)Plot.DisplayScale;
        var c = Plot.Plot.GetCoordinates(new Pixel((float)pos.X * scale, (float)pos.Y * scale));
        if (c.X < 1 || c.X > 2958465) return;   // fora da faixa de datas do OLE
        var at = DateTime.FromOADate(c.X);
        var parts = new List<string> { at.ToString("HH:mm:ss", CultureInfo.InvariantCulture) };
        foreach (var (s, d) in _drawn)
        {
            if (d.Times.Length == 0) continue;
            int i = Array.BinarySearch(d.Times, at);
            if (i < 0) i = Math.Clamp(~i - 1, 0, d.Times.Length - 1);
            parts.Add($"{s.Name} {d.Values[i].ToString("0.###", PtBr)}{(s.Unit.Length > 0 ? " " + s.Unit : "")}");
        }
        CursorText.Text = string.Join("  ·  ", parts);
    }

    private void SaveImage(string path)
    {
        try
        {
            int w = Math.Max(800, (int)Plot.ActualWidth), h = Math.Max(500, (int)Plot.ActualHeight);
            Plot.Plot.SavePng(path, w, h);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Salvar imagem", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSeriesClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not null && sender is FrameworkElement { DataContext: ChartSeriesViewModel s }) _vm.SelectedSeries = s;
    }

    private void OnVisibilityClick(object sender, RoutedEventArgs e) => Redraw(false);
}
