using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Slave;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Como um endereço do escravo varia sozinho.</summary>
public sealed partial class SimulationEditorViewModel : DialogViewModel
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal

    public SimulationEditorViewModel(DataTable table, ushort address, AddressNotation notation, RegisterSimulation? existing)
    {
        Table = table;
        AddressValue = address;
        AddressText = AddressFormat.Format(table, address, notation);
        bool bits = table is DataTable.Coil or DataTable.DiscreteInput;
        var s = existing ?? new RegisterSimulation { Table = table, Address = address, Kind = bits ? SimulationKind.Square : SimulationKind.Sine, Max = bits ? 1 : 100 };
        _kind = Kinds.First(k => k.Value == s.Kind);
        _min = s.Min.ToString(PtBr);
        _max = s.Max.ToString(PtBr);
        _period = s.PeriodSeconds.ToString(PtBr);
    }

    public override string Title => $"Simulação de {AddressText}";
    public override string ConfirmText => "Salvar";

    public DataTable Table { get; }
    public ushort AddressValue { get; }
    public string AddressText { get; }

    public IReadOnlyList<Choice<SimulationKind>> Kinds { get; } =
    [
        new(SimulationKind.Fixed,   "Fixo (sem simulação)"),
        new(SimulationKind.Sine,    "Senoide"),
        new(SimulationKind.Ramp,    "Rampa (dente de serra)"),
        new(SimulationKind.Square,  "Onda quadrada"),
        new(SimulationKind.Random,  "Aleatório"),
        new(SimulationKind.Counter, "Contador"),
    ];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesRange))] private Choice<SimulationKind> _kind;
    [ObservableProperty] private string _min;
    [ObservableProperty] private string _max;
    [ObservableProperty] private string _period;

    public bool UsesRange => Kind.Value != SimulationKind.Fixed;
    public string Hint => "Valores brutos do registrador, de 0 a 65535 (com sinal: -1 = 65535). O período é em segundos.";

    protected override string? Validate()
    {
        if (Kind.Value == SimulationKind.Fixed) return null;
        if (!TagEditorViewModel.TryNum(Min, out var mn) || !TagEditorViewModel.TryNum(Max, out var mx)) return "Mínimo e máximo precisam ser números.";
        if (mn < 0 || mx > 65535 || mn > mx) return "Use 0 ≤ mínimo ≤ máximo ≤ 65535.";
        if (!TagEditorViewModel.TryNum(Period, out var p) || p < 0.1 || p > 86400) return "Período entre 0.1 s e 1 dia.";
        return null;
    }

    /// <summary>Nulo quando "Fixo" (tira a simulação).</summary>
    public RegisterSimulation? ToSimulation()
    {
        if (Kind.Value == SimulationKind.Fixed) return null;
        TagEditorViewModel.TryNum(Min, out var mn);
        TagEditorViewModel.TryNum(Max, out var mx);
        TagEditorViewModel.TryNum(Period, out var p);
        return new RegisterSimulation { Table = Table, Address = AddressValue, Kind = Kind.Value, Min = mn, Max = mx, PeriodSeconds = p };
    }
}
