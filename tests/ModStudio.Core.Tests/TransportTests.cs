using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Tcp;
using ModStudio.Core.Transport;
using ModStudio.Generator;

namespace ModStudio.Core.Tests;

public class TcpMasterTests
{
    /// <summary>Escravo TCP mínimo: responde com a função dada, opcionalmente com atraso ou TID errado.</summary>
    private static async Task<(TcpListener, Task)> StartSlave(Func<TcpFrame, byte[][]> respond)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var task = Task.Run(async () =>
        {
            using var c = await l.AcceptTcpClientAsync();
            var s = c.GetStream();
            var r = new TcpStreamReassembler();
            var buf = new byte[512];
            int n;
            while ((n = await s.ReadAsync(buf)) > 0)
                foreach (var it in r.Push(buf.AsSpan(0, n), DateTime.UtcNow))
                    foreach (var reply in respond(it.Frame!))
                        await s.WriteAsync(reply);
        });
        return (l, task);
    }

    [Fact]
    public async Task Read_registers_ok()
    {
        var gen = new FrameGenerator(1);
        var (l, _) = await StartSlave(f => [TcpFrame.Encode(f.TransactionId, f.UnitId, gen.ResponseFor(f.Pdu))]);
        await using var m = new TcpMaster();
        var seen = new List<Telegram>();
        m.TelegramObserved += seen.Add;
        await m.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port);

        var res = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 10));
        Assert.Equal(MasterStatus.Ok, res.Status);
        Assert.Equal(10, res.Decoded!.Registers!.Length);
        Assert.True(res.ResponseTime >= TimeSpan.Zero);
        Assert.Equal(2, seen.Count);
        Assert.Equal(TelegramSource.MasterTx, seen[0].Source);
        Assert.Equal(TelegramSource.MasterRx, seen[1].Source);
        l.Stop();
    }

    [Fact]
    public async Task Exception_response()
    {
        var (l, _) = await StartSlave(f => [TcpFrame.Encode(f.TransactionId, f.UnitId,
            PduBuilder.ExceptionResponse(f.Pdu.RawFunction, ExceptionCode.IllegalDataAddress))]);
        await using var m = new TcpMaster();
        await m.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port);
        var res = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 1));
        Assert.Equal(MasterStatus.Exception, res.Status);
        Assert.Equal(ExceptionCode.IllegalDataAddress, res.Decoded!.Exception);
        l.Stop();
    }

    [Fact]
    public async Task Timeout_then_late_reply_is_reported_and_skipped()
    {
        int call = 0;
        var gen = new FrameGenerator(1);
        // 1º pedido: sem resposta. 2º pedido: escravo manda a resposta atrasada do 1º e depois a certa.
        ushort firstTid = 0;
        var (l, _) = await StartSlave(f =>
        {
            if (++call == 1) { firstTid = f.TransactionId; return []; }
            return [TcpFrame.Encode(firstTid, f.UnitId, gen.ResponseFor(f.Pdu)), TcpFrame.Encode(f.TransactionId, f.UnitId, gen.ResponseFor(f.Pdu))];
        });
        await using var m = new TcpMaster { ResponseTimeout = TimeSpan.FromMilliseconds(150) };
        var seen = new List<Telegram>();
        m.TelegramObserved += seen.Add;
        await m.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port);

        Assert.Equal(MasterStatus.Timeout, (await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 2))).Status);
        var res = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 2));
        Assert.Equal(MasterStatus.Ok, res.Status);
        Assert.Contains(seen, t => t.FrameErrors.Any(e => e.Contains("Transaction ID")));
        l.Stop();
    }

    [Fact]
    public async Task Inconsistent_response_is_invalid()
    {
        var (l, _) = await StartSlave(f => [TcpFrame.Encode(f.TransactionId, f.UnitId,
            PduBuilder.ReadRegistersResponse(FunctionCode.ReadHoldingRegisters, [1]))]);
        await using var m = new TcpMaster();
        await m.ConnectAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port);
        var res = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 5));
        Assert.Equal(MasterStatus.InvalidResponse, res.Status);
        Assert.NotEmpty(res.Errors);
        l.Stop();
    }
}

/// <summary>Stream que simula a linha serial: o que o mestre escreve vai para um escravo falso.</summary>
internal sealed class FakeSerialLine(Func<byte[], IEnumerable<(byte[] Data, int DelayMs)>> slave) : Stream
{
    private readonly Channel<byte[]> _rx = Channel.CreateUnbounded<byte[]>();
    private byte[] _current = [];
    private int    _pos;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (_pos >= _current.Length)
        {
            try { _current = await _rx.Reader.ReadAsync(ct); }
            catch (ChannelClosedException) { return 0; }
            _pos = 0;
        }
        int n = Math.Min(buffer.Length, _current.Length - _pos);
        _current.AsSpan(_pos, n).CopyTo(buffer.Span);
        _pos += n;
        return n;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        var req = buffer.ToArray();
        var replies = slave(req).ToList();
        _ = Task.Run(async () =>
        {
            foreach (var (data, delay) in replies)
            {
                if (delay > 0) await Task.Delay(delay);
                await _rx.Writer.WriteAsync(data);
            }
        });
        await Task.CompletedTask;
    }

    protected override void Dispose(bool disposing) { _rx.Writer.TryComplete(); base.Dispose(disposing); }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public class RtuMasterTests
{
    private static readonly RtuTiming Timing = RtuTiming.From(SerialSettings.Parse("8N1", baudRate: 19200));

    private static IEnumerable<(byte[], int)> Respond(byte[] req, Func<RtuFrame, byte[]> f)
    {
        var frame = RtuFrame.Parse(req);
        var resp = f(frame);
        // Entrega em dois blocos, como a serial do PC faz.
        int half = resp.Length / 2;
        yield return (resp[..half], 5);
        yield return (resp[half..], 1);
    }

    [Fact]
    public async Task Read_registers_ok_with_split_chunks()
    {
        var gen = new FrameGenerator(2);
        await using var m = new RtuMaster(new FakeSerialLine(req => Respond(req, f => RtuFrame.Encode(f.Address, gen.ResponseFor(f.Pdu)))), Timing);
        var res = await m.ExecuteAsync(5, PduBuilder.ReadHoldingRegisters(100, 20));
        Assert.Equal(MasterStatus.Ok, res.Status);
        Assert.Equal(20, res.Decoded!.Registers!.Length);
        Assert.Equal((byte)5, res.Response!.UnitId);
    }

    [Fact]
    public async Task Crc_error_is_classified()
    {
        var gen = new FrameGenerator(2);
        await using var m = new RtuMaster(new FakeSerialLine(req => Respond(req, f =>
        {
            var r = RtuFrame.Encode(f.Address, gen.ResponseFor(f.Pdu));
            r[^1] ^= 0xFF;
            return r;
        })), Timing);
        var res = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 4));
        Assert.Equal(MasterStatus.CrcError, res.Status);
    }

    [Fact]
    public async Task Timeout_when_slave_is_silent()
    {
        await using var m = new RtuMaster(new FakeSerialLine(_ => []), Timing) { ResponseTimeout = TimeSpan.FromMilliseconds(100) };
        var res = await m.ExecuteAsync(1, PduBuilder.ReadCoils(0, 8));
        Assert.Equal(MasterStatus.Timeout, res.Status);
    }

    [Fact]
    public async Task Broadcast_does_not_wait_for_reply()
    {
        await using var m = new RtuMaster(new FakeSerialLine(_ => []), Timing) { TurnaroundDelay = TimeSpan.FromMilliseconds(10) };
        var res = await m.ExecuteAsync(0, PduBuilder.WriteSingleRegister(1, 1));
        Assert.Equal(MasterStatus.Broadcast, res.Status);
        Assert.True(res.IsSuccess);
    }

    [Fact]
    public async Task Echo_is_ignored_when_enabled()
    {
        var gen = new FrameGenerator(2);
        await using var m = new RtuMaster(new FakeSerialLine(req =>
        {
            var f = RtuFrame.Parse(req);
            return [(req, 0), (RtuFrame.Encode(f.Address, gen.ResponseFor(f.Pdu)), 5)];
        }), Timing) { IgnoreEcho = true };
        var res = await m.ExecuteAsync(3, PduBuilder.ReadInputRegisters(0, 3));
        Assert.Equal(MasterStatus.Ok, res.Status);
        Assert.Equal(PduDirection.Response, res.Decoded!.Direction);
    }

    [Fact]
    public async Task Exception_from_slave()
    {
        await using var m = new RtuMaster(new FakeSerialLine(req => Respond(req, f =>
            RtuFrame.Encode(f.Address, PduBuilder.ExceptionResponse(f.Pdu.RawFunction, ExceptionCode.IllegalFunction)))), Timing);
        var res = await m.ExecuteAsync(1, PduBuilder.ReportServerId());
        Assert.True(res.Status == MasterStatus.Exception, $"{res.Status}: {string.Join("; ", res.Errors)} {res.Response}");
    }
}
