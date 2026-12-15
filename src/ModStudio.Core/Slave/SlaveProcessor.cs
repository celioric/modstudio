using System.Buffers.Binary;
using ModStudio.Core.Analysis;
using ModStudio.Core.Protocol;

namespace ModStudio.Core.Slave;

/// <summary>Comportamento configurável do escravo simulado, para testar o mestre sob falha.</summary>
public sealed class SlaveBehavior
{
    /// <summary>Atraso antes de responder (tempo de processamento simulado).</summary>
    public TimeSpan ResponseDelay { get; set; }
    /// <summary>Probabilidade (0–1) de não responder, para simular timeout.</summary>
    public double   NoResponseRate { get; set; }
    /// <summary>Probabilidade (0–1) de responder com CRC errado (só RTU), para testar o mestre.</summary>
    public double   CorruptCrcRate { get; set; }
    /// <summary>Se definido, toda resposta vira esta exceção (ex.: 06 Escravo ocupado).</summary>
    public ExceptionCode? ForcedException { get; set; }
    /// <summary>Funções desabilitadas respondem exceção 01.</summary>
    public HashSet<FunctionCode> DisabledFunctions { get; } = [];
    /// <summary>Texto do Report Server ID (11) e do Read Device Identification (2B/0E).</summary>
    public string DeviceName { get; set; } = "Softenge ModStudio";
}

/// <summary>
/// Responde um PDU de pedido usando um <see cref="RegisterMap"/>. Mesma lógica do
/// escravo TCP do simulador do GRTD2000 (limites de quantidade, exceções 01/02/03),
/// generalizada para as quatro tabelas e mais funções. Comum a TCP e RTU.
/// </summary>
public sealed class SlaveProcessor(RegisterMap map, SlaveBehavior? behavior = null)
{
    private readonly Random _rnd = new();
    private ushort _eventCounter;

    public RegisterMap   Map      { get; } = map;
    public SlaveBehavior Behavior { get; } = behavior ?? new SlaveBehavior();

    /// <summary>Resposta para o pedido, ou nulo quando o escravo deve ficar calado.</summary>
    public ModbusPdu? Process(ModbusPdu request)
    {
        if (Behavior.NoResponseRate > 0 && _rnd.NextDouble() < Behavior.NoResponseRate) return null;
        if (Behavior.ForcedException is ExceptionCode forced) return PduBuilder.ExceptionResponse(request.RawFunction, forced);
        if (request.IsException || Behavior.DisabledFunctions.Contains(request.Function))
            return PduBuilder.ExceptionResponse(request.RawFunction, ExceptionCode.IllegalFunction);

        var p = request.Span;
        try
        {
            var rsp = request.RawFunction switch
            {
                0x01 => ReadBits(p, DataTable.Coil, request),
                0x02 => ReadBits(p, DataTable.DiscreteInput, request),
                0x03 => ReadRegs(p, DataTable.HoldingRegister, request),
                0x04 => ReadRegs(p, DataTable.InputRegister, request),
                0x05 => WriteSingleCoil(p, request),
                0x06 => WriteSingleRegister(p, request),
                0x07 => PduBuilder.ReadExceptionStatusResponse(0),
                0x08 => Diagnostics(p, request),
                0x0B => CommEventCounter(),
                0x0F => WriteCoils(p, request),
                0x10 => WriteRegs(p, request),
                0x11 => PduBuilder.ReportServerIdResponse(System.Text.Encoding.ASCII.GetBytes(Behavior.DeviceName), running: true),
                0x16 => MaskWrite(p, request),
                0x17 => ReadWrite(p, request),
                0x2B => DeviceId(p, request),
                _    => Ex(request, ExceptionCode.IllegalFunction),
            };
            if (!rsp.IsException && request.Function is not (FunctionCode.Diagnostics or FunctionCode.GetCommEventCounter))
                _eventCounter++;
            return rsp;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
        {
            return Ex(request, ExceptionCode.IllegalDataValue);   // pedido curto/malformado
        }
    }

    private static ModbusPdu Ex(ModbusPdu req, ExceptionCode code) => PduBuilder.ExceptionResponse(req.RawFunction, code);
    private static ushort U16(ReadOnlySpan<byte> p, int i) => BinaryPrimitives.ReadUInt16BigEndian(p[i..]);

    private ModbusPdu ReadBits(ReadOnlySpan<byte> p, DataTable table, ModbusPdu req)
    {
        if (p.Length != 5) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1), q = U16(p, 3);
        if (q is < 1 or > PduBuilder.MaxReadBits) return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(table, a, q)) return Ex(req, ExceptionCode.IllegalDataAddress);
        return PduBuilder.ReadBitsResponse(req.Function, Map.ReadBits(table, a, q));
    }

    private ModbusPdu ReadRegs(ReadOnlySpan<byte> p, DataTable table, ModbusPdu req)
    {
        if (p.Length != 5) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1), q = U16(p, 3);
        if (q is < 1 or > PduBuilder.MaxReadRegisters) return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(table, a, q)) return Ex(req, ExceptionCode.IllegalDataAddress);
        return PduBuilder.ReadRegistersResponse(req.Function, Map.ReadRegisters(table, a, q));
    }

    private ModbusPdu WriteSingleCoil(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length != 5) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1), v = U16(p, 3);
        if (v is not (0xFF00 or 0x0000)) return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(DataTable.Coil, a, 1)) return Ex(req, ExceptionCode.IllegalDataAddress);
        Map.WriteBits(DataTable.Coil, a, [v == 0xFF00], MapChangeSource.Remote);
        return req;
    }

    private ModbusPdu WriteSingleRegister(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length != 5) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1);
        if (!Map.IsValid(DataTable.HoldingRegister, a, 1)) return Ex(req, ExceptionCode.IllegalDataAddress);
        Map.WriteRegisters(DataTable.HoldingRegister, a, [U16(p, 3)], MapChangeSource.Remote);
        return req;
    }

    private ModbusPdu WriteCoils(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length < 6) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1), q = U16(p, 3);
        int bc = p[5];
        if (q is < 1 or > PduBuilder.MaxWriteBits || bc != (q + 7) / 8 || p.Length != 6 + bc) return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(DataTable.Coil, a, q)) return Ex(req, ExceptionCode.IllegalDataAddress);
        Map.WriteBits(DataTable.Coil, a, PduBuilder.UnpackBits(p[6..], q), MapChangeSource.Remote);
        return PduBuilder.WriteMultipleResponse(FunctionCode.WriteMultipleCoils, a, q);
    }

    private ModbusPdu WriteRegs(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length < 6) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1), q = U16(p, 3);
        int bc = p[5];
        if (q is < 1 or > PduBuilder.MaxWriteRegisters || bc != q * 2 || p.Length != 6 + bc) return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(DataTable.HoldingRegister, a, q)) return Ex(req, ExceptionCode.IllegalDataAddress);
        var vals = new ushort[q];
        for (int i = 0; i < q; i++) vals[i] = U16(p, 6 + i * 2);
        Map.WriteRegisters(DataTable.HoldingRegister, a, vals, MapChangeSource.Remote);
        return PduBuilder.WriteMultipleResponse(FunctionCode.WriteMultipleRegisters, a, q);
    }

    private ModbusPdu MaskWrite(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length != 7) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort a = U16(p, 1);
        if (!Map.IsValid(DataTable.HoldingRegister, a, 1)) return Ex(req, ExceptionCode.IllegalDataAddress);
        Map.MaskWrite(a, U16(p, 3), U16(p, 5));
        return req;
    }

    private ModbusPdu ReadWrite(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length < 10) return Ex(req, ExceptionCode.IllegalDataValue);
        ushort ra = U16(p, 1), rq = U16(p, 3), wa = U16(p, 5), wq = U16(p, 7);
        int bc = p[9];
        if (rq is < 1 or > PduBuilder.MaxReadRegisters || wq is < 1 or > PduBuilder.MaxRwWriteRegisters || bc != wq * 2 || p.Length != 10 + bc)
            return Ex(req, ExceptionCode.IllegalDataValue);
        if (!Map.IsValid(DataTable.HoldingRegister, ra, rq) || !Map.IsValid(DataTable.HoldingRegister, wa, wq))
            return Ex(req, ExceptionCode.IllegalDataAddress);
        var vals = new ushort[wq];
        for (int i = 0; i < wq; i++) vals[i] = U16(p, 10 + i * 2);
        Map.WriteRegisters(DataTable.HoldingRegister, wa, vals, MapChangeSource.Remote);   // a norma escreve antes de ler
        return PduBuilder.ReadRegistersResponse(FunctionCode.ReadWriteMultipleRegisters, Map.ReadRegisters(DataTable.HoldingRegister, ra, rq));
    }

    private ModbusPdu Diagnostics(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length < 3) return Ex(req, ExceptionCode.IllegalDataValue);
        return U16(p, 1) == 0x0000 ? req : Ex(req, ExceptionCode.IllegalFunction);   // só Return Query Data
    }

    private ModbusPdu CommEventCounter() =>
        PduBuilder.Raw(0x0B, 0x00, 0x00, (byte)(_eventCounter >> 8), (byte)_eventCounter);

    private ModbusPdu DeviceId(ReadOnlySpan<byte> p, ModbusPdu req)
    {
        if (p.Length != 4 || p[1] != 0x0E) return Ex(req, ExceptionCode.IllegalFunction);
        // Básico (código 01): VendorName, ProductCode, MajorMinorRevision.
        byte[][] objs =
        [
            "Softenge"u8.ToArray(),
            System.Text.Encoding.ASCII.GetBytes(Behavior.DeviceName),
            System.Text.Encoding.ASCII.GetBytes(typeof(SlaveProcessor).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"),
        ];
        var r = new List<byte> { 0x2B, 0x0E, p[2], 0x01, 0x00, 0x00, (byte)objs.Length };
        for (int i = 0; i < objs.Length; i++) { r.Add((byte)i); r.Add((byte)objs[i].Length); r.AddRange(objs[i]); }
        return new ModbusPdu(r.ToArray());
    }
}
