using System.Globalization;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Seleção de período do gráfico: de / até, com data e hora (horário local).</summary>
public sealed partial class PeriodPickerViewModel : DialogViewModel
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] Formats =
        ["dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy H:mm:ss", "dd/MM/yyyy H:mm", "d/M/yyyy HH:mm:ss", "d/M/yyyy HH:mm", "d/M/yyyy H:mm", "HH:mm:ss", "HH:mm", "H:mm"];
    private readonly DateTime _today;

    public PeriodPickerViewModel(DateTime from, DateTime to, DateTime? firstSample = null, DateTime? lastSample = null)
    {
        _today = DateTime.Today;
        _from = from.ToString("dd/MM/yyyy HH:mm:ss", PtBr);
        _to = to.ToString("dd/MM/yyyy HH:mm:ss", PtBr);
        Available = firstSample is { } f && lastSample is { } l
            ? $"Há dados gravados de {f:dd/MM/yyyy HH:mm:ss} a {l:dd/MM/yyyy HH:mm:ss}."
            : "Ainda não há dados gravados para as séries do gráfico.";
    }

    public override string Title => "Selecionar período";
    public override string ConfirmText => "Mostrar";
    public override double Width => 460;

    [ObservableProperty] private string _from;
    [ObservableProperty] private string _to;
    public string Available { get; }
    public string Hint => "Formato dd/mm/aaaa hh:mm:ss. Só a hora vale para hoje. O ao vivo é pausado; Encaixar volta a ele.";

    public DateTime FromValue => Parse(From) ?? DateTime.MinValue;
    public DateTime ToValue => Parse(To) ?? DateTime.MinValue;

    private DateTime? Parse(string text)
    {
        text = text.Trim();
        if (!DateTime.TryParseExact(text, Formats, PtBr, DateTimeStyles.AllowWhiteSpaces, out var d)) return null;
        // Só a hora: hoje (TryParseExact já usa a data de hoje, mas deixa explícito para os testes).
        return text.Contains('/') ? d : _today + d.TimeOfDay;
    }

    protected override string? Validate()
    {
        if (Parse(From) is not { } f) return "Início inválido. Use dd/mm/aaaa hh:mm:ss.";
        if (Parse(To) is not { } t) return "Fim inválido. Use dd/mm/aaaa hh:mm:ss.";
        if (t <= f) return "O fim precisa ser depois do início.";
        if (t - f > TimeSpan.FromDays(31)) return "Período máximo de 31 dias.";
        return null;
    }
}
