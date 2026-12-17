using ModStudio.Core.Protocol;

namespace ModStudio.Core.Master;

/// <summary>Uma leitura cíclica do mestre, como uma janela do Modbus Poll.</summary>
public sealed class PollDefinition
{
    public Guid         Id       { get; set; } = Guid.NewGuid();
    public string       Name     { get; set; } = "";
    public byte         UnitId   { get; set; } = 1;
    /// <summary>01, 02, 03 ou 04.</summary>
    public FunctionCode Function { get; set; } = FunctionCode.ReadHoldingRegisters;
    public ushort       Address  { get; set; }
    public ushort       Quantity { get; set; } = 10;
    public TimeSpan     Interval { get; set; } = TimeSpan.FromSeconds(1);
    public bool         Enabled  { get; set; } = true;

    public ModbusPdu BuildRequest() => Function switch
    {
        FunctionCode.ReadCoils            => PduBuilder.ReadCoils(Address, Quantity),
        FunctionCode.ReadDiscreteInputs   => PduBuilder.ReadDiscreteInputs(Address, Quantity),
        FunctionCode.ReadHoldingRegisters => PduBuilder.ReadHoldingRegisters(Address, Quantity),
        FunctionCode.ReadInputRegisters   => PduBuilder.ReadInputRegisters(Address, Quantity),
        _ => throw new NotSupportedException($"Polling só com funções de leitura 01–04, não {Function}."),
    };

    public override string ToString() =>
        string.IsNullOrEmpty(Name) ? $"Slave (Data Server) {UnitId} · {FunctionCodeInfo.Describe((byte)Function)} · {Address}+{Quantity}" : Name;
}
