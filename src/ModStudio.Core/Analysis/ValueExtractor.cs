using ModStudio.Core.Protocol;

namespace ModStudio.Core.Analysis;

/// <summary>Tabela Modbus de onde o valor veio.</summary>
public enum DataTable : byte
{
    Coil            = 0,
    DiscreteInput   = 1,
    InputRegister   = 3,
    HoldingRegister = 4,
}

/// <summary>Um valor observado num endereço, num instante: o ponto dos gráficos de tendência.</summary>
public readonly record struct ValueSample(DateTime Timestamp, string Channel, byte UnitId, DataTable Table, ushort Address, ushort Value);

/// <summary>
/// Tira das transações bem-sucedidas os valores lidos e escritos, endereço por endereço.
/// É o que alimenta a tabela de dados e os gráficos sem o técnico precisar configurar
/// nada: tudo que passou no barramento vira série.
/// </summary>
public static class ValueExtractor
{
    public static IEnumerable<ValueSample> Extract(Transaction tr)
    {
        if (tr.Status != TransactionStatus.Ok || tr.RequestInfo is not { } req || tr.ResponseInfo is not { } rsp || tr.UnitId is not byte unit)
            yield break;

        DateTime ts = tr.Response!.Timestamp;
        string ch = tr.Channel ?? "";

        switch (req.Function)
        {
            case FunctionCode.ReadCoils:
            case FunctionCode.ReadDiscreteInputs:
                if (req.Address is ushort a && rsp.Bits is { } bits)
                {
                    var table = req.Function == FunctionCode.ReadCoils ? DataTable.Coil : DataTable.DiscreteInput;
                    for (int i = 0; i < bits.Length; i++) yield return new(ts, ch, unit, table, (ushort)(a + i), bits[i] ? (ushort)1 : (ushort)0);
                }
                break;

            case FunctionCode.ReadHoldingRegisters:
            case FunctionCode.ReadInputRegisters:
            case FunctionCode.ReadWriteMultipleRegisters:
                if (req.Address is ushort r && rsp.Registers is { } regs)
                {
                    var table = req.Function == FunctionCode.ReadInputRegisters ? DataTable.InputRegister : DataTable.HoldingRegister;
                    for (int i = 0; i < regs.Length; i++) yield return new(ts, ch, unit, table, (ushort)(r + i), regs[i]);
                }
                if (req.Function == FunctionCode.ReadWriteMultipleRegisters && req.WriteAddress is ushort w && req.Registers is { } wr)
                    for (int i = 0; i < wr.Length; i++) yield return new(ts, ch, unit, DataTable.HoldingRegister, (ushort)(w + i), wr[i]);
                break;

            case FunctionCode.WriteSingleCoil:
            case FunctionCode.WriteMultipleCoils:
                if (req.Address is ushort c && req.Bits is { } cb)
                    for (int i = 0; i < cb.Length; i++) yield return new(ts, ch, unit, DataTable.Coil, (ushort)(c + i), cb[i] ? (ushort)1 : (ushort)0);
                break;

            case FunctionCode.WriteSingleRegister:
            case FunctionCode.WriteMultipleRegisters:
                if (req.Address is ushort h && req.Registers is { } hr)
                    for (int i = 0; i < hr.Length; i++) yield return new(ts, ch, unit, DataTable.HoldingRegister, (ushort)(h + i), hr[i]);
                break;
        }
    }
}
