using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Devices;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Faixa de endereços que o escravo simulado expõe.</summary>
public sealed partial class RangeEditorViewModel : DialogViewModel
{
    private readonly AddressNotation _notation;

    public RangeEditorViewModel(AddressNotation notation, DataTable table)
    {
        _notation = notation;
        _table = Tables.First(t => t.Value == table);
        _start = AddressFormat.Format(table, 0, notation);
        _count = "100";
    }

    public override string Title => "Nova faixa de endereços";
    public override string ConfirmText => "Adicionar";

    public IReadOnlyList<Choice<DataTable>> Tables { get; } =
    [
        new(DataTable.HoldingRegister, AddressFormat.TableName(DataTable.HoldingRegister)),
        new(DataTable.InputRegister,   AddressFormat.TableName(DataTable.InputRegister)),
        new(DataTable.Coil,            AddressFormat.TableName(DataTable.Coil)),
        new(DataTable.DiscreteInput,   AddressFormat.TableName(DataTable.DiscreteInput)),
    ];

    [ObservableProperty] private Choice<DataTable> _table;
    [ObservableProperty] private string _start;

    /// <summary>Trocou a tabela: o endereço inicial muda de prefixo junto (40001 → 30001…).</summary>
    partial void OnTableChanged(Choice<DataTable>? oldValue, Choice<DataTable> newValue)
    {
        if (oldValue is null) return;
        Start = AddressFormat.Retarget(Start, oldValue.Value, newValue.Value, _notation);
    }
    [ObservableProperty] private string _count;

    public string Hint => "Fora das faixas cadastradas o Slave (Data Server) responde exceção 02 (endereço inválido), como um equipamento real. Sem nenhuma faixa, a tabela inteira é válida.";

    protected override string? Validate()
    {
        if (!AddressFormat.TryParse(Start, Table.Value, _notation, out var a)) return "Endereço inicial inválido.";
        if (!int.TryParse(Count, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > 10000) return "Quantidade entre 1 e 10000.";
        if (a + n > 65536) return "A faixa passa do fim da tabela.";
        return null;
    }

    public AddressRange ToRange()
    {
        AddressFormat.TryParse(Start, Table.Value, _notation, out var a);
        return new AddressRange(Table.Value, a, int.Parse(Count, CultureInfo.InvariantCulture));
    }
}
