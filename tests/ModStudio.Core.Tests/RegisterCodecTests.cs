using ModStudio.Core.Data;

namespace ModStudio.Core.Tests;

public class RegisterCodecTests
{
    // 123.456f = 0x42F6E979
    [Theory]
    [InlineData(WordOrder.ABCD, 0x42F6, 0xE979)]
    [InlineData(WordOrder.CDAB, 0xE979, 0x42F6)]
    [InlineData(WordOrder.BADC, 0xF642, 0x79E9)]
    [InlineData(WordOrder.DCBA, 0x79E9, 0xF642)]
    public void Float32_word_orders(WordOrder order, int r0, int r1)
    {
        ushort[] regs = [(ushort)r0, (ushort)r1];
        Assert.Equal(123.456f, (float)RegisterCodec.Decode(regs, RegisterDataType.Float32, order));
        Assert.Equal(regs, RegisterCodec.Encode(123.456f, RegisterDataType.Float32, order));
    }

    [Fact]
    public void Int16_negative() => Assert.Equal(-2, RegisterCodec.Decode([0xFFFE], RegisterDataType.Int16));

    [Fact]
    public void Int32_roundtrip()
    {
        var regs = RegisterCodec.Encode(-100000, RegisterDataType.Int32, WordOrder.CDAB);
        Assert.Equal(-100000, RegisterCodec.Decode(regs, RegisterDataType.Int32, WordOrder.CDAB));
    }

    [Fact]
    public void Format_hex_and_binary()
    {
        Assert.Equal("0x00AF", RegisterCodec.Format([0x00AF], RegisterDataType.Hex16));
        Assert.Equal("00000000 10101111", RegisterCodec.Format([0x00AF], RegisterDataType.Binary16));
    }

    [Fact]
    public void UInt64_keeps_full_precision_in_text()
    {
        ushort[] regs = [0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF];
        Assert.Equal("18446744073709551615", RegisterCodec.Format(regs, RegisterDataType.UInt64));
    }

    [Fact]
    public void Too_few_registers_throws() =>
        Assert.Throws<ArgumentException>(() => RegisterCodec.Decode([1], RegisterDataType.Float32));
}
