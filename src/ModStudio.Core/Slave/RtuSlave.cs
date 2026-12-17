using System.IO.Ports;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Slave;

/// <summary>
/// Escravo Modbus RTU sobre uma porta serial (ou qualquer <see cref="Stream"/>).
/// Responde só aos endereços configurados; broadcast (0) executa a escrita sem
/// responder. Frames com CRC errado são ignorados, como manda a norma, mas aparecem
/// no analisador.
/// </summary>
public sealed class RtuSlave : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly SerialPort? _port;
    private readonly ITelegramClock _clock;
    private readonly RtuFrameSplitter _splitter;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly string _channel;
    private Task? _read, _poll;
    private long _seq;
    private readonly RtsControl _rts;

    public RtuSlave(Stream stream, RtuTiming timing, SlaveProcessor processor, string channel = "RTU",
                    ITelegramClock? clock = null, TimeSpan? silenceThreshold = null, RtuLinkOptions? options = null)
        : this(stream, null, timing, processor, channel, clock, silenceThreshold, options) { }

    private RtuSlave(Stream stream, SerialPort? port, RtuTiming timing, SlaveProcessor processor, string channel,
                     ITelegramClock? clock, TimeSpan? silenceThreshold, RtuLinkOptions? options)
    {
        options ??= RtuLinkOptions.Default;
        silenceThreshold ??= options.Silence;
        _stream = stream;
        _port = port;
        _clock = clock ?? HighResolutionClock.Shared;
        _channel = channel;
        Processor = processor;
        Timing = timing;
        _splitter = new RtuFrameSplitter(timing, silenceThreshold ?? RtuLinkOptions.AutoSlaveSilence(timing)) { IncompleteFrameGrace = options.UsbTolerance };
        _rts = new RtsControl(port, options, timing);
    }

    public static RtuSlave OpenSerial(SerialSettings s, SlaveProcessor processor, ITelegramClock? clock = null, RtuLinkOptions? options = null)
    {
        var port = new SerialPort(s.PortName, s.BaudRate, s.Parity switch
        {
            SerialParity.Odd => Parity.Odd, SerialParity.Even => Parity.Even,
            SerialParity.Mark => Parity.Mark, SerialParity.Space => Parity.Space, _ => Parity.None,
        }, s.DataBits, s.StopBits switch
        {
            SerialStopBits.OnePointFive => StopBits.OnePointFive, SerialStopBits.Two => StopBits.Two, _ => StopBits.One,
        }) { Handshake = Handshake.None };
        port.Open();
        return new RtuSlave(port.BaseStream, port, RtuTiming.From(s), processor, s.PortName, clock, null, options);
    }

    public SlaveProcessor Processor { get; }
    public RtuTiming Timing { get; }
    /// <summary>Endereços atendidos (1–247). Padrão: 1.</summary>
    public HashSet<byte> UnitIds { get; } = [1];
    public bool IsRunning => _read is { IsCompleted: false };

    public event Action<Telegram>? TelegramObserved;

    public void Start()
    {
        if (_read is not null) return;
        var ct = _cts.Token;
        _read = Task.Run(() => ReadLoopAsync(ct));
        _poll = Task.Run(() => PollLoopAsync(ct));
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var buf = new byte[1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0) break;
                IReadOnlyList<RtuRawFrame> frames;
                lock (_lock) frames = _splitter.Push(buf.AsSpan(0, n), _clock.UtcNow);
                foreach (var f in frames) await HandleAsync(f, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                IReadOnlyList<RtuRawFrame> frames;
                lock (_lock) frames = _splitter.PendingBytes > 0 ? _splitter.Poll(_clock.UtcNow) : [];
                foreach (var f in frames) await HandleAsync(f, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandleAsync(RtuRawFrame f, CancellationToken ct)
    {
        var rx = Telegram.FromRtu(f, TelegramSource.SlaveRx, PduDirection.Request, _channel, Interlocked.Increment(ref _seq)) with { Channel = _channel };
        TelegramObserved?.Invoke(rx);
        if (f.Frame is not { CrcValid: true } frame) return;

        bool broadcast = frame.Address == RtuFrame.BroadcastAddress;
        if (!broadcast && !UnitIds.Contains(frame.Address)) return;

        var rsp = Processor.Process(frame.Pdu);
        if (rsp is null || broadcast) return;

        var delay = Processor.Behavior.ResponseDelay > Timing.T35 ? Processor.Behavior.ResponseDelay : Timing.T35;
        await Task.Delay(delay, ct).ConfigureAwait(false);

        var raw = RtuFrame.Encode(frame.Address, rsp);
        if (Processor.Behavior.CorruptCrcRate > 0 && Random.Shared.NextDouble() < Processor.Behavior.CorruptCrcRate)
            raw[^1] ^= 0xA5;   // resposta com CRC errado, de propósito
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var start = _clock.UtcNow;
            await _rts.WriteAsync(_stream, raw, ct).ConfigureAwait(false);
            TelegramObserved?.Invoke(Telegram.FromRtuBytes(raw, start, TelegramSource.SlaveTx, PduDirection.Response, _channel,
                Interlocked.Increment(ref _seq), _clock.UtcNow) with { Channel = _channel });
        }
        finally { _writeLock.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_port is not null) { try { _port.Close(); } catch (IOException) { } }
        else await _stream.DisposeAsync().ConfigureAwait(false);
        try { if (_read is not null) await _read.ConfigureAwait(false); } catch (OperationCanceledException) { }
        try { if (_poll is not null) await _poll.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _port?.Dispose();
        _writeLock.Dispose();
        _cts.Dispose();
    }
}
