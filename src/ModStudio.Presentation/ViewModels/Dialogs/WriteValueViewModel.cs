using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Core.Protocol;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Escrita avulsa do mestre (05, 06, 0F, 10), como o "Write" do Modbus Poll.</summary>
public sealed partial class WriteValueViewModel : DialogViewModel
{
    private readonly AddressNotation _notation;

    public WriteValueViewModel(AddressNotation notation, byte unitId, DataTable table, ushort address, RegisterTag? tag, string? currentValue)
    {
        _notation = notation;
        _unitId = unitId.ToString(CultureInfo.InvariantCulture);
        bool bits = table is DataTable.Coil or DataTable.DiscreteInput;
        int count = tag?.RegisterCount ?? 1;
        _function = Functions.First(f => f.Value == (bits ? FunctionCode.WriteSingleCoil : count > 1 ? FunctionCode.WriteMultipleRegisters : FunctionCode.WriteSingleRegister));
        _address = AddressFormat.Format(bits ? DataTable.Coil : DataTable.HoldingRegister, address, notation);
        _type = TypeChoices.FirstOrDefault(t => t.Value == (tag?.Type ?? RegisterDataType.Int16)) ?? TypeChoices[0];
        _order = tag?.Order ?? WordOrder.ABCD;
        _scale = tag?.Scale ?? 1;
        _offset = tag?.Offset ?? 0;
        _value = currentValue ?? "";
        TagName = tag?.Name;
    }

    public override string Title => Strings.Table_WriteValue;
    public override string ConfirmText => Strings.Write_Confirm;

    public string? TagName { get; }

    public IReadOnlyList<Choice<FunctionCode>> Functions { get; } =
    [
        new(FunctionCode.WriteSingleRegister,    Strings.Fn_06),
        new(FunctionCode.WriteMultipleRegisters, Strings.Fn_16),
        new(FunctionCode.WriteSingleCoil,        Strings.Fn_05),
        new(FunctionCode.WriteMultipleCoils,     Strings.Fn_15),
    ];

    public IReadOnlyList<Choice<RegisterDataType>> TypeChoices { get; } =
    [
        new(RegisterDataType.Int16, "Int 16"), new(RegisterDataType.UInt16, "UInt 16"), new(RegisterDataType.Hex16, "Hex"),
        new(RegisterDataType.Binary16, Strings.Fmt_Binary), new(RegisterDataType.Int32, "Int 32"), new(RegisterDataType.UInt32, "UInt 32"),
        new(RegisterDataType.Float32, "Float 32"), new(RegisterDataType.Float64, "Float 64"),
    ];

    private readonly WordOrder _order;
    private readonly double _scale, _offset;

    [ObservableProperty] private string _unitId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBits), nameof(ValueHint))] private Choice<FunctionCode> _function;
    [ObservableProperty] private string _address;

    /// <summary>Trocou entre bobina e registrador: o endereço muda de prefixo junto (00001 ↔ 40001).</summary>
    partial void OnFunctionChanged(Choice<FunctionCode>? oldValue, Choice<FunctionCode> newValue)
    {
        if (oldValue is null) return;
        static DataTable T(FunctionCode f) => f is FunctionCode.WriteSingleCoil or FunctionCode.WriteMultipleCoils ? DataTable.Coil : DataTable.HoldingRegister;
        Address = AddressFormat.Retarget(Address, T(oldValue.Value), T(newValue.Value), _notation);
    }
    [ObservableProperty] private Choice<RegisterDataType> _type;
    [ObservableProperty] private string _value;

    public bool IsBits => Function.Value is FunctionCode.WriteSingleCoil or FunctionCode.WriteMultipleCoils;
    public string ValueHint => Function.Value switch
    {
        FunctionCode.WriteSingleCoil => Strings.Write_HintCoil,
        FunctionCode.WriteMultipleCoils => Strings.Write_HintCoils,
        FunctionCode.WriteMultipleRegisters => Strings.Write_HintRegs,
        _ => _scale != 1 || _offset != 0 ? Strings.Write_HintEng : Strings.Common_Value,
    };

    public byte Unit => byte.Parse(UnitId, CultureInfo.InvariantCulture);

    protected override string? Validate()
    {
        if (!byte.TryParse(UnitId, out _)) return Strings.Write_ErrUnitId;
        return TryBuild(out _, out var err) ? null : err;
    }

    public ModbusPdu BuildRequest()
    {
        if (!TryBuild(out var pdu, out var err)) throw new InvalidOperationException(err);
        return pdu!;
    }

    private bool TryBuild(out ModbusPdu? pdu, out string? error)
    {
        pdu = null; error = null;
        var table = IsBits ? DataTable.Coil : DataTable.HoldingRegister;
        if (!AddressFormat.TryParse(Address, table, _notation, out var addr)) { error = Strings.Common_BadAddress; return false; }
        var parts = Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) { error = Strings.Write_ErrEmpty; return false; }
        try
        {
            switch (Function.Value)
            {
                case FunctionCode.WriteSingleCoil:
                    if (!TryBit(parts[0], out bool b)) { error = Strings.Write_ErrCoil; return false; }
                    pdu = PduBuilder.WriteSingleCoil(addr, b);
                    return true;
                case FunctionCode.WriteMultipleCoils:
                    var bits = new bool[parts.Length];
                    for (int i = 0; i < parts.Length; i++) if (!TryBit(parts[i], out bits[i])) { error = UiLanguage.F(Strings.Write_ErrBit, i + 1); return false; }
                    pdu = PduBuilder.WriteMultipleCoils(addr, bits);
                    return true;
                default:
                    var tag = new RegisterTag { Type = Type.Value, Order = _order, Scale = _scale, Offset = _offset };
                    var regs = new List<ushort>();
                    foreach (var p in parts)
                    {
                        if (!TagFormatter.TryParse(tag, p, out var r)) { error = UiLanguage.F(Strings.Write_ErrBadValue, Type.Label, p); return false; }
                        regs.AddRange(r);
                    }
                    if (Function.Value == FunctionCode.WriteSingleRegister)
                    {
                        if (regs.Count != 1) { error = Strings.Write_Err06; return false; }
                        pdu = PduBuilder.WriteSingleRegister(addr, regs[0]);
                    }
                    else pdu = PduBuilder.WriteMultipleRegisters(addr, regs.ToArray());
                    return true;
            }
        }
        catch (ArgumentException e) { error = e.Message; return false; }
    }

    private static bool TryBit(string s, out bool b)
    {
        s = s.Trim().ToLowerInvariant();
        b = s is "1" or "on" or "ligado" or "true";
        return b || s is "0" or "off" or "desligado" or "false";
    }
}
