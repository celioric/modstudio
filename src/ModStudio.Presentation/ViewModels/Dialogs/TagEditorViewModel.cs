using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Nome, formato, escala e unidade de um endereço.</summary>
public sealed partial class TagEditorViewModel : DialogViewModel
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal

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
        _min = t.Min?.ToString(PtBr) ?? "";
        _max = t.Max?.ToString(PtBr) ?? "";
    }

    public override string Title => UiLanguage.F(Strings.Tag_Title, AddressText);
    public override string ConfirmText => Strings.Common_Save;

    public DataTable Table { get; }
    public ushort AddressValue { get; }
    public string AddressText { get; }
    public bool IsRegister => Table is DataTable.HoldingRegister or DataTable.InputRegister;

    public IReadOnlyList<Choice<RegisterDataType>> Types => TypeChoices;
    public IReadOnlyList<Choice<WordOrder>> Orders => OrderChoices;

    /// <summary>Formatos de registrador (também no diálogo de leitura).</summary>
    public static IReadOnlyList<Choice<RegisterDataType>> TypeChoices { get; } =
    [
        new(RegisterDataType.Int16,    Strings.Type_Int16),
        new(RegisterDataType.UInt16,   Strings.Type_UInt16),
        new(RegisterDataType.Hex16,    Strings.Fmt_Hex),
        new(RegisterDataType.Binary16, Strings.Fmt_Binary),
        new(RegisterDataType.Int32,    Strings.Type_Int32),
        new(RegisterDataType.UInt32,   Strings.Type_UInt32),
        new(RegisterDataType.Float32,  Strings.Type_Float32),
        new(RegisterDataType.Int64,    Strings.Type_Int64),
        new(RegisterDataType.UInt64,   Strings.Type_UInt64),
        new(RegisterDataType.Float64,  Strings.Type_Float64),
    ];

    public static IReadOnlyList<Choice<WordOrder>> OrderChoices { get; } =
    [
        new(WordOrder.ABCD, Strings.Order_ABCD),
        new(WordOrder.CDAB, Strings.Order_CDAB),
        new(WordOrder.BADC, Strings.Order_BADC),
        new(WordOrder.DCBA, Strings.Order_DCBA),
    ];

    [ObservableProperty] private string _name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesOrder))] private Choice<RegisterDataType> _type;
    [ObservableProperty] private Choice<WordOrder> _order;
    [ObservableProperty] private string _scale;
    [ObservableProperty] private string _offset;
    [ObservableProperty] private string _unit;
    [ObservableProperty] private string _decimals;
    [ObservableProperty] private string _min;
    [ObservableProperty] private string _max;

    public bool UsesOrder => RegisterCodec.RegisterCount(Type.Value) > 1;

    protected override string? Validate()
    {
        if (!TryNum(Scale, out var s) || s == 0) return Strings.Tag_ErrScale;
        if (!TryNum(Offset, out _)) return Strings.Tag_ErrOffset;
        if (Decimals.Trim().Length > 0 && (!int.TryParse(Decimals, out int d) || d is < 0 or > 9)) return Strings.Tag_ErrDecimals;
        if (!TryOptional(Min, out var mn) || !TryOptional(Max, out var mx)) return Strings.Tag_ErrRangeNumber;
        if (mn is { } a && mx is { } b && a >= b) return Strings.Tag_ErrRangeOrder;
        if (IsRegister && AddressValue + RegisterCodec.RegisterCount(Type.Value) > 65536) return Strings.Tag_ErrEnd;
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
            Min = IsRegister && TryOptional(Min, out var mn) ? mn : null,
            Max = IsRegister && TryOptional(Max, out var mx) ? mx : null,
        };
    }

    /// <summary>Vazio = sem valor (válido); senão precisa ser número.</summary>
    private static bool TryOptional(string text, out double? v)
    {
        v = null;
        if (text.Trim().Length == 0) return true;
        if (!TryNum(text, out var x)) return false;
        v = x;
        return true;
    }

    internal static bool TryNum(string text, out double v) =>
        ModStudio.Core.Data.NumberCulture.TryParse(text, out v);
}
