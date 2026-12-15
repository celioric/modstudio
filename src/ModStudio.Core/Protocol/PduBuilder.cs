using System.Buffers.Binary;

namespace ModStudio.Core.Protocol;

/// <summary>
/// Monta PDUs de pedido e de resposta. Valida os limites da especificação para não
/// gerar sem querer um telegrama ilegal; para gerar um de propósito (teste de
/// robustez), use <see cref="Raw"/>.
/// </summary>
public static class PduBuilder
{
    public const int MaxReadBits       = 2000;
    public const int MaxReadRegisters  = 125;
    public const int MaxWriteBits      = 1968;
    public const int MaxWriteRegisters = 123;
    public const int MaxRwWriteRegisters = 121;

    public static ModbusPdu Raw(params byte[] bytes) => new(bytes);

    // ── Pedidos ──────────────────────────────────────────────────────────────

    public static ModbusPdu ReadCoils(ushort address, ushort quantity)            => ReadRequest(FunctionCode.ReadCoils, address, quantity, MaxReadBits);
    public static ModbusPdu ReadDiscreteInputs(ushort address, ushort quantity)   => ReadRequest(FunctionCode.ReadDiscreteInputs, address, quantity, MaxReadBits);
    public static ModbusPdu ReadHoldingRegisters(ushort address, ushort quantity) => ReadRequest(FunctionCode.ReadHoldingRegisters, address, quantity, MaxReadRegisters);
    public static ModbusPdu ReadInputRegisters(ushort address, ushort quantity)   => ReadRequest(FunctionCode.ReadInputRegisters, address, quantity, MaxReadRegisters);

    public static ModbusPdu ReadRequest(FunctionCode fc, ushort address, ushort quantity, int max)
    {
        CheckQuantity(quantity, max);
        CheckRange(address, quantity);
        return Fixed5(fc, address, quantity);
    }

    public static ModbusPdu WriteSingleCoil(ushort address, bool value) =>
        Fixed5(FunctionCode.WriteSingleCoil, address, value ? (ushort)0xFF00 : (ushort)0x0000);

    public static ModbusPdu WriteSingleRegister(ushort address, ushort value) =>
        Fixed5(FunctionCode.WriteSingleRegister, address, value);

    public static ModbusPdu WriteMultipleCoils(ushort address, IReadOnlyList<bool> values)
    {
        CheckQuantity(values.Count, MaxWriteBits);
        CheckRange(address, values.Count);
        byte[] packed = PackBits(values);
        var p = new byte[6 + packed.Length];
        p[0] = (byte)FunctionCode.WriteMultipleCoils;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), (ushort)values.Count);
        p[5] = (byte)packed.Length;
        packed.CopyTo(p, 6);
        return new ModbusPdu(p);
    }

    public static ModbusPdu WriteMultipleRegisters(ushort address, IReadOnlyList<ushort> values)
    {
        CheckQuantity(values.Count, MaxWriteRegisters);
        CheckRange(address, values.Count);
        var p = new byte[6 + values.Count * 2];
        p[0] = (byte)FunctionCode.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), (ushort)values.Count);
        p[5] = (byte)(values.Count * 2);
        WriteRegisters(p.AsSpan(6), values);
        return new ModbusPdu(p);
    }

    public static ModbusPdu MaskWriteRegister(ushort address, ushort andMask, ushort orMask)
    {
        var p = new byte[7];
        p[0] = (byte)FunctionCode.MaskWriteRegister;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), andMask);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(5), orMask);
        return new ModbusPdu(p);
    }

    public static ModbusPdu ReadWriteMultipleRegisters(ushort readAddress, ushort readQuantity,
                                                       ushort writeAddress, IReadOnlyList<ushort> values)
    {
        CheckQuantity(readQuantity, MaxReadRegisters);
        CheckRange(readAddress, readQuantity);
        CheckQuantity(values.Count, MaxRwWriteRegisters);
        CheckRange(writeAddress, values.Count);
        var p = new byte[10 + values.Count * 2];
        p[0] = (byte)FunctionCode.ReadWriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), readAddress);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), readQuantity);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(5), writeAddress);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(7), (ushort)values.Count);
        p[9] = (byte)(values.Count * 2);
        WriteRegisters(p.AsSpan(10), values);
        return new ModbusPdu(p);
    }

    public static ModbusPdu ReadExceptionStatus() => new([(byte)FunctionCode.ReadExceptionStatus]);
    public static ModbusPdu ReportServerId()      => new([(byte)FunctionCode.ReportServerId]);
    public static ModbusPdu GetCommEventCounter() => new([(byte)FunctionCode.GetCommEventCounter]);

    public static ModbusPdu Diagnostics(ushort subFunction, ushort data) =>
        Fixed5(FunctionCode.Diagnostics, subFunction, data);

    /// <summary>2B/0E Read Device Identification.</summary>
    public static ModbusPdu ReadDeviceIdentification(byte readDeviceIdCode = 0x01, byte objectId = 0x00) =>
        new([(byte)FunctionCode.EncapsulatedInterface, 0x0E, readDeviceIdCode, objectId]);

    // ── Respostas ────────────────────────────────────────────────────────────

    public static ModbusPdu ReadBitsResponse(FunctionCode fc, IReadOnlyList<bool> bits)
    {
        byte[] packed = PackBits(bits);
        var p = new byte[2 + packed.Length];
        p[0] = (byte)fc;
        p[1] = (byte)packed.Length;
        packed.CopyTo(p, 2);
        return new ModbusPdu(p);
    }

    public static ModbusPdu ReadRegistersResponse(FunctionCode fc, IReadOnlyList<ushort> values)
    {
        if (values.Count * 2 > 250) throw new ArgumentOutOfRangeException(nameof(values), "Resposta maior que o PDU.");
        var p = new byte[2 + values.Count * 2];
        p[0] = (byte)fc;
        p[1] = (byte)(values.Count * 2);
        WriteRegisters(p.AsSpan(2), values);
        return new ModbusPdu(p);
    }

    /// <summary>Resposta de 0F/10: endereço inicial e quantidade gravada.</summary>
    public static ModbusPdu WriteMultipleResponse(FunctionCode fc, ushort address, ushort quantity) =>
        Fixed5(fc, address, quantity);

    public static ModbusPdu ExceptionResponse(byte functionCode, ExceptionCode code) =>
        new([(byte)(functionCode | FunctionCodeInfo.ExceptionFlag), (byte)code]);

    public static ModbusPdu ExceptionResponse(FunctionCode fc, ExceptionCode code) => ExceptionResponse((byte)fc, code);

    public static ModbusPdu ReadExceptionStatusResponse(byte status) =>
        new([(byte)FunctionCode.ReadExceptionStatus, status]);

    public static ModbusPdu ReportServerIdResponse(ReadOnlySpan<byte> serverId, bool running, ReadOnlySpan<byte> additional = default)
    {
        int n = serverId.Length + 1 + additional.Length;
        var p = new byte[2 + n];
        p[0] = (byte)FunctionCode.ReportServerId;
        p[1] = (byte)n;
        serverId.CopyTo(p.AsSpan(2));
        p[2 + serverId.Length] = running ? (byte)0xFF : (byte)0x00;
        additional.CopyTo(p.AsSpan(3 + serverId.Length));
        return new ModbusPdu(p);
    }

    // ── Auxiliares ───────────────────────────────────────────────────────────

    private static ModbusPdu Fixed5(FunctionCode fc, ushort a, ushort b)
    {
        var p = new byte[5];
        p[0] = (byte)fc;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), a);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(3), b);
        return new ModbusPdu(p);
    }

    private static void CheckQuantity(int quantity, int max)
    {
        if (quantity < 1 || quantity > max)
            throw new ArgumentOutOfRangeException(nameof(quantity), quantity, $"Quantidade deve estar entre 1 e {max}.");
    }

    private static void CheckRange(ushort address, int quantity)
    {
        if (address + quantity > 0x10000)
            throw new ArgumentOutOfRangeException(nameof(address), address, "Faixa ultrapassa o endereço 65535.");
    }

    private static void WriteRegisters(Span<byte> dst, IReadOnlyList<ushort> values)
    {
        for (int i = 0; i < values.Count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(dst[(i * 2)..], values[i]);
    }

    /// <summary>Bits empacotados LSB primeiro, como o Modbus define.</summary>
    public static byte[] PackBits(IReadOnlyList<bool> bits)
    {
        var r = new byte[(bits.Count + 7) / 8];
        for (int i = 0; i < bits.Count; i++)
            if (bits[i]) r[i / 8] |= (byte)(1 << (i % 8));
        return r;
    }

    public static bool[] UnpackBits(ReadOnlySpan<byte> packed, int count)
    {
        var r = new bool[count];
        for (int i = 0; i < count; i++)
            r[i] = (packed[i / 8] & (1 << (i % 8))) != 0;
        return r;
    }
}
