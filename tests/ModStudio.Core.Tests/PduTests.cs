using ModStudio.Core.Protocol;

namespace ModStudio.Core.Tests;

public class PduBuilderTests
{
    [Fact]
    public void Read_holding_registers_request_layout()
    {
        Assert.Equal("03 00 6B 00 03", PduBuilder.ReadHoldingRegisters(0x006B, 3).ToString());
    }

    [Fact]
    public void Write_multiple_coils_packs_lsb_first()
    {
        // Exemplo da especificação: 10 bobinas a partir de 19 (0x13), valores CD 01.
        bool[] bits = [true, false, true, true, false, false, true, true, true, false];
        Assert.Equal("0F 00 13 00 0A 02 CD 01", PduBuilder.WriteMultipleCoils(0x13, bits).ToString());
    }

    [Fact]
    public void Write_single_coil_uses_FF00()
    {
        Assert.Equal("05 00 AC FF 00", PduBuilder.WriteSingleCoil(0xAC, true).ToString());
        Assert.Equal("05 00 AC 00 00", PduBuilder.WriteSingleCoil(0xAC, false).ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(126)]
    public void Read_registers_rejects_illegal_quantity(int qty)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PduBuilder.ReadHoldingRegisters(0, (ushort)qty));
    }

    [Fact]
    public void Read_rejects_range_past_65535()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PduBuilder.ReadHoldingRegisters(65535, 2));
        PduBuilder.ReadHoldingRegisters(65535, 1);   // último registrador é legal
    }

    [Fact]
    public void Exception_response_sets_high_bit()
    {
        var p = PduBuilder.ExceptionResponse(FunctionCode.ReadHoldingRegisters, ExceptionCode.IllegalDataAddress);
        Assert.Equal("83 02", p.ToString());
        Assert.True(p.IsException);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, p.Function);
        Assert.Equal(ExceptionCode.IllegalDataAddress, p.Exception);
    }

    [Fact]
    public void Pack_unpack_roundtrip()
    {
        var rnd = new Random(5);
        for (int n = 1; n < 40; n++)
        {
            var bits = Enumerable.Range(0, n).Select(_ => rnd.Next(2) == 1).ToArray();
            Assert.Equal(bits, PduBuilder.UnpackBits(PduBuilder.PackBits(bits), n));
        }
    }
}

public class PduLengthTests
{
    [Theory]
    [InlineData("03", PduDirection.Request, 5)]
    [InlineData("03 06", PduDirection.Response, 8)]
    [InlineData("10 00 01 00 02", PduDirection.Request, -1)]          // falta o byte count
    [InlineData("10 00 01 00 02 04", PduDirection.Request, 10)]
    [InlineData("10", PduDirection.Response, 5)]
    [InlineData("83", PduDirection.Response, 2)]
    [InlineData("17 00 00 00 01 00 00 00 02 04", PduDirection.Request, 14)]
    [InlineData("16", PduDirection.Request, 7)]
    [InlineData("2B 0E", PduDirection.Request, 4)]
    [InlineData("18 00 06", PduDirection.Response, 9)]
    [InlineData("07", PduDirection.Request, 1)]
    public void Length_from_prefix(string hex, PduDirection dir, int expected)
    {
        var r = PduLength.Get(Hex.Parse(hex), dir);
        if (expected < 0) Assert.Equal(PduLengthStatus.NeedMore, r.Status);
        else { Assert.Equal(PduLengthStatus.Known, r.Status); Assert.Equal(expected, r.Length); }
    }

    [Fact]
    public void Unknown_function_is_unknown()
    {
        Assert.Equal(PduLengthStatus.Unknown, PduLength.Get([0x41], PduDirection.Request).Status);
    }

    [Fact]
    public void Device_identification_response_length()
    {
        var pdu = Hex.Parse("2B 0E 01 01 00 00 02 00 03 41 42 43 01 02 58 59");
        var r = PduLength.Get(pdu, PduDirection.Response);
        Assert.Equal(PduLengthResult.Known(pdu.Length), r);
    }
}

public class PduDecoderTests
{
    [Fact]
    public void Decodes_read_holding_request()
    {
        var info = PduDecoder.DecodeRequest(PduBuilder.ReadHoldingRegisters(107, 3));
        Assert.True(info.IsValid);
        Assert.Equal((ushort)107, info.Address);
        Assert.Equal((ushort)3, info.Quantity);
        Assert.Contains("Read Holding Registers", info.Summary);
    }

    [Fact]
    public void Decodes_read_holding_response_from_spec()
    {
        // Exemplo da especificação: 3 registradores 022B 0000 0064.
        var rsp = new ModbusPdu(Hex.Parse("03 06 02 2B 00 00 00 64"));
        var info = PduDecoder.DecodeResponse(rsp, PduBuilder.ReadHoldingRegisters(107, 3));
        Assert.True(info.IsValid, string.Join("; ", info.Errors));
        Assert.Equal(new ushort[] { 0x022B, 0x0000, 0x0064 }, info.Registers);
        Assert.Equal((ushort)107, info.Address);
    }

    [Fact]
    public void Read_coils_response_is_trimmed_to_requested_quantity()
    {
        // Exemplo da especificação: 19 bobinas a partir de 20, resposta CD 6B 05.
        var rsp = new ModbusPdu(Hex.Parse("01 03 CD 6B 05"));
        var info = PduDecoder.DecodeResponse(rsp, PduBuilder.ReadCoils(19, 19));
        Assert.True(info.IsValid, string.Join("; ", info.Errors));
        Assert.Equal(19, info.Bits!.Length);
        Assert.True(info.Bits[0]);   // CD = 1100 1101 → bobina 20 ligada
        Assert.False(info.Bits[1]);

        var noRequest = PduDecoder.DecodeResponse(rsp);
        Assert.Equal(24, noRequest.Bits!.Length);
    }

    [Fact]
    public void Flags_byte_count_mismatch_against_request()
    {
        var rsp = PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [1, 2]);
        var info = PduDecoder.DecodeResponse(rsp, PduBuilder.ReadHoldingRegisters(0, 3));
        Assert.False(info.IsValid);
        Assert.Contains(info.Errors, e => e.Contains("Byte count 4"));
    }

    [Fact]
    public void Flags_length_that_disagrees_with_byte_count()
    {
        var info = PduDecoder.DecodeResponse(new ModbusPdu(Hex.Parse("03 06 00 01 00 02")));
        Assert.Contains(info.Errors, e => e.Contains("esperado 8"));
        Assert.Equal(2, info.Registers!.Length);   // decodifica o que tem
    }

    [Fact]
    public void Flags_invalid_coil_value()
    {
        var info = PduDecoder.DecodeRequest(PduBuilder.Raw(0x05, 0x00, 0x01, 0x12, 0x34));
        Assert.Contains(info.Errors, e => e.Contains("0x1234"));
    }

    [Fact]
    public void Flags_write_multiple_registers_byte_count()
    {
        var info = PduDecoder.DecodeRequest(PduBuilder.Raw(0x10, 0x00, 0x01, 0x00, 0x02, 0x03, 0x00, 0x0A, 0x01));
        Assert.Contains(info.Errors, e => e.Contains("Byte count 3"));
    }

    [Fact]
    public void Decodes_exception_response()
    {
        var info = PduDecoder.DecodeResponse(PduBuilder.ExceptionResponse(FunctionCode.ReadInputRegisters, ExceptionCode.ServerDeviceBusy));
        Assert.True(info.IsValid);
        Assert.True(info.IsException);
        Assert.Equal(ExceptionCode.ServerDeviceBusy, info.Exception);
        Assert.Contains("ocupado", info.Summary);
    }

    [Fact]
    public void Unknown_exception_code_is_reported()
    {
        var info = PduDecoder.DecodeResponse(PduBuilder.Raw(0x83, 0x55));
        Assert.Contains(info.Errors, e => e.Contains("0x55"));
    }

    [Fact]
    public void Unknown_function_is_reported_not_thrown()
    {
        var info = PduDecoder.DecodeRequest(PduBuilder.Raw(0x41, 0x01, 0x02));
        Assert.Contains(info.Errors, e => e.Contains("desconhecido"));
    }

    [Fact]
    public void Truncated_request_never_throws()
    {
        foreach (byte fc in new byte[] { 1, 2, 3, 4, 5, 6, 8, 0x0F, 0x10, 0x16, 0x17, 0x18, 0x2B })
        {
            var info = PduDecoder.DecodeRequest(PduBuilder.Raw(fc));
            Assert.False(info.IsValid);
            var rsp = PduDecoder.DecodeResponse(PduBuilder.Raw(fc));
            Assert.False(rsp.IsValid);
        }
    }

    [Fact]
    public void Read_write_multiple_request()
    {
        var req = PduBuilder.ReadWriteMultipleRegisters(3, 6, 14, [0x00FF, 0x00FF, 0x00FF]);
        Assert.Equal("17 00 03 00 06 00 0E 00 03 06 00 FF 00 FF 00 FF", req.ToString());   // exemplo da especificação
        var info = PduDecoder.DecodeRequest(req);
        Assert.True(info.IsValid);
        Assert.Equal((ushort)14, info.WriteAddress);
        Assert.Equal(3, info.Registers!.Length);
    }

    [Fact]
    public void Write_echo_must_match()
    {
        var req = PduBuilder.WriteSingleRegister(1, 3);
        Assert.Empty(ResponseValidator.Check(req, req));
        Assert.NotEmpty(ResponseValidator.Check(req, PduBuilder.WriteSingleRegister(1, 4)));
    }

    [Fact]
    public void Function_mismatch_is_reported()
    {
        var errs = ResponseValidator.Check(PduBuilder.ReadHoldingRegisters(0, 1),
                                           PduBuilder.ReadRegistersResponse(FunctionCode.ReadInputRegisters, [1]));
        Assert.Single(errs);
    }
}

public class HexTests
{
    [Fact]
    public void Parse_accepts_common_separators()
    {
        Assert.Equal(new byte[] { 1, 0xAB, 0xCD }, Hex.Parse("01-ab:0xCD"));
        Assert.Equal(new byte[] { 1, 0xAB }, Hex.Parse("01AB"));
        Assert.Throws<FormatException>(() => Hex.Parse("0AB"));
    }

    [Fact]
    public void Format_is_upper_with_spaces() => Assert.Equal("01 AB", Hex.Format([1, 0xAB]));
}
