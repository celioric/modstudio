using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Protocol;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

public sealed record StatRow(string Unit, long Transactions, long Ok, long Exceptions, long Timeouts, long CrcErrors, long Invalid,
                             string SuccessRate, string MinResponse, string AvgResponse, string MaxResponse, string TopFunctions, string TopExceptions)
{
    public bool HasProblems => Exceptions + Timeouts + CrcErrors + Invalid > 0;
}

/// <summary>Tela "Estatísticas": contadores por escravo desde o início (ou desde o último Limpar).</summary>
public sealed partial class StatisticsViewModel : PageViewModel, IDisposable
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal
    private readonly Workspace _ws;
    private readonly IDisposable _timer;

    public StatisticsViewModel(Workspace ws, IUiDispatcher ui)
    {
        _ws = ws;
        _timer = ui.StartTimer(TimeSpan.FromSeconds(1), () => { if (IsVisible) Refresh(); });
    }

    public override string Title => Strings.Stats_Title;

    [ObservableProperty] private ObservableCollection<StatRow> _rows = [];
    [ObservableProperty] private StatRow? _total;
    [ObservableProperty] private string _summary = "";

    protected override void OnShown() => Refresh();

    public void Refresh()
    {
        var (rows, total, summary) = _ws.ReadAnalyzer(an =>
        {
            var s = an.Statistics;
            var r = s.Units.OrderBy(u => u.UnitId).Select(u => ToRow(u, u.UnitId.ToString(CultureInfo.InvariantCulture))).ToArray();
            string span = s.First is { } f && s.Last is { } l ? UiLanguage.F(Strings.Stats_In, (l - f).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)) : "";
            string sum = UiLanguage.F(Strings.Stats_Summary, s.Telegrams.ToString("N0", PtBr), s.Bytes.ToString("N0", PtBr), span, s.FrameErrors.ToString("N0", PtBr));
            return (r, ToRow(s.Total, Strings.Stats_Total), sum);
        });
        Rows = new ObservableCollection<StatRow>(rows);
        Total = total;
        Summary = summary;
    }

    [RelayCommand] private void Reset() => _ws.ClearAnalysis();

    private static StatRow ToRow(UnitStatistics u, string label)
    {
        static string Ms(TimeSpan? t) => t is { } v ? $"{v.TotalMilliseconds.ToString("0.0", PtBr)} ms" : "—";
        string fns = string.Join(", ", u.ByFunction.OrderByDescending(k => k.Value).Take(3).Select(k => $"{(byte)k.Key:X2}×{k.Value.ToString("N0", PtBr)}"));
        string exs = string.Join(", ", u.ExceptionsByCode.OrderByDescending(k => k.Value).Take(3).Select(k => $"{(byte)k.Key:X2}×{k.Value.ToString("N0", PtBr)}"));
        return new StatRow(label, u.Transactions, u.Ok, u.Exceptions, u.Timeouts, u.CrcErrors, u.Invalid,
            u.Transactions == 0 ? "—" : (u.SuccessRate * 100).ToString("0.0", PtBr) + " %", Ms(u.MinResponse), Ms(u.AvgResponse), Ms(u.MaxResponse), fns, exs);
    }

    public void Dispose() => _timer.Dispose();
}
