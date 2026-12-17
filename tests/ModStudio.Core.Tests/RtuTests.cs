using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Tests;

public class RtuFrameTests
{
    [Fact]
    public void Encode_appends_crc_low_byte_first()
    {
        var raw = RtuFrame.Encode(0x11, PduBuilder.ReadHoldingRegisters(0x6B, 3));
        Assert.Equal("11 03 00 6B 00 03 76 87", Hex.Format(raw));
    }

    [Fact]
    public void Parse_exposes_fields_and_crc_state()
    {
        var f = RtuFrame.Parse(Hex.Parse("11 03 00 6B 00 03 76 87"));
        Assert.Equal(0x11, f.Address);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, f.Pdu.Function);
        Assert.True(f.CrcValid);

        var bad = RtuFrame.Parse(Hex.Parse("11 03 00 6B 00 03 76 88"));
        Assert.False(bad.CrcValid);
        Assert.Equal(0x8876, bad.ReceivedCrc);
        Assert.Equal(0x8776, bad.ComputedCrc);
    }

    [Fact]
    public void Too_short_frame_is_rejected()
    {
        Assert.False(RtuFrame.TryParse([1, 3, 0], out _));
        Assert.Throws<FormatException>(() => RtuFrame.Parse([1, 3, 0]));
    }
}

public class RtuTimingTests
{
    [Fact]
    public void T35_at_9600_11bits()
    {
        var t = RtuTiming.From(9600, 11);
        Assert.Equal(1145.833, t.CharacterTimeMicros, 3);
        Assert.Equal(4.0104, t.T35.TotalMilliseconds, 3);
        Assert.Equal(1.7188, t.T15.TotalMilliseconds, 3);
    }

    [Fact]
    public void Fixed_values_above_19200()
    {
        var t = RtuTiming.From(SerialSettings.Parse("8N1", baudRate: 115200));
        Assert.Equal(1.75, t.T35.TotalMilliseconds, 6);
        Assert.Equal(0.75, t.T15.TotalMilliseconds, 6);
    }

    [Theory]
    [InlineData("8N1", 10)]
    [InlineData("8E1", 11)]
    [InlineData("8N2", 11)]
    [InlineData("7E1", 10)]
    [InlineData("8o1", 11)]
    public void Serial_format_bits(string fmt, double bits)
    {
        var s = SerialSettings.Parse(fmt);
        Assert.Equal(bits, s.BitsPerCharacter);
        Assert.Equal(fmt.ToUpperInvariant(), s.Format);
    }

    [Theory]
    [InlineData("8X1")]
    [InlineData("9N1")]
    [InlineData("8N3")]
    [InlineData("N81")]
    public void Serial_format_rejects_garbage(string fmt) => Assert.Throws<FormatException>(() => SerialSettings.Parse(fmt));
}

public class RtuFrameSplitterTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly RtuTiming Timing9600 = RtuTiming.From(9600, 10);

    private static byte[] Req => RtuFrame.Encode(1, PduBuilder.ReadHoldingRegisters(0, 2));
    private static byte[] Rsp => RtuFrame.Encode(1, PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [10, 20]));

    [Fact]
    public void Splits_back_to_back_frames_in_one_chunk_by_length()
    {
        var s = new RtuFrameSplitter(Timing9600);
        var frames = s.Push([.. Req, .. Rsp], T0);
        Assert.Equal(2, frames.Count);
        Assert.Equal(Req, frames[0].Bytes);
        Assert.Equal(Rsp, frames[1].Bytes);
        Assert.All(frames, f => Assert.Equal(FrameBoundary.Length, f.Boundary));
        Assert.Equal(PduDirection.Request, frames[0].DirectionHint);
        Assert.Equal(PduDirection.Response, frames[1].DirectionHint);
        Assert.Equal(0, s.PendingBytes);
    }

    [Fact]
    public void Frame_arriving_byte_by_byte_closes_on_last_byte()
    {
        var s = new RtuFrameSplitter(Timing9600);
        var all = new List<RtuRawFrame>();
        var t = T0;
        foreach (var b in Req)
        {
            all.AddRange(s.Push([b], t));
            t += Timing9600.CharacterTime;
        }
        Assert.Single(all);
        Assert.Equal(Req, all[0].Bytes);
        Assert.Equal(T0, all[0].Start);
    }

    [Fact]
    public void Bad_crc_frame_is_closed_by_silence_with_error()
    {
        var bad = (byte[])Req.Clone();
        bad[3] ^= 0x40;
        var s = new RtuFrameSplitter(Timing9600);
        Assert.Empty(s.Push(bad, T0));
        Assert.Empty(s.Poll(T0 + TimeSpan.FromMilliseconds(1)));
        var frames = s.Poll(T0 + TimeSpan.FromMilliseconds(10));
        var f = Assert.Single(frames);
        Assert.Equal(bad, f.Bytes);
        Assert.False(f.CrcValid);
        Assert.Equal(FrameBoundary.Silence, f.Boundary);
        Assert.Contains(f.Errors, e => e.Contains("CRC"));
    }

    [Fact]
    public void Silence_between_chunks_separates_noise_from_frame()
    {
        var s = new RtuFrameSplitter(Timing9600);
        var output = new List<RtuRawFrame>();
        output.AddRange(s.Push([0xFF, 0x00], T0));
        output.AddRange(s.Push(Req, T0 + TimeSpan.FromMilliseconds(50)));
        Assert.Equal(2, output.Count);
        Assert.Equal(new byte[] { 0xFF, 0x00 }, output[0].Bytes);
        Assert.Contains(output[0].Errors, e => e.Contains("Fragmento"));
        Assert.Equal(Req, output[1].Bytes);
        Assert.True(output[1].GapBefore > TimeSpan.FromMilliseconds(40));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void First_bytes_arriving_alone_through_usb_latency_do_not_split_the_response(int head)
    {
        // Conversor USB (FTDI, latency timer 16 ms) entrega o começo sozinho e o resto depois.
        var s = new RtuFrameSplitter(Timing9600, TimeSpan.FromMilliseconds(5));
        var output = new List<RtuRawFrame>();
        output.AddRange(s.Push(Rsp.AsSpan(0, head), T0));
        output.AddRange(s.Poll(T0 + TimeSpan.FromMilliseconds(16)));
        output.AddRange(s.Push(Rsp.AsSpan(head), T0 + TimeSpan.FromMilliseconds(17)));
        var f = Assert.Single(output);
        Assert.Equal(Rsp, f.Bytes);
        Assert.True(f.CrcValid);
    }

    [Fact]
    public void Unknown_function_frame_found_by_crc_scan_on_silence()
    {
        var odd = RtuFrame.Encode(7, PduBuilder.Raw(0x41, 0x01, 0x02, 0x03));
        var s = new RtuFrameSplitter(Timing9600);
        Assert.Empty(s.Push(odd, T0));
        var f = Assert.Single(s.Flush());
        Assert.Equal(odd, f.Bytes);
        Assert.True(f.CrcValid);
        Assert.Empty(f.Errors);
    }

    [Fact]
    public void Strict_timing_reports_gap_inside_frame_and_short_interframe()
    {
        var timing = RtuTiming.From(9600, 10);
        var s = new RtuFrameSplitter(timing) { StrictTiming = true };
        var req = Req;
        // Metade do frame, pausa de 2 ms (> t1.5 = 1.56 ms e < t3.5), resto.
        var t = T0 + timing.CharacterTime * 3;
        Assert.Empty(s.Push(req[..4], t));
        var frames = s.Push(req[4..], t + TimeSpan.FromMilliseconds(2) + timing.CharacterTime * 4);
        var f = Assert.Single(frames);
        Assert.Contains(f.Errors, e => e.Contains("dentro do frame"));

        // Resposta colada (sem o silêncio de 3,5 caracteres).
        var rsp = Rsp;
        var frames2 = s.Push(rsp, f.End + timing.CharacterTime * rsp.Length);
        var f2 = Assert.Single(frames2);
        Assert.Contains(f2.Errors, e => e.Contains("entre frames"));
    }

    [Fact]
    public void Exception_response_followed_by_request_in_same_chunk()
    {
        var ex = RtuFrame.Encode(1, PduBuilder.ExceptionResponse(FunctionCode.ReadHoldingRegisters, ExceptionCode.IllegalDataAddress));
        var s = new RtuFrameSplitter(Timing9600);
        var frames = s.Push([.. ex, .. Req], T0);
        Assert.Equal(2, frames.Count);
        Assert.Equal(ex, frames[0].Bytes);
        Assert.Equal(PduDirection.Response, frames[0].DirectionHint);
    }

    [Fact]
    public void Incomplete_frame_waits_grace_period_for_late_bytes()
    {
        // Conversor USB entrega o resto do frame 15 ms depois: passa do t3.5 mas está na tolerância.
        var s = new RtuFrameSplitter(Timing9600);
        var req = Req;
        Assert.Empty(s.Push(req[..3], T0));
        Assert.Empty(s.Poll(T0 + TimeSpan.FromMilliseconds(10)));
        var f = Assert.Single(s.Push(req[3..], T0 + TimeSpan.FromMilliseconds(15)));
        Assert.Equal(req, f.Bytes);
        Assert.Empty(f.Errors);
    }

    [Fact]
    public void Incomplete_frame_is_closed_after_grace()
    {
        var s = new RtuFrameSplitter(Timing9600);
        Assert.Empty(s.Push(Req[..3], T0));
        var f = Assert.Single(s.Poll(T0 + Timing9600.T35 + TimeSpan.FromMilliseconds(21)));
        Assert.Equal(3, f.Bytes.Length);
    }

    [Fact]
    public void Truncated_frame_glued_to_next_frame_is_separated()
    {
        var s = new RtuFrameSplitter(Timing9600);
        var output = new List<RtuRawFrame>();
        var truncated = Rsp[..5];
        output.AddRange(s.Push([.. truncated, .. Req], T0));
        output.AddRange(s.Flush());
        Assert.Equal(2, output.Count);
        Assert.Equal(truncated, output[0].Bytes);
        Assert.NotEmpty(output[0].Errors);
        Assert.Equal(Req, output[1].Bytes);
        Assert.Empty(output[1].Errors);
    }

    [Fact]
    public void Timestamps_never_go_backwards()
    {
        var s = new RtuFrameSplitter(Timing9600);
        var a = s.Push(Req, T0);
        var b = s.Push(Rsp, T0);   // mesmo horário de chegada: relógio do PC grosseiro
        Assert.True(b[0].Start > a[0].End);
    }
}
