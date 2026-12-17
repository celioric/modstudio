using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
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

    /// <param name="tags">Nomes e formatos do device, para mostrar o formato atual da leitura.</param>
    public PollEditorViewModel(AddressNotation notation, byte defaultUnit, PollDefinition? existing = null, IReadOnlyList<RegisterTag>? tags = null)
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

        // Formato: o mesmo em toda a leitura aparece selecionado; misturado, a opção é manter.
        var current = existing is null ? [(RegisterDataType.Int16, WordOrder.ABCD)] : CurrentFormats(p, tags ?? []);
        if (current.Count == 1)
        {
            _format = Formats.First(f => f.Value == current[0].Type);
            _order = Orders.First(o => o.Value == current[0].Order);
        }
        else
        {
            Formats = [Mixed, .. TagEditorViewModel.TypeChoices.Select(c => new Choice<RegisterDataType?>(c.Value, c.Label))];
            _format = Formats[0];
            _order = Orders[0];
        }
    }

    private static readonly Choice<RegisterDataType?> Mixed = new(null, "Vários formatos (manter como estão)");

    public override string Title => _isNew ? "Nova leitura" : "Editar leitura";
    public override string ConfirmText => _isNew ? "Adicionar" : "Salvar";
    public override double Width => 560;

    public IReadOnlyList<Choice<FunctionCode>> Functions { get; } =
    [
        new(FunctionCode.ReadHoldingRegisters, "03 Holding registers (4x)"),
        new(FunctionCode.ReadInputRegisters,   "04 Input registers (3x)"),
        new(FunctionCode.ReadCoils,            "01 Coils (0x)"),
        new(FunctionCode.ReadDiscreteInputs,   "02 Discrete inputs (1x)"),
    ];

    public IReadOnlyList<Choice<RegisterDataType?>> Formats { get; } =
        [.. TagEditorViewModel.TypeChoices.Select(c => new Choice<RegisterDataType?>(c.Value, c.Label))];
    public IReadOnlyList<Choice<WordOrder>> Orders => TagEditorViewModel.OrderChoices;

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _unitId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AddressHint), nameof(IsRegister))] private Choice<FunctionCode> _function;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesOrder))] private Choice<RegisterDataType?> _format;
    [ObservableProperty] private Choice<WordOrder> _order;

    /// <summary>Holding e input registers têm formato; coils e discrete inputs são bits.</summary>
    public bool IsRegister => TableOf(Function.Value) is DataTable.HoldingRegister or DataTable.InputRegister;
    public bool UsesOrder => Format.Value is { } t && RegisterCodec.RegisterCount(t) > 1;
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
        if (!byte.TryParse(UnitId, out var u) || u > 247) return "ID do Slave (Data Server) entre 0 e 247.";
        if (!AddressFormat.TryParse(Address, TableOf(Function.Value), _notation, out _)) return "Endereço inválido.";
        int max = Function.Value is FunctionCode.ReadCoils or FunctionCode.ReadDiscreteInputs ? 2000 : 125;
        if (!int.TryParse(Quantity, out int q) || q < 1 || q > max) return $"Quantidade entre 1 e {max} nesta função.";
        AddressFormat.TryParse(Address, TableOf(Function.Value), _notation, out var a);
        if (a + q > 65536) return "A leitura passa do fim da tabela (65535).";
        if (!int.TryParse(IntervalMs, out int iv) || iv < 10 || iv > 3_600_000) return "Ciclo entre 10 ms e 1 hora.";
        if (IsRegister && Format.Value is { } t && RegisterCodec.RegisterCount(t) is var n and > 1 && q % n != 0)
            return $"Com {Format.Label} cada valor ocupa {n} registradores: use uma quantidade múltipla de {n}.";
        return null;
    }

    /// <summary>Formatos (tipo, ordem) em uso nos valores da leitura, sem repetição.</summary>
    private static List<(RegisterDataType Type, WordOrder Order)> CurrentFormats(PollDefinition p, IReadOnlyList<RegisterTag> tags)
    {
        var table = TableOf(p.Function);
        var found = new List<(RegisterDataType, WordOrder)>();
        for (int i = 0; i < p.Quantity;)
        {
            var tag = tags.FirstOrDefault(t => t.Table == table && t.Address == p.Address + i);
            var type = tag?.Type ?? RegisterDataType.Int16;
            var f = (type, RegisterCodec.RegisterCount(type) > 1 ? tag!.Order : WordOrder.ABCD);
            if (!found.Contains(f)) found.Add(f);
            i += tag?.RegisterCount ?? 1;
        }
        return found;
    }

    /// <summary>
    /// Aplica o formato escolhido a todos os valores da leitura (holding/input). Nome, escala e
    /// unidade de cada endereço ficam; endereços que passam a ser a 2ª parte de um valor perdem o próprio tag.
    /// </summary>
    public void ApplyFormatTo(PollDefinition p, List<RegisterTag> tags)
    {
        if (!IsRegister || Format.Value is not { } type) return;
        ApplyFormat(TableOf(p.Function), p.Address, p.Quantity, type, Order.Value, tags);
    }

    /// <summary>Formato único numa faixa de registradores (usado também pelas faixas do Slave).</summary>
    public static void ApplyFormat(DataTable table, int start, int count, RegisterDataType type, WordOrder order, List<RegisterTag> tags)
    {
        int n = RegisterCodec.RegisterCount(type);
        for (int i = 0; i < count; i++)
        {
            ushort addr = (ushort)(start + i);
            var tag = tags.FirstOrDefault(t => t.Table == table && t.Address == addr);
            if (i % n != 0) { if (tag is not null) tags.Remove(tag); continue; }
            if (tag is null) { tag = new RegisterTag { Table = table, Address = addr }; tags.Add(tag); }
            tag.Type = type;
            tag.Order = n > 1 ? order : WordOrder.ABCD;
            if (tag.Name.Length == 0 && tag.Type == RegisterDataType.Int16 && !tag.HasScaling && tag.Unit.Length == 0 && tag.Decimals is null)
                tags.Remove(tag);
        }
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
