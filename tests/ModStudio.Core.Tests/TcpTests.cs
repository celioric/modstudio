using ModStudio.Core.Protocol;
using ModStudio.Core.Tcp;

namespace ModStudio.Core.Tests;

public class TcpFrameTests
{
    [Fact]
    public void Encode_builds_mbap_header()
    {
        var raw = TcpFrame.Encode(0x0102, 0x11, PduBuilder.ReadHoldingRegisters(0x6B, 3));
        Assert.Equal("01 02 00 00 00 06 11 03 00 6B 00 03", Hex.Format(raw));
    }

    [Fact]
    public void Parse_validates_header()
    {
        var f = TcpFrame.Parse(Hex.Parse("01 02 00 00 00 06 11 03 00 6B 00 03"));
        Assert.Equal(0x0102, f.TransactionId);
        Assert.Equal(0x11, f.UnitId);

        Assert.False(TcpFrame.TryParse(Hex.Parse("01 02 00 01 00 06 11 03 00 6B 00 03"), out _, out var e1));
        Assert.Contains("Protocol ID", e1);
        Assert.False(TcpFrame.TryParse(Hex.Parse("01 02 00 00 00 07 11 03 00 6B 00 03"), out _, out var e2));
        Assert.Contains("Length", e2);
    }
}

public class TcpStreamReassemblerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Reassembles_fragmented_and_coalesced_segments()
    {
        var a = TcpFrame.Encode(1, 1, PduBuilder.ReadHoldingRegisters(0, 10));
        var b = TcpFrame.Encode(2, 1, PduBuilder.WriteSingleRegister(5, 99));
        byte[] stream = [.. a, .. b];

        var r = new TcpStreamReassembler();
        var items = new List<TcpStreamItem>();
        items.AddRange(r.Push(stream.AsSpan(0, 3), T0));
        items.AddRange(r.Push(stream.AsSpan(3, 12), T0.AddMilliseconds(1)));   // fecha 'a' e começa 'b'
        items.AddRange(r.Push(stream.AsSpan(15), T0.AddMilliseconds(2)));

        Assert.Equal(2, items.Count);
        Assert.Equal(a, items[0].Bytes);
        Assert.Equal(T0, items[0].Timestamp);
        Assert.Equal(T0.AddMilliseconds(1), items[0].CompletedAt);
        Assert.Equal(b, items[1].Bytes);
        Assert.Equal((ushort)2, items[1].Frame!.TransactionId);
        Assert.Equal(0, r.PendingBytes);
    }

    [Fact]
    public void Resyncs_after_garbage()
    {
        var a = TcpFrame.Encode(7, 1, PduBuilder.ReadCoils(0, 8));
        var r = new TcpStreamReassembler();
        var items = r.Push([0xDE, 0xAD, 0xBE, .. a], T0);
        Assert.Equal(2, items.Count);
        Assert.Null(items[0].Frame);
        Assert.NotNull(items[0].Error);
        Assert.Equal(a, items[1].Bytes);
    }

    [Fact]
    public void Flush_reports_incomplete_adu()
    {
        var a = TcpFrame.Encode(7, 1, PduBuilder.ReadCoils(0, 8));
        var r = new TcpStreamReassembler();
        Assert.Empty(r.Push(a.AsSpan(0, 9), T0));
        var item = Assert.Single(r.Flush());
        Assert.Contains("incompleto", item.Error);
    }
}
