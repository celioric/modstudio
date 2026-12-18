using System.Buffers.Binary;

namespace ModStudio.Core.Protocol;

/// <summary>
/// Decodifica PDUs em <see cref="PduInfo"/>. Nunca lança exceção por telegrama
/// malformado: o que estiver errado vai para <see cref="PduInfo.Errors"/>, porque no
/// analisador o telegrama ruim é justamente o que interessa mostrar.
/// </summary>
public static class PduDecoder
{
    public static PduInfo Decode(ModbusPdu pdu, PduDirection direction, ModbusPdu? request = null) =>
        direction == PduDirection.Request ? DecodeRequest(pdu) : DecodeResponse(pdu, request);

    // ── Pedidos ──────────────────────────────────────────────────────────────

    public static PduInfo DecodeRequest(ModbusPdu pdu)
    {
        var p = pdu.Span;
        var errors = new List<string>();
        string fn = FunctionCodeInfo.Describe(pdu.RawFunction);

        if (pdu.IsException)
        {
            errors.Add(Strings.Pdu_ReqExcBit);
            return new PduInfo { Direction = PduDirection.Request, Pdu = pdu, Errors = errors, Summary = fn };
        }

        CheckLength(p, PduDirection.Request, errors);

        switch (pdu.RawFunction)
        {
            case 0x01: case 0x02: case 0x03: case 0x04:
            {
                if (p.Length < 5) break;
                ushort a = U16(p, 1), q = U16(p, 3);
                int max = pdu.RawFunction <= 0x02 ? PduBuilder.MaxReadBits : PduBuilder.MaxReadRegisters;
                CheckQty(q, max, errors);
                CheckRange(a, q, errors);
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Qty}={q}", address: a, quantity: q);
            }
            case 0x05:
            {
                if (p.Length < 5) break;
                ushort a = U16(p, 1), v = U16(p, 3);
                if (v is not (0xFF00 or 0x0000)) errors.Add(UiLanguage.F(Strings.Pdu_BadCoil, v));
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Value}={(v == 0xFF00 ? "ON" : v == 0 ? "OFF" : $"0x{v:X4}")}",
                            address: a, quantity: 1, bits: [v == 0xFF00]);
            }
            case 0x06:
            {
                if (p.Length < 5) break;
                ushort a = U16(p, 1), v = U16(p, 3);
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Value}={v}", address: a, quantity: 1, registers: [v]);
            }
            case 0x0F:
            {
                if (p.Length < 6) break;
                ushort a = U16(p, 1), q = U16(p, 3);
                int bc = p[5];
                CheckQty(q, PduBuilder.MaxWriteBits, errors);
                CheckRange(a, q, errors);
                if (bc != (q + 7) / 8) errors.Add(UiLanguage.F(Strings.Pdu_BcCoils, bc, q, (q + 7) / 8));
                bool[]? bits = p.Length >= 6 + bc && q <= bc * 8 ? PduBuilder.UnpackBits(p[6..], q) : null;
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Qty}={q}", address: a, quantity: q, byteCount: bc, bits: bits);
            }
            case 0x10:
            {
                if (p.Length < 6) break;
                ushort a = U16(p, 1), q = U16(p, 3);
                int bc = p[5];
                CheckQty(q, PduBuilder.MaxWriteRegisters, errors);
                CheckRange(a, q, errors);
                if (bc != q * 2) errors.Add(UiLanguage.F(Strings.Pdu_BcRegs, bc, q, q * 2));
                var regs = ReadRegs(p, 6, Math.Min(q, (p.Length - 6) / 2));
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Qty}={q}", address: a, quantity: q, byteCount: bc, registers: regs);
            }
            case 0x16:
            {
                if (p.Length < 7) break;
                ushort a = U16(p, 1);
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} AND=0x{U16(p, 3):X4} OR=0x{U16(p, 5):X4}",
                            address: a, quantity: 1, registers: [U16(p, 3), U16(p, 5)]);
            }
            case 0x17:
            {
                if (p.Length < 10) break;
                ushort ra = U16(p, 1), rq = U16(p, 3), wa = U16(p, 5), wq = U16(p, 7);
                int bc = p[9];
                CheckQty(rq, PduBuilder.MaxReadRegisters, errors);
                CheckQty(wq, PduBuilder.MaxRwWriteRegisters, errors);
                CheckRange(ra, rq, errors);
                CheckRange(wa, wq, errors);
                if (bc != wq * 2) errors.Add(UiLanguage.F(Strings.Pdu_BcRegs, bc, wq, wq * 2));
                var regs = ReadRegs(p, 10, Math.Min(wq, (p.Length - 10) / 2));
                return new PduInfo
                {
                    Direction = PduDirection.Request, Pdu = pdu, Errors = errors,
                    Address = ra, Quantity = rq, WriteAddress = wa, WriteQuantity = wq, ByteCount = bc, Registers = regs,
                    Summary = $"{fn}  {Strings.Pdu_Read} {Strings.Pdu_Addr}={ra} {Strings.Pdu_Qty}={rq}; {Strings.Pdu_Write} {Strings.Pdu_Addr}={wa} {Strings.Pdu_Qty}={wq}",
                };
            }
            case 0x08:
            {
                if (p.Length < 3) break;
                ushort sub = U16(p, 1);
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_SubFn}={sub:X4}", subFunction: sub, payload: p[3..].ToArray());
            }
            case 0x18:
            {
                if (p.Length < 3) break;
                ushort a = U16(p, 1);
                return Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a}", address: a);
            }
            case 0x2B:
            {
                if (p.Length < 2) break;
                return Make(pdu, errors, p[1] == 0x0E && p.Length >= 4
                        ? $"{fn}  Read Device Id {Strings.Pdu_Code}={p[2]:X2} {Strings.Pdu_Object}={p[3]:X2}"
                        : $"{fn}  MEI={p[1]:X2}",
                    subFunction: p[1], payload: p[2..].ToArray());
            }
            case 0x07: case 0x0B: case 0x0C: case 0x11:
                return Make(pdu, errors, fn);
            case 0x14: case 0x15:
                return Make(pdu, errors, fn, byteCount: p.Length > 1 ? p[1] : null, payload: p.Length > 2 ? p[2..].ToArray() : null);
            default:
                if (!FunctionCodeInfo.IsKnown(pdu.RawFunction))
                    errors.Add(UiLanguage.F(Strings.Pdu_UnknownFn, pdu.RawFunction));
                return Make(pdu, errors, fn, payload: p[1..].ToArray());
        }

        // Caiu num 'break': curto demais para ler os campos.
        if (errors.Count == 0) errors.Add(Strings.Pdu_TooShort);
        return Make(pdu, errors, fn);
    }

    // ── Respostas ────────────────────────────────────────────────────────────

    /// <param name="request">Pedido correspondente, se conhecido: permite cortar os bits
    /// na quantidade pedida e conferir a resposta (<see cref="ResponseValidator"/>).</param>
    public static PduInfo DecodeResponse(ModbusPdu pdu, ModbusPdu? request = null)
    {
        var p = pdu.Span;
        var errors = new List<string>();
        string fn = FunctionCodeInfo.Describe(pdu.RawFunction);
        PduInfo? reqInfo = request is null ? null : DecodeRequest(request);

        if (pdu.IsException)
        {
            if (p.Length != 2) errors.Add(UiLanguage.F(Strings.Pdu_ExcLen, p.Length));
            string ex = p.Length >= 2 ? ExceptionCodeInfo.Describe(p[1]) : "?";
            if (p.Length >= 2 && !Enum.IsDefined(typeof(ExceptionCode), p[1]))
                errors.Add(UiLanguage.F(Strings.Pdu_ExcUndefined, p[1]));
            AddRequestErrors(pdu, request, errors);
            return Make(pdu, errors, $"{fn}  {ex}", PduDirection.Response);
        }

        CheckLength(p, PduDirection.Response, errors);
        PduInfo result;

        switch (pdu.RawFunction)
        {
            case 0x01: case 0x02:
            {
                if (p.Length < 2) goto tooShort;
                int bc = p[1];
                int available = Math.Min(bc, p.Length - 2);
                int count = reqInfo?.Quantity is ushort q && q <= available * 8 ? q : available * 8;
                var bits = PduBuilder.UnpackBits(p[2..], count);
                result = Make(pdu, errors, $"{fn}  {count} bits", PduDirection.Response,
                              address: reqInfo?.Address, quantity: (ushort)count, byteCount: bc, bits: bits);
                break;
            }
            case 0x03: case 0x04: case 0x17:
            {
                if (p.Length < 2) goto tooShort;
                int bc = p[1];
                if (bc % 2 != 0) errors.Add(UiLanguage.F(Strings.Pdu_BcOdd, bc));
                var regs = ReadRegs(p, 2, Math.Min(bc, p.Length - 2) / 2);
                result = Make(pdu, errors, $"{fn}  {regs.Length} {Strings.Pdu_Registers}", PduDirection.Response,
                              address: reqInfo?.Address, quantity: (ushort)regs.Length, byteCount: bc, registers: regs);
                break;
            }
            case 0x05:
            {
                if (p.Length < 5) goto tooShort;
                ushort a = U16(p, 1), v = U16(p, 3);
                result = Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Value}={(v == 0xFF00 ? "ON" : v == 0 ? "OFF" : $"0x{v:X4}")}",
                              PduDirection.Response, address: a, quantity: 1, bits: [v == 0xFF00]);
                break;
            }
            case 0x06:
            {
                if (p.Length < 5) goto tooShort;
                ushort a = U16(p, 1), v = U16(p, 3);
                result = Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Value}={v}", PduDirection.Response, address: a, quantity: 1, registers: [v]);
                break;
            }
            case 0x0F: case 0x10:
            {
                if (p.Length < 5) goto tooShort;
                ushort a = U16(p, 1), q = U16(p, 3);
                result = Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a} {Strings.Pdu_Qty}={q}", PduDirection.Response, address: a, quantity: q);
                break;
            }
            case 0x16:
            {
                if (p.Length < 7) goto tooShort;
                ushort a = U16(p, 1);
                result = Make(pdu, errors, $"{fn}  {Strings.Pdu_Addr}={a}", PduDirection.Response, address: a, quantity: 1,
                              registers: [U16(p, 3), U16(p, 5)]);
                break;
            }
            case 0x07:
            {
                if (p.Length < 2) goto tooShort;
                result = Make(pdu, errors, $"{fn}  status=0x{p[1]:X2}", PduDirection.Response, payload: [p[1]]);
                break;
            }
            case 0x08:
            {
                if (p.Length < 3) goto tooShort;
                ushort sub = U16(p, 1);
                result = Make(pdu, errors, $"{fn}  {Strings.Pdu_SubFn}={sub:X4}", PduDirection.Response, subFunction: sub, payload: p[3..].ToArray());
                break;
            }
            case 0x0B:
            {
                if (p.Length < 5) goto tooShort;
                result = Make(pdu, errors, $"{fn}  status=0x{U16(p, 1):X4} {Strings.Pdu_Events}={U16(p, 3)}", PduDirection.Response,
                              registers: [U16(p, 1), U16(p, 3)]);
                break;
            }
            case 0x0C: case 0x11: case 0x14: case 0x15:
            {
                if (p.Length < 2) goto tooShort;
                int bc = p[1];
                result = Make(pdu, errors, $"{fn}  {bc} bytes", PduDirection.Response, byteCount: bc,
                              payload: p[2..].ToArray());
                break;
            }
            case 0x18:
            {
                if (p.Length < 5) goto tooShort;
                int bc = U16(p, 1), fifo = U16(p, 3);
                var regs = ReadRegs(p, 5, Math.Min(fifo, (p.Length - 5) / 2));
                if (bc != 2 + fifo * 2) errors.Add(UiLanguage.F(Strings.Pdu_BcFifo, bc, fifo, 2 + fifo * 2));
                result = Make(pdu, errors, $"{fn}  {fifo} {Strings.Pdu_Registers}", PduDirection.Response, byteCount: bc,
                              quantity: (ushort)fifo, registers: regs);
                break;
            }
            case 0x2B:
            {
                if (p.Length < 2) goto tooShort;
                result = Make(pdu, errors, $"{fn}  MEI={p[1]:X2}", PduDirection.Response, subFunction: p[1], payload: p[2..].ToArray());
                break;
            }
            default:
                if (!FunctionCodeInfo.IsKnown(pdu.RawFunction))
                    errors.Add(UiLanguage.F(Strings.Pdu_UnknownFn, pdu.RawFunction));
                result = Make(pdu, errors, fn, PduDirection.Response, payload: p[1..].ToArray());
                break;
        }

        AddRequestErrors(pdu, request, errors);
        return result;

    tooShort:
        if (errors.Count == 0) errors.Add(Strings.Pdu_TooShort);
        AddRequestErrors(pdu, request, errors);
        return Make(pdu, errors, fn, PduDirection.Response);
    }

    private static void AddRequestErrors(ModbusPdu response, ModbusPdu? request, List<string> errors)
    {
        if (request is not null) errors.AddRange(ResponseValidator.Check(request, response));
    }

    // ── Auxiliares ───────────────────────────────────────────────────────────

    private static void CheckLength(ReadOnlySpan<byte> p, PduDirection dir, List<string> errors)
    {
        var len = PduLength.Get(p, dir);
        switch (len.Status)
        {
            case PduLengthStatus.Known when len.Length != p.Length:
                errors.Add(UiLanguage.F(Strings.Pdu_Size, p.Length, len.Length));
                break;
            case PduLengthStatus.NeedMore:
                errors.Add(UiLanguage.F(Strings.Pdu_Incomplete, p.Length, len.Length));
                break;
        }
        if (p.Length > ModbusPdu.MaxLength) errors.Add(UiLanguage.F(Strings.Pdu_TooLong, p.Length, ModbusPdu.MaxLength));
    }

    private static void CheckQty(int q, int max, List<string> errors)
    {
        if (q < 1 || q > max) errors.Add(UiLanguage.F(Strings.Pdu_QtyLimit, q, max));
    }

    private static void CheckRange(ushort a, int q, List<string> errors)
    {
        if (a + q > 0x10000) errors.Add(UiLanguage.F(Strings.Pdu_RangeEnd, a, q));
    }

    internal static ushort U16(ReadOnlySpan<byte> p, int i) => BinaryPrimitives.ReadUInt16BigEndian(p[i..]);

    private static ushort[] ReadRegs(ReadOnlySpan<byte> p, int offset, int count)
    {
        if (count <= 0) return [];
        var r = new ushort[count];
        for (int i = 0; i < count; i++) r[i] = U16(p, offset + i * 2);
        return r;
    }

    private static PduInfo Make(ModbusPdu pdu, List<string> errors, string summary,
                                PduDirection direction = PduDirection.Request,
                                ushort? address = null, ushort? quantity = null, int? byteCount = null,
                                ushort[]? registers = null, bool[]? bits = null,
                                ushort? subFunction = null, byte[]? payload = null) => new()
    {
        Direction = direction, Pdu = pdu, Errors = errors, Summary = summary,
        Address = address, Quantity = quantity, ByteCount = byteCount,
        Registers = registers, Bits = bits, SubFunction = subFunction, Payload = payload,
    };
}
