namespace ModStudio.Presentation.ViewModels.Dialogs;

public sealed partial class SeriesOption : ObservableObject
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string Source { get; init; }
    public required string Points { get; init; }
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Escolher endereços (que já têm amostras no banco) para o gráfico.</summary>
public sealed partial class SeriesPickerViewModel(IEnumerable<SeriesOption> options) : DialogViewModel
{
    public override string Title => "Adicionar séries";
    public override string ConfirmText => "Adicionar";
    public override double Width => 620;

    public ObservableCollection<SeriesOption> Options { get; } = new(options);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Filtered))] private string _search = "";

    public IEnumerable<SeriesOption> Filtered => string.IsNullOrWhiteSpace(Search)
        ? Options
        : Options.Where(o => o.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase) || o.Source.Contains(Search, StringComparison.CurrentCultureIgnoreCase));

    public bool IsEmpty => Options.Count == 0;
    public string EmptyText => "Ainda não há valores gravados. As séries aparecem quando algum device ou captura lê registradores.";

    protected override string? Validate() => Options.Any(o => o.IsChecked) ? null : "Marque pelo menos uma série.";
}
