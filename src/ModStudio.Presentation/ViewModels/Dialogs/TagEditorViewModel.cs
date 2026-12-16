using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Nome, formato, escala e unidade de um endereço.</summary>
public sealed partial class TagEditorViewModel : DialogViewModel
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public TagEditorViewModel(DataTable table, ushort address, AddressNotation notation, RegisterTag? existing)
    {
        Table = table;
        AddressValue = address;
        AddressText = AddressFormat.Format(table, address, notation);
        var t = existing ?? new RegisterTag { Table = table, Address = address };
        _name = t.Name;
        _type = Types.First(x => x.Value == t.Type);
        _order = Orders.First(x => x.Value == t.Order);
        _scale = t.Scale.ToString(PtBr);
        _offset = t.Offset.ToString(PtBr);
        _unit = t.Unit;
        _decimals = t.Decimals?.ToString(CultureInfo.InvariantCulture) ?? "";
    }

    public override string Title => $"Formato de {AddressText}";
    public override string ConfirmText => "Salvar";

    public DataTable Table { get; }
    public ushort AddressValue { get; }
    public string AddressText { get; }
    public bool IsRegister => Table is DataTable.HoldingRegister or DataTable.InputRegister;

    public IReadOnlyList<Choice<RegisterDataType>> Types => TypeChoices;
    public IReadOnlyList<Choice<WordOrder>> Orders => OrderChoices;

    /// <summary>Formatos de registrador (também no diálogo de leitura).</summary>
    public static IReadOnlyList<Choice<RegisterDataType>> TypeChoices { get; } =
    [
        new(RegisterDataType.Int16,    "Inteiro 16 bits com sinal"),
        new(RegisterDataType.UInt16,   "Inteiro 16 bits sem sinal"),
        new(RegisterDataType.Hex16,    "Hexadecimal"),
        new(RegisterDataType.Binary16, "Binário"),
        new(RegisterDataType.Int32,    "Inteiro 32 bits com sinal"),
        new(RegisterDataType.UInt32,   "Inteiro 32 bits sem sinal"),
        new(RegisterDataType.Float32,  "Float 32 bits"),
        new(RegisterDataType.Int64,    "Inteiro 64 bits com sinal"),
        new(RegisterDataType.UInt64,   "Inteiro 64 bits sem sinal"),
        new(RegisterDataType.Float64,  "Float 64 bits (double)"),
    ];

    public static IReadOnlyList<Choice<WordOrder>> OrderChoices { get; } =
    [
        new(WordOrder.ABCD, "ABCD (big-endian, padrão Modbus)"),
        new(WordOrder.CDAB, "CDAB (words trocadas)"),
        new(WordOrder.BADC, "BADC (bytes trocados)"),
        new(WordOrder.DCBA, "DCBA (little-endian)"),
    ];

    [ObservableProperty] private string _name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesOrder))] private Choice<RegisterDataType> _type;
    [ObservableProperty] private Choice<WordOrder> _order;
    [ObservableProperty] private string _scale;
    [ObservableProperty] private string _offset;
    [ObservableProperty] private string _unit;
    [ObservableProperty] private string _decimals;

    public bool UsesOrder => RegisterCodec.RegisterCount(Type.Value) > 1;

    protected override string? Validate()
    {
        if (!TryNum(Scale, out var s) || s == 0) return "Escala: um número diferente de zero (1 = sem escala).";
        if (!TryNum(Offset, out _)) return "Offset: um número (0 = sem offset).";
        if (Decimals.Trim().Length > 0 && (!int.TryParse(Decimals, out int d) || d is < 0 or > 9)) return "Casas decimais entre 0 e 9, ou vazio para automático.";
        if (IsRegister && AddressValue + RegisterCodec.RegisterCount(Type.Value) > 65536) return "O valor passa do fim da tabela.";
        return null;
    }

    public RegisterTag ToTag()
    {
        TryNum(Scale, out var s);
        TryNum(Offset, out var o);
        return new RegisterTag
        {
            Table = Table,
            Address = AddressValue,
            Name = Name.Trim(),
            Type = IsRegister ? Type.Value : RegisterDataType.UInt16,
            Order = Order.Value,
            Scale = s,
            Offset = o,
            Unit = Unit.Trim(),
            Decimals = int.TryParse(Decimals, out var d) ? d : null,
        };
    }

    internal static bool TryNum(string text, out double v) =>
        double.TryParse(text.Trim(), NumberStyles.Float, PtBr, out v) || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
}
