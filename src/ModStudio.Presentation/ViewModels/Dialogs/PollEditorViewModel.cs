using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Master;
using ModStudio.Core.Protocol;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Nova leitura cíclica do mestre (uma aba da Tabela de dados).</summary>
public sealed partial class PollEditorViewModel : DialogViewModel
{
    private readonly AddressNotation _notation;
    private readonly bool _isNew;

    public PollEditorViewModel(AddressNotation notation, byte defaultUnit, PollDefinition? existing = null)
    {
        _notation = notation;
        _isNew = existing is null;
        var p = existing ?? new PollDefinition { UnitId = defaultUnit };
        _name = p.Name;
        _unitId = p.UnitId.ToString(CultureInfo.InvariantCulture);
        _function = Functions.First(f => f.Value == p.Function);
        _address = AddressFormat.Format(TableOf(p.Function), p.Address, notation);
        _quantity = p.Quantity.ToString(CultureInfo.InvariantCulture);
        _intervalMs = ((int)p.Interval.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        _enabled = p.Enabled;
    }

    public override string Title => _isNew ? "Nova leitura" : "Editar leitura";
    public override string ConfirmText => _isNew ? "Adicionar" : "Salvar";

    public IReadOnlyList<Choice<FunctionCode>> Functions { get; } =
    [
        new(FunctionCode.ReadHoldingRegisters, "03 Holding registers (4x)"),
        new(FunctionCode.ReadInputRegisters,   "04 Input registers (3x)"),
        new(FunctionCode.ReadCoils,            "01 Coils (0x)"),
        new(FunctionCode.ReadDiscreteInputs,   "02 Discrete inputs (1x)"),
    ];

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _unitId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AddressHint))] private Choice<FunctionCode> _function;
    [ObservableProperty] private string _address;
    [ObservableProperty] private string _quantity;
    [ObservableProperty] private string _intervalMs;
    [ObservableProperty] private bool _enabled;

    /// <summary>Trocou a função: o endereço muda de prefixo junto (40001 → 30001…).</summary>
    partial void OnFunctionChanged(Choice<FunctionCode>? oldValue, Choice<FunctionCode> newValue)
    {
        if (oldValue is null) return;
        Address = AddressFormat.Retarget(Address, TableOf(oldValue.Value), TableOf(newValue.Value), _notation);
    }

    public string AddressHint => _notation == AddressNotation.Modicon
        ? $"Ex.: {AddressFormat.Format(TableOf(Function.Value), 0, _notation)} para o primeiro endereço"
        : "Endereço do protocolo, a partir de 0";

    public static DataTable TableOf(FunctionCode f) => f switch
    {
        FunctionCode.ReadCoils or FunctionCode.WriteSingleCoil or FunctionCode.WriteMultipleCoils => DataTable.Coil,
        FunctionCode.ReadDiscreteInputs => DataTable.DiscreteInput,
        FunctionCode.ReadInputRegisters => DataTable.InputRegister,
        _ => DataTable.HoldingRegister,
    };

    protected override string? Validate()
    {
        if (!byte.TryParse(UnitId, out var u) || u > 247) return "ID do escravo entre 0 e 247.";
        if (!AddressFormat.TryParse(Address, TableOf(Function.Value), _notation, out _)) return "Endereço inválido.";
        int max = Function.Value is FunctionCode.ReadCoils or FunctionCode.ReadDiscreteInputs ? 2000 : 125;
        if (!int.TryParse(Quantity, out int q) || q < 1 || q > max) return $"Quantidade entre 1 e {max} nesta função.";
        AddressFormat.TryParse(Address, TableOf(Function.Value), _notation, out var a);
        if (a + q > 65536) return "A leitura passa do fim da tabela (65535).";
        if (!int.TryParse(IntervalMs, out int iv) || iv < 10 || iv > 3_600_000) return "Ciclo entre 10 ms e 1 hora.";
        return null;
    }

    public void ApplyTo(PollDefinition p)
    {
        p.Name = Name.Trim();
        p.UnitId = byte.Parse(UnitId, CultureInfo.InvariantCulture);
        p.Function = Function.Value;
        AddressFormat.TryParse(Address, TableOf(Function.Value), _notation, out var a);
        p.Address = a;
        p.Quantity = ushort.Parse(Quantity, CultureInfo.InvariantCulture);
        p.Interval = TimeSpan.FromMilliseconds(int.Parse(IntervalMs, CultureInfo.InvariantCulture));
        p.Enabled = Enabled;
    }
}
