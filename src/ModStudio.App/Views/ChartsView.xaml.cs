using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModStudio.Presentation.ViewModels;
using ScottPlot;
using WMedia = System.Windows.Media;

namespace ModStudio.App.Views;

/// <summary>
/// Desenho das tendências com o ScottPlot:
/// dois cursores de leitura arrastáveis (posição guardada como fração da largura visível,
/// então ficam parados enquanto os dados rolam), cruz que segue o mouse, Zoom −/+, zoom por
/// área, grade, um eixo Y por unidade e imagem PNG com a tabela de leituras.
/// O estado que precisa sobreviver à troca de tela (cursores, grade, trecho) fica no ViewModel.
/// </summary>
public partial class ChartsView : UserControl
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    /// <summary>Cor do tema atual (Brand.xaml ou Themes/Dark.xaml) para o ScottPlot.</summary>
    private static Color Theme(string key) =>
        Brushes2.Get(key) is WMedia.SolidColorBrush { Color: var c } ? new Color(c.R, c.G, c.B, c.A) : Colors.Gray;
    private static readonly Color ZoomRectColor = Color.FromHex("#2F7DB8");
    /// <summary>Folga, em pixels, para o clique agarrar um cursor.</summary>
    private const double CursorGrabPx = 10;

    private ChartsViewModel? _vm;
    private readonly List<ScottPlot.Plottables.Scatter> _scatters = [];
    private readonly List<(ChartSeriesViewModel Series, IYAxis Axis)> _drawn = [];
    private readonly Dictionary<string, IYAxis> _unitAxes = [];
    private readonly List<IYAxis> _extraAxes = [];
    private readonly ScottPlot.Plottables.VerticalLine _cursor1;
    private readonly ScottPlot.Plottables.VerticalLine _cursor2;
    private readonly ScottPlot.Plottables.Crosshair _crosshair;
    private readonly DispatcherTimer _syncTimer;

    private int _draggingCursor;            // 0 = nenhum, 1 ou 2
    private bool _areaZoom, _areaDragging, _panCandidate;
    private Point _downAt;
    private Pixel _areaStart;
    private ScottPlot.Plottables.Rectangle? _zoomRect;
    private bool _syncingCursors;
    private ChartSeriesViewModel? _colorTarget;

    public ChartsView()
    {
        InitializeComponent();

        var p = Plot.Plot;
        // Cores do tema: a tela é recriada quando o tema muda.
        p.FigureBackground.Color = Theme("SurfaceBrush");
        p.DataBackground.Color = Theme("SurfaceBrush");
        p.Grid.MajorLineColor = Theme("ChartGridBrush");
        p.Axes.DateTimeTicksBottom();             // cria um eixo novo: a cor vem depois
        p.Axes.Color(Theme("MutedTextBrush"));
        p.Axes.Right.IsVisible = false;
        UsePointDecimal(p.Axes.Left);
        Plot.UserInputProcessor.DoubleLeftClickBenchmark(false);

        _crosshair = p.Add.Crosshair(0, 0);
        _crosshair.IsVisible = false;
        _crosshair.LineWidth = 1f;
        _crosshair.LineColor = Theme("NeutralBrush");
        _crosshair.EnableAutoscale = false;

        _cursor1 = NewCursor(Theme("Cursor1Brush"), "1");
        _cursor2 = NewCursor(Theme("Cursor2Brush"), "2");
        p.RenderManager.RenderStarting += OnRenderStarting;
        BuildMenu();

        // Roda do mouse e arrasto do ScottPlot mudam o trecho: avisa o ViewModel quando param.
        _syncTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => SyncViewFromPlot(), Dispatcher);
        _syncTimer.Stop();

        DataContextChanged += (_, _) => Attach(DataContext as ChartsViewModel);
        Loaded += (_, _) => { Attach(DataContext as ChartsViewModel); Redraw(true); };
        Unloaded += (_, _) => { _syncTimer.Stop(); Attach(null); };

        Plot.PreviewMouseWheel += (_, _) => { StopLive(); RestartSync(); };
        Plot.PreviewMouseLeftButtonDown += OnPlotMouseDown;
        Plot.PreviewMouseLeftButtonUp += OnPlotMouseUp;
        Plot.PreviewMouseRightButtonUp += (_, _) => RestartSync();
        Plot.MouseMove += OnPlotMouseMove;
        Plot.MouseLeave += (_, _) => { _crosshair.IsVisible = false; Plot.Refresh(); };
        Plot.MouseDoubleClick += (_, _) => _vm?.FitCommand.Execute(null);
    }

    private ScottPlot.Plottables.VerticalLine NewCursor(Color color, string label)
    {
        var c = Plot.Plot.Add.VerticalLine(0);
        c.LineWidth = 1.5f;
        c.LineColor = color;
        c.LinePattern = LinePattern.Dashed;
        c.LabelText = label;
        c.LabelBackgroundColor = color;
        c.LabelFontColor = Colors.White;
        c.IsVisible = false;
        c.EnableAutoscale = false;
        return c;
    }

    private void Attach(ChartsViewModel? vm)
    {
        if (_vm == vm) return;
        if (_vm is not null) { _vm.Invalidated -= Redraw; _vm.SaveImageRequested -= SaveImage; }
        _vm = vm;
        if (_vm is not null) { _vm.Invalidated += Redraw; _vm.SaveImageRequested += SaveImage; }
    }

    // ── Desenho ──────────────────────────────────────────────────────────────

    private void Redraw(bool refitY)
    {
        if (_vm is null) return;
        var p = Plot.Plot;
        foreach (var s in _scatters) p.Remove(s);
        _scatters.Clear();
        _drawn.Clear();

        // Eixos por unidade ficam de um redesenho para o outro: assim o zoom em Y feito pelo
        // técnico não se perde a cada segundo. Só recomeçam quando o gráfico fica vazio.
        if (_vm.Series.Count == 0) ResetAxes();
        var used = new HashSet<IYAxis>();

        foreach (var s in _vm.Series)
        {
            var axis = AxisFor(s.Unit);
            if (!s.IsVisible) continue;
            used.Add(axis);
            _drawn.Add((s, axis));
            var d = _vm.DataOf(s);
            if (d.Times.Length == 0) continue;
            var xs = new double[d.Times.Length];
            for (int i = 0; i < xs.Length; i++) xs[i] = d.Times[i].ToOADate();
            var sc = p.Add.Scatter(xs, d.Values);
            sc.Color = Color.FromHex(s.Color);
            sc.LineWidth = 1.6f;
            sc.MarkerSize = 0;
            // Reta entre amostras; bobinas e entradas em degrau.
            sc.ConnectStyle = s.Key.Table is ModStudio.Core.Analysis.DataTable.Coil or ModStudio.Core.Analysis.DataTable.DiscreteInput
                ? ConnectStyle.StepHorizontal : ConnectStyle.Straight;
            sc.Axes.YAxis = axis;
            _scatters.Add(sc);
        }
        foreach (var (unit, axis) in _unitAxes) axis.IsVisible = used.Contains(axis) || (axis == p.Axes.Left);

        p.Axes.SetLimitsX(_vm.ViewFrom.ToOADate(), _vm.ViewTo.ToOADate());
        if (refitY) AutoScaleY();
        p.Grid.IsVisible = _vm.GridVisible;
        ApplyCursorVisibility();
        Plot.Refresh();
    }

    /// <summary>Rótulos do eixo Y com ponto decimal e sem milhar, como o resto da interface.</summary>
    private static void UsePointDecimal(IYAxis axis) =>
        axis.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            LabelFormatter = v => v.ToString("0.########", ModStudio.Core.Data.NumberCulture.Value),
        };

    private IYAxis AxisFor(string unit)
    {
        if (_unitAxes.TryGetValue(unit, out var y)) return y;
        var p = Plot.Plot;
        if (_unitAxes.Count == 0) y = p.Axes.Left;
        else { y = p.Axes.AddRightAxis(); _extraAxes.Add(y); p.Axes.Color(Theme("MutedTextBrush")); }
        y.Label.Text = unit;
        UsePointDecimal(y);
        _unitAxes[unit] = y;
        return y;
    }

    private void ResetAxes()
    {
        // Só os eixos criados aqui: o eixo direito padrão do ScottPlot precisa existir
        // (Axes.Right procura por ele e lança exceção se faltar).
        foreach (var a in _extraAxes) Plot.Plot.Axes.Remove(a);
        _extraAxes.Clear();
        _unitAxes.Clear();
        Plot.Plot.Axes.Left.Label.Text = "";
    }

    /// <summary>
    /// Cada eixo Y se ajusta aos dados dentro do trecho visível, exceto o lado fixado pela faixa
    /// de engenharia (Mínimo/Máximo) das tags que estão nele.
    /// </summary>
    private void AutoScaleY()
    {
        if (_vm is null) return;
        foreach (var axis in _unitAxes.Values)
        {
            var (fixLo, fixHi) = ChartSeriesViewModel.AxisRange(_drawn.Where(x => x.Axis == axis).Select(x => x.Series).ToList());
            if (fixLo is { } lo0 && fixHi is { } hi0)
            {
                Plot.Plot.Axes.SetLimitsY(lo0, hi0, axis);
                continue;
            }
            double mn = double.MaxValue, mx = double.MinValue;
            foreach (var (s, a) in _drawn)
            {
                if (a != axis) continue;
                var d = _vm.DataOf(s);
                for (int i = 0; i < d.Times.Length; i++)
                {
                    if (d.Times[i] < _vm.ViewFrom || d.Times[i] > _vm.ViewTo) continue;
                    double v = d.Values[i];
                    if (v < mn) mn = v;
                    if (v > mx) mx = v;
                }
            }
            if (mn == double.MaxValue) continue;
            if (mn == mx) { mn -= 1; mx += 1; }
            double pad = (mx - mn) * 0.08;
            double bottom = fixLo ?? mn - pad, top = fixHi ?? mx + pad;
            if (bottom >= top) { bottom = mn - pad; top = mx + pad; }   // dados todos fora da faixa
            Plot.Plot.Axes.SetLimitsY(bottom, top, axis);
        }
    }

    // ── Trecho (zoom, arrasto, roda) ─────────────────────────────────────────

    private void RestartSync() { _syncTimer.Stop(); _syncTimer.Start(); }

    private void SyncViewFromPlot()
    {
        _syncTimer.Stop();
        if (_vm is null) return;
        var r = Plot.Plot.Axes.Bottom.Range;
        if (double.IsNaN(r.Min) || double.IsNaN(r.Max) || r.Max <= r.Min || r.Min < 1 || r.Max > 2958465) return;
        var from = DateTime.FromOADate(r.Min);
        var to = DateTime.FromOADate(r.Max);
        if (Math.Abs((from - _vm.ViewFrom).TotalMilliseconds) < 1 && Math.Abs((to - _vm.ViewTo).TotalMilliseconds) < 1) return;
        _vm.SetView(from, to);
    }

    private void StopLive()
    {
        if (_vm is { IsLive: true }) _vm.IsLive = false;
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomBy(1.5);
    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomBy(1 / 1.5);

    private void ZoomBy(double factor)
    {
        StopLive();
        Plot.Plot.Axes.Zoom(factor, factor);   // todos os eixos, no centro
        Plot.Refresh();
        SyncViewFromPlot();
    }

    private void OnAreaZoomChanged(object sender, RoutedEventArgs e)
    {
        _areaZoom = AreaZoomToggle.IsChecked == true;
        Plot.Cursor = _areaZoom ? Cursors.Cross : Cursors.Arrow;
        if (!_areaZoom) CancelAreaDrag();
    }

    private void OnGridChanged(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        Plot.Plot.Grid.IsVisible = _vm.GridVisible;
        Plot.Refresh();
    }

    private void OnWindowBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        WindowBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    // ── Mouse: cursores, zoom por área, arrasto ──────────────────────────────

    private Pixel ToPixel(Point pos)
    {
        float s = (float)Plot.DisplayScale;
        return new Pixel((float)pos.X * s, (float)pos.Y * s);
    }

    private Coordinates ToCoords(Point pos) => Plot.Plot.GetCoordinates(ToPixel(pos));

    /// <summary>Cursor cuja linha está a menos de <see cref="CursorGrabPx"/> do mouse; 0 = nenhum.</summary>
    private int CursorAt(Point pos)
    {
        if (_vm is not { CursorsVisible: true }) return 0;
        var lim = Plot.Plot.Axes.GetLimits();
        double width = Plot.ActualWidth;
        if (width <= 0 || lim.HorizontalSpan <= 0) return 0;
        double tol = lim.HorizontalSpan * CursorGrabPx / width;
        double x = ToCoords(pos).X;
        double d1 = Math.Abs(x - _cursor1.X), d2 = Math.Abs(x - _cursor2.X);
        if (d1 > tol && d2 > tol) return 0;
        return d1 <= d2 ? 1 : 2;
    }

    private void OnPlotMouseDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(Plot);
        if (!_areaZoom)
        {
            // Perto de um cursor, o botão esquerdo agarra o cursor (e não arrasta o gráfico).
            int which = CursorAt(pos);
            if (which != 0)
            {
                _draggingCursor = which;
                Plot.CaptureMouse();
                e.Handled = true;
                return;
            }
            _panCandidate = true;
            _downAt = pos;
            return;
        }

        StopLive();
        _areaStart = ToPixel(pos);
        var c = ToCoords(pos);
        _zoomRect = Plot.Plot.Add.Rectangle(c.X, c.X, c.Y, c.Y);
        _zoomRect.FillColor = ZoomRectColor.WithAlpha(40);
        _zoomRect.LineColor = ZoomRectColor.WithAlpha(160);
        _zoomRect.LineWidth = 1;
        _areaDragging = true;
        Plot.CaptureMouse();
        e.Handled = true;
    }

    private void OnPlotMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingCursor != 0)
        {
            _draggingCursor = 0;
            Plot.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (_panCandidate)
        {
            _panCandidate = false;
            RestartSync();
            return;
        }
        if (!_areaDragging) return;

        _areaDragging = false;
        Plot.ReleaseMouseCapture();
        if (_zoomRect is not null) { Plot.Plot.Remove(_zoomRect); _zoomRect = null; }
        var end = ToPixel(e.GetPosition(Plot));
        e.Handled = true;
        if (Math.Abs(end.X - _areaStart.X) < 6 || Math.Abs(end.Y - _areaStart.Y) < 6) { Plot.Refresh(); return; }

        // Cada eixo Y recebe o mesmo recorte em pixels (SetLimits sozinho só mexeria no esquerdo).
        var p = Plot.Plot;
        foreach (var axis in _unitAxes.Values.Append(p.Axes.Left).Distinct())
        {
            double y1 = p.GetCoordinates(_areaStart, p.Axes.Bottom, axis).Y;
            double y2 = p.GetCoordinates(end, p.Axes.Bottom, axis).Y;
            p.Axes.SetLimitsY(Math.Min(y1, y2), Math.Max(y1, y2), axis);
        }
        double x1 = p.GetCoordinates(_areaStart).X, x2 = p.GetCoordinates(end).X;
        p.Axes.SetLimitsX(Math.Min(x1, x2), Math.Max(x1, x2));
        Plot.Refresh();
        SyncViewFromPlot();
    }

    private void CancelAreaDrag()
    {
        if (_zoomRect is not null) { Plot.Plot.Remove(_zoomRect); _zoomRect = null; }
        if (_areaDragging) { Plot.ReleaseMouseCapture(); _areaDragging = false; }
        Plot.Refresh();
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(Plot);
        var c = ToCoords(pos);

        if (_areaDragging && _zoomRect is not null)
        {
            var start = Plot.Plot.GetCoordinates(_areaStart);
            _zoomRect.X1 = start.X; _zoomRect.X2 = c.X;
            _zoomRect.Y1 = start.Y; _zoomRect.Y2 = c.Y;
            Plot.Refresh();
            return;
        }

        if (_draggingCursor != 0)
        {
            MoveCursor(_draggingCursor, c.X);
            return;
        }

        // Arrasto do ScottPlot (pan): sai do ao vivo para o trecho não voltar sozinho.
        if (_panCandidate && e.LeftButton == MouseButtonState.Pressed && (pos - _downAt).Length > 4) StopLive();

        _crosshair.Position = c;
        _crosshair.IsVisible = _vm is { IsEmpty: false };
        if (!_areaZoom) Plot.Cursor = CursorAt(pos) != 0 ? Cursors.SizeWE : Cursors.Arrow;
        Plot.Refresh();
    }

    // ── Cursores de leitura ──────────────────────────────────────────────────

    private void OnCursorsClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.CursorsVisible)
        {
            _vm.SetCursors(null, null);
        }
        else
        {
            _vm.CursorFrac1 = 1.0 / 3.0;
            _vm.CursorFrac2 = 2.0 / 3.0;
            _vm.CursorsVisible = true;
            ApplyCursorFractions(force: true);
        }
        ApplyCursorVisibility();
        Plot.Refresh();
    }

    private void ApplyCursorVisibility()
    {
        bool on = _vm is { CursorsVisible: true };
        _cursor1.IsVisible = on;
        _cursor2.IsVisible = on;
    }

    private void MoveCursor(int which, double x)
    {
        if (_vm is null) return;
        var lim = Plot.Plot.Axes.GetLimits();
        if (lim.HorizontalSpan <= 0) return;
        // Preso à área visível: nunca é arrastado para fora e some.
        double frac = Math.Clamp((x - lim.Left) / lim.HorizontalSpan, 0, 1);
        if (which == 1) _vm.CursorFrac1 = frac; else _vm.CursorFrac2 = frac;
        ApplyCursorFractions(force: true);
        Plot.Refresh();
    }

    /// <summary>
    /// A cada renderização (rolagem ao vivo, roda do mouse, zoom, redimensionar) os cursores
    /// voltam à mesma fração da largura visível, e as leituras são refeitas se a posição mudou.
    /// </summary>
    private void OnRenderStarting(object? sender, RenderPack rp)
    {
        if (_syncingCursors) return;
        ApplyCursorFractions(force: false);
    }

    private void ApplyCursorFractions(bool force)
    {
        if (_vm is not { CursorsVisible: true }) return;
        var lim = Plot.Plot.Axes.GetLimits();
        if (lim.HorizontalSpan <= 0 || double.IsNaN(lim.Left)) return;
        double x1 = lim.Left + lim.HorizontalSpan * _vm.CursorFrac1;
        double x2 = lim.Left + lim.HorizontalSpan * _vm.CursorFrac2;
        if (!force && x1 == _cursor1.X && x2 == _cursor2.X) return;
        _cursor1.X = x1;
        _cursor2.X = x2;
        if (x1 < 1 || x2 < 1 || x1 > 2958465 || x2 > 2958465) return;
        _syncingCursors = true;
        try { _vm.SetCursors(DateTime.FromOADate(x1), DateTime.FromOADate(x2)); }
        finally { _syncingCursors = false; }
    }

    // ── Menu, cor, imagem ────────────────────────────────────────────────────

    private void BuildMenu()
    {
        var menu = Plot.Menu;
        if (menu is null) return;
        menu.Clear();
        menu.Add(Strings.Chart_FitMenu, _ => Dispatcher.BeginInvoke(() => _vm?.FitCommand.Execute(null)));
        menu.Add(Strings.Chart_ShowAll, _ => Dispatcher.BeginInvoke(() => _vm?.ShowAllCommand.Execute(null)));
        menu.AddSeparator();
        menu.Add(Strings.Chart_SaveImageMenu, _ => Dispatcher.BeginInvoke(() => _vm?.SaveImageCommand.Execute(null)));
        menu.Add(Strings.Chart_ExportRange, _ => Dispatcher.BeginInvoke(() => _vm?.ExportCsvCommand.Execute(null)));
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChartSeriesViewModel s } fe) return;
        _colorTarget = s;
        ColorPopup.PlacementTarget = fe;
        ColorPopup.IsOpen = true;
    }

    private void OnColorChosen(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hex } && _colorTarget is not null) _colorTarget.Color = hex;
        ColorPopup.IsOpen = false;
        _colorTarget = null;
    }

    /// <summary>PNG do gráfico com a tabela de leituras embaixo .</summary>
    private void SaveImage(string path)
    {
        if (_vm is null) return;
        try
        {
            int w = Math.Max(1000, (int)Plot.ActualWidth), h = Math.Max(500, (int)Plot.ActualHeight);
            _crosshair.IsVisible = false;
            byte[] png = Plot.Plot.GetImageBytes(w, h, ImageFormat.Png);
            var chart = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                chart.BeginInit();
                chart.CacheOption = BitmapCacheOption.OnLoad;
                chart.StreamSource = ms;
                chart.EndInit();
            }

            var rows = _vm.Series.Where(s => s.IsVisible).ToList();
            const double rowH = 20, pad = 16;
            double tableH = pad + rowH * (rows.Count + 2) + pad;
            var tf = new WMedia.Typeface("Segoe UI");
            var tfBold = new WMedia.Typeface(new WMedia.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var ink = new WMedia.SolidColorBrush(WMedia.Color.FromRgb(0x2F, 0x3A, 0x42));
            var muted = new WMedia.SolidColorBrush(WMedia.Color.FromRgb(0x6B, 0x77, 0x80));
            double dpi = WMedia.VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var visual = new WMedia.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(WMedia.Brushes.White, null, new Rect(0, 0, w, h + tableH));
                dc.DrawImage(chart, new Rect(0, 0, w, h));
                double y = h + pad;
                string[] heads = [Strings.Chart_HSeries, "Cursor 1", "Cursor 2", "Δ", Strings.Chart_HCurrent, Strings.Chart_HMin, Strings.Chart_HMax, Strings.Chart_HAvg];
                double[] xs = [pad, w * 0.34, w * 0.43, w * 0.52, w * 0.61, w * 0.70, w * 0.79, w * 0.88];
                Text(dc, _vm.CursorTimeText, w - pad, y, tf, 11, muted, dpi, rightAlign: true);
                y += rowH;
                for (int i = 0; i < heads.Length; i++) Text(dc, heads[i], xs[i], y, tfBold, 11, muted, dpi);
                y += rowH;
                foreach (var s in rows)
                {
                    dc.DrawRectangle(new WMedia.SolidColorBrush((WMedia.Color)WMedia.ColorConverter.ConvertFromString(s.Color)), null, new Rect(pad, y + 4, 10, 10));
                    Text(dc, s.Name, pad + 16, y, tf, 12, ink, dpi, maxWidth: xs[1] - pad - 24);
                    string[] vals = [s.Cursor1, s.Cursor2, s.Delta, s.LastValue, s.Min, s.Max, s.Mean];
                    for (int i = 0; i < vals.Length; i++) Text(dc, vals[i], xs[i + 1], y, tf, 12, ink, dpi);
                    y += rowH;
                }
            }
            var bmp = new RenderTargetBitmap(w, (int)(h + tableH), 96, 96, WMedia.PixelFormats.Pbgra32);
            bmp.Render(visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            MessageWindow.Show(Window.GetWindow(this), ex.Message, Strings.Chart_SaveImage, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void Text(WMedia.DrawingContext dc, string s, double x, double y, WMedia.Typeface tf, double size, WMedia.Brush brush, double dpi,
                             bool rightAlign = false, double maxWidth = 0)
    {
        var ft = new WMedia.FormattedText(s, PtBr, FlowDirection.LeftToRight, tf, size, brush, dpi);
        if (maxWidth > 0) { ft.MaxTextWidth = maxWidth; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
        dc.DrawText(ft, new Point(rightAlign ? x - ft.Width : x, y));
    }
}
