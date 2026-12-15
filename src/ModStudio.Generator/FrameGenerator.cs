using ModStudio.Core.Protocol;

namespace ModStudio.Generator;

/// <summary>
/// Sorteia pedidos e respostas Modbus válidos (e, sob pedido, defeituosos).
/// Determinístico pela semente: o mesmo seed gera a mesma sequência, então um teste
/// que falha pode ser reproduzido.
/// </summary>
public sealed class FrameGenerator(int seed = 1)
{
    private readonly Random _rnd = new(seed);

    public Random Random => _rnd;

    private static readonly FunctionCode[] Common =
    [
        FunctionCode.ReadHoldingRegisters, FunctionCode.ReadHoldingRegisters, FunctionCode.ReadHoldingRegisters,
        FunctionCode.ReadInputRegisters, FunctionCode.ReadInputRegisters,
        FunctionCode.ReadCoils, FunctionCode.ReadDiscreteInputs,
        FunctionCode.WriteSingleCoil, FunctionCode.WriteSingleRegister,
        FunctionCode.WriteMultipleCoils, FunctionCode.WriteMultipleRegisters,
        FunctionCode.MaskWriteRegister, FunctionCode.ReadWriteMultipleRegisters,
        FunctionCode.ReadExceptionStatus, FunctionCode.Diagnostics, FunctionCode.ReportServerId,
    ];

    /// <summary>Pedido aleatório entre as funções mais usadas (leituras com mais peso).</summary>
    public ModbusPdu RandomRequest() => Request(Common[_rnd.Next(Common.Length)]);

    public ModbusPdu Request(FunctionCode fc)
    {
        switch (fc)
        {
            case FunctionCode.ReadCoils:
            case FunctionCode.ReadDiscreteInputs:
            {
                ushort q = (ushort)_rnd.Next(1, 129);
                return PduBuilder.ReadRequest(fc, Address(q), q, PduBuilder.MaxReadBits);
            }
            case FunctionCode.ReadHoldingRegisters:
            case FunctionCode.ReadInputRegisters:
            {
                ushort q = (ushort)_rnd.Next(1, 126);
                return PduBuilder.ReadRequest(fc, Address(q), q, PduBuilder.MaxReadRegisters);
            }
            case FunctionCode.WriteSingleCoil:     return PduBuilder.WriteSingleCoil(Address(1), _rnd.Next(2) == 1);
            case FunctionCode.WriteSingleRegister: return PduBuilder.WriteSingleRegister(Address(1), Word());
            case FunctionCode.WriteMultipleCoils:
            {
                var bits = Bits(_rnd.Next(1, 65));
                return PduBuilder.WriteMultipleCoils(Address(bits.Length), bits);
            }
            case FunctionCode.WriteMultipleRegisters:
            {
                var regs = Words(_rnd.Next(1, 33));
                return PduBuilder.WriteMultipleRegisters(Address(regs.Length), regs);
            }
            case FunctionCode.MaskWriteRegister:   return PduBuilder.MaskWriteRegister(Address(1), Word(), Word());
            case FunctionCode.ReadWriteMultipleRegisters:
            {
                ushort rq = (ushort)_rnd.Next(1, 33);
                var regs = Words(_rnd.Next(1, 17));
                return PduBuilder.ReadWriteMultipleRegisters(Address(rq), rq, Address(regs.Length), regs);
            }
            case FunctionCode.ReadExceptionStatus: return PduBuilder.ReadExceptionStatus();
            case FunctionCode.Diagnostics:         return PduBuilder.Diagnostics(0x0000, Word());   // Return Query Data
            case FunctionCode.ReportServerId:      return PduBuilder.ReportServerId();
            case FunctionCode.GetCommEventCounter: return PduBuilder.GetCommEventCounter();
            case FunctionCode.EncapsulatedInterface: return PduBuilder.ReadDeviceIdentification();
            default: throw new NotSupportedException($"Gerador não cobre a função {fc}.");
        }
    }

    /// <summary>Resposta normal e coerente para o pedido.</summary>
    public ModbusPdu ResponseFor(ModbusPdu request)
    {
        var p = request.ToArray();
        ushort U16(int i) => (ushort)((p[i] << 8) | p[i + 1]);
        switch (request.Function)
        {
            case FunctionCode.ReadCoils:
            case FunctionCode.ReadDiscreteInputs:
                return PduBuilder.ReadBitsResponse(request.Function, Bits(U16(3)));
            case FunctionCode.ReadHoldingRegisters:
            case FunctionCode.ReadInputRegisters:
                return PduBuilder.ReadRegistersResponse(request.Function, Words(U16(3)));
            case FunctionCode.ReadWriteMultipleRegisters:
                return PduBuilder.ReadRegistersResponse(request.Function, Words(U16(3)));
            case FunctionCode.WriteSingleCoil:
            case FunctionCode.WriteSingleRegister:
            case FunctionCode.MaskWriteRegister:
            case FunctionCode.Diagnostics:
                return request;   // eco
            case FunctionCode.WriteMultipleCoils:
            case FunctionCode.WriteMultipleRegisters:
                return PduBuilder.WriteMultipleResponse(request.Function, U16(1), U16(3));
            case FunctionCode.ReadExceptionStatus:
                return PduBuilder.ReadExceptionStatusResponse((byte)_rnd.Next(256));
            case FunctionCode.ReportServerId:
                return PduBuilder.ReportServerIdResponse("MODSTUDIO"u8, running: true);
            case FunctionCode.GetCommEventCounter:
                return PduBuilder.Raw(0x0B, 0x00, 0x00, (byte)_rnd.Next(256), (byte)_rnd.Next(256));
            case FunctionCode.EncapsulatedInterface:
                return PduBuilder.Raw([0x2B, 0x0E, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x08, .. "Softenge"u8.ToArray()]);
            default:
                return PduBuilder.ExceptionResponse(request.RawFunction, ExceptionCode.IllegalFunction);
        }
    }

    public ModbusPdu ExceptionFor(ModbusPdu request)
    {
        ExceptionCode[] codes = [ExceptionCode.IllegalFunction, ExceptionCode.IllegalDataAddress, ExceptionCode.IllegalDataValue,
                                 ExceptionCode.ServerDeviceFailure, ExceptionCode.ServerDeviceBusy];
        return PduBuilder.ExceptionResponse(request.RawFunction, codes[_rnd.Next(codes.Length)]);
    }

    /// <summary>Resposta de leitura com byte count que não confere com o pedido.</summary>
    public ModbusPdu WrongByteCountFor(ModbusPdu request)
    {
        var good = ResponseFor(request);
        if (request.Function is not (FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters)) return good;
        int regs = good.Span[1] / 2;
        int other = regs > 1 ? regs - 1 : regs + 1;
        return PduBuilder.ReadRegistersResponse(request.Function, Words(other));
    }

    // ── Defeitos em frames prontos ───────────────────────────────────────────

    /// <summary>Altera um bit de um byte do conteúdo (não do CRC), quebrando o CRC.</summary>
    public byte[] CorruptByte(byte[] frame)
    {
        var r = (byte[])frame.Clone();
        int i = _rnd.Next(1, Math.Max(2, r.Length - 2));
        r[i] ^= (byte)(1 << _rnd.Next(8));
        return r;
    }

    /// <summary>Corta o frame (mantém pelo menos 2 bytes, tira pelo menos 1).</summary>
    public byte[] Truncate(byte[] frame) => frame[..Math.Max(2, _rnd.Next(2, frame.Length))];

    public byte[] Noise(int min = 1, int max = 6)
    {
        var r = new byte[_rnd.Next(min, max + 1)];
        _rnd.NextBytes(r);
        return r;
    }

    // ── Sorteios ─────────────────────────────────────────────────────────────

    private ushort Address(int quantity) => (ushort)_rnd.Next(0, 0x10000 - quantity + 1);
    private ushort Word() => (ushort)_rnd.Next(0x10000);
    private ushort[] Words(int n) { var r = new ushort[n]; for (int i = 0; i < n; i++) r[i] = Word(); return r; }
    private bool[] Bits(int n) { var r = new bool[n]; for (int i = 0; i < n; i++) r[i] = _rnd.Next(2) == 1; return r; }
}
