using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Tests;

public class Crc16Tests
{
    // Exemplos conhecidos (Modbus over Serial Line e telegramas reais de mercado).
    [Theory]
    [InlineData("01 03 00 00 00 0A", 0xCDC5)]   // na linha: C5 CD
    [InlineData("11 03 00 6B 00 03", 0x8776)]   // exemplo da norma: 76 87
    [InlineData("01 06 00 01 00 03", 0x0B98)]   // 98 0B
    public void Compute_matches_known_values(string hex, int expected)
    {
        Assert.Equal((ushort)expected, Crc16.Compute(Hex.Parse(hex)));
    }

    [Fact]
    public void Check_accepts_valid_and_rejects_corrupted_frame()
    {
        var frame = Hex.Parse("11 03 00 6B 00 03 76 87");
        Assert.True(Crc16.Check(frame));
        frame[3] ^= 0x01;
        Assert.False(Crc16.Check(frame));
    }

    [Fact]
    public void Check_rejects_too_short() => Assert.False(Crc16.Check([0x01, 0x02]));

    [Fact]
    public void Ascii_check_value_123456789()
    {
        // Valor de verificação do CRC-16/MODBUS no catálogo de CRCs: 0x4B37.
        Assert.Equal(0x4B37, Crc16.Compute("123456789"u8));
    }
}
