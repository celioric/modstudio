using System.IO.Ports;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Capture;

/// <summary>
/// Captura passiva de um barramento RS-485: só escuta a porta, nunca transmite.
/// Os frames saem por <see cref="TelegramCaptured"/> com sentido deduzido pelo
/// formato; o <see cref="Analysis.TelegramAnalyzer"/> refina pelo contexto.
/// </summary>
public sealed class RtuBusCapture : IAsyncDisposable
{
    private readonly Stream           _stream;
    private readonly SerialPort?      _port;
    private readonly ITelegramClock   _clock;
    private readonly RtuFrameSplitter _splitter;
    private readonly object           _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly string           _channel;
    private Task? _readTask, _pollTask;
    private long  _seq;

    /// <param name="stream">Fluxo de leitura (a porta serial ou um stream de teste).</param>
    /// <param name="silenceThreshold">Silêncio que fecha frame; padrão o maior entre t3,5 e 3 ms.</param>
    public RtuBusCapture(Stream stream, RtuTiming timing, string channel, ITelegramClock? clock = null,
                         TimeSpan? silenceThreshold = null, bool strictTiming = false)
        : this(stream, null, timing, channel, clock, silenceThreshold, strictTiming) { }

    private RtuBusCapture(Stream stream, SerialPort? port, RtuTiming timing, string channel, ITelegramClock? clock,
                          TimeSpan? silenceThreshold, bool strictTiming)
    {
        _stream  = stream;
        _port    = port;
        _clock   = clock ?? HighResolutionClock.Shared;
        _channel = channel;
        var thr = silenceThreshold ?? (timing.T35 > TimeSpan.FromMilliseconds(3) ? timing.T35 : TimeSpan.FromMilliseconds(3));
        _splitter = new RtuFrameSplitter(timing, thr) { StrictTiming = strictTiming };
    }

    /// <summary>Abre a porta só para leitura (o PC não transmite nada no barramento).</summary>
    public static RtuBusCapture OpenSerial(SerialSettings s, ITelegramClock? clock = null, TimeSpan? silenceThreshold = null)
    {
        var port = new SerialPort(s.PortName, s.BaudRate, s.Parity switch
        {
            SerialParity.Odd => Parity.Odd, SerialParity.Even => Parity.Even,
            SerialParity.Mark => Parity.Mark, SerialParity.Space => Parity.Space, _ => Parity.None,
        }, s.DataBits, s.StopBits switch
        {
            SerialStopBits.OnePointFive => StopBits.OnePointFive, SerialStopBits.Two => StopBits.Two, _ => StopBits.One,
        })
        { Handshake = Handshake.None, ReadBufferSize = 64 * 1024 };
        port.Open();
        return new RtuBusCapture(port.BaseStream, port, RtuTiming.From(s), s.PortName, clock, silenceThreshold, false);
    }

    public event Action<Telegram>? TelegramCaptured;
    public bool IsRunning => _readTask is { IsCompleted: false };
    public long BytesReceived { get; private set; }

    public void Start()
    {
        if (_readTask is not null) return;
        var ct = _cts.Token;
        _readTask = Task.Run(() => ReadLoopAsync(ct));
        _pollTask = Task.Run(() => PollLoopAsync(ct));
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var buf = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0) break;
                var now = _clock.UtcNow;
                BytesReceived += n;
                IReadOnlyList<RtuRawFrame> frames;
                lock (_lock) frames = _splitter.Push(buf.AsSpan(0, n), now);
                Publish(frames);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            IReadOnlyList<RtuRawFrame> rest;
            lock (_lock) rest = _splitter.Flush();
            Publish(rest);
        }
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
                Publish(frames);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Publish(IReadOnlyList<RtuRawFrame> frames)
    {
        foreach (var f in frames)
            TelegramCaptured?.Invoke(Telegram.FromRtu(f, TelegramSource.Captured, null, _channel, Interlocked.Increment(ref _seq)) with { Channel = _channel });
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        if (_port is not null) { try { _port.Close(); } catch { } }
        if (_readTask is not null) await _readTask.ConfigureAwait(false);
        if (_pollTask is not null) await _pollTask.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (_port is null) await _stream.DisposeAsync().ConfigureAwait(false);
        _port?.Dispose();
        _cts.Dispose();
    }
}
