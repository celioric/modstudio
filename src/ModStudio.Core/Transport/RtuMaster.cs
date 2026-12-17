using System.IO.Ports;
using System.Threading.Channels;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Transport;

/// <summary>
/// Mestre Modbus RTU sobre qualquer <see cref="Stream"/> (a porta serial em produção,
/// um stream de memória nos testes). Uma tarefa lê a porta o tempo todo e carimba
/// cada bloco ao chegar, então bytes fora de hora (ruído, outro mestre no barramento,
/// resposta atrasada) também viram telegramas para o analisador.
/// </summary>
public sealed class RtuMaster : IModbusMaster
{
    private readonly Stream           _stream;
    private readonly SerialPort?      _port;
    private readonly ITelegramClock   _clock;
    private readonly RtuFrameSplitter _splitter;
    private readonly Channel<RtuRawFrame> _frames = Channel.CreateUnbounded<RtuRawFrame>(new() { SingleReader = true, SingleWriter = true });
    private readonly SemaphoreSlim    _lock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task             _reader;
    private readonly string           _endpoint;
    private readonly object           _splitLock = new();
    private readonly RtsControl       _rts;
    private readonly RtuLinkOptions   _options;
    private DateTime _lastActivity = DateTime.MinValue;
    private long     _seq;

    /// <param name="silenceThreshold">Silêncio que fecha um frame. Padrão: o maior entre t3,5 e
    /// 5 ms, porque a serial do Windows entrega bytes em blocos.</param>
    public RtuMaster(Stream stream, RtuTiming timing, string endpoint = "RTU", ITelegramClock? clock = null,
                     TimeSpan? silenceThreshold = null, RtuLinkOptions? options = null)
        : this(stream, null, timing, endpoint, clock, silenceThreshold, options) { }

    private RtuMaster(Stream stream, SerialPort? port, RtuTiming timing, string endpoint, ITelegramClock? clock, TimeSpan? silenceThreshold,
                      RtuLinkOptions? options)
    {
        _options  = options ?? RtuLinkOptions.Default;
        silenceThreshold ??= _options.Silence;
        _stream   = stream;
        _port     = port;
        _clock    = clock ?? HighResolutionClock.Shared;
        _endpoint = endpoint;
        Timing    = timing;
        _splitter = new RtuFrameSplitter(timing, silenceThreshold ?? RtuLinkOptions.AutoMasterSilence(timing)) { IncompleteFrameGrace = _options.UsbTolerance };
        _rts      = new RtsControl(port, _options, timing);
        _reader   = Task.Run(ReadLoopAsync);
    }

    /// <summary>Abre a porta serial com os parâmetros dados.</summary>
    public static RtuMaster OpenSerial(SerialSettings settings, ITelegramClock? clock = null, TimeSpan? silenceThreshold = null,
                                       RtuLinkOptions? options = null)
    {
        var port = new SerialPort(settings.PortName, settings.BaudRate, ToPortParity(settings.Parity), settings.DataBits, ToPortStopBits(settings.StopBits))
        {
            Handshake = Handshake.None,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 1000,
        };
        port.Open();
        return new RtuMaster(port.BaseStream, port, RtuTiming.From(settings), settings.ToString(), clock, silenceThreshold, options);
    }

    public event Action<Telegram>? TelegramObserved;
    public RtuTiming Timing          { get; }
    public TimeSpan  ResponseTimeout { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>Espera depois de um broadcast antes do próximo pedido (turnaround delay).</summary>
    public TimeSpan  TurnaroundDelay { get; set; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Descarta o eco do próprio pedido (conversores RS-485 a 2 fios sem supressão de eco).</summary>
    public bool      IgnoreEcho      { get; set; }

    public async Task<MasterResult> ExecuteAsync(byte unitId, ModbusPdu request, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Sobras de antes (ruído, resposta atrasada) não podem ser confundidas com a resposta.
            while (_frames.Reader.TryRead(out var stale)) Publish(stale, TelegramSource.MasterRx, null, "Frame recebido fora de uma transação.");

            // Respeita o silêncio de 3,5 caracteres (ou o atraso entre pedidos configurado) antes de transmitir.
            var gap = _options.InterRequestDelay > Timing.T35 ? _options.InterRequestDelay : Timing.T35;
            var since = _clock.UtcNow - _lastActivity;
            if (since < gap) await Task.Delay(gap - since, ct).ConfigureAwait(false);

            byte[] frame = RtuFrame.Encode(unitId, request);
            DateTime start = _clock.UtcNow;
            await _rts.WriteAsync(_stream, frame, ct).ConfigureAwait(false);
            DateTime sentAt = _clock.UtcNow;
            _lastActivity = sentAt;

            var reqTg = Telegram.FromRtuBytes(frame, start, TelegramSource.MasterTx, PduDirection.Request, _endpoint, Interlocked.Increment(ref _seq), sentAt);
            TelegramObserved?.Invoke(reqTg);

            if (unitId == RtuFrame.BroadcastAddress)
            {
                await Task.Delay(TurnaroundDelay, ct).ConfigureAwait(false);
                return new MasterResult { Status = MasterStatus.Broadcast, Request = reqTg };
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ResponseTimeout);
            try
            {
                bool echoPending = IgnoreEcho;
                while (true)
                {
                    var raw = await _frames.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                    if (echoPending && raw.Bytes.AsSpan().SequenceEqual(frame))
                    {
                        echoPending = false;
                        continue;
                    }
                    var tg = Publish(raw, TelegramSource.MasterRx, PduDirection.Response);
                    if (tg.UnitId != unitId && tg.CrcValid == true) continue;   // outro escravo/mestre no barramento
                    return MasterResultBuilder.FromResponse(reqTg, tg, request, sentAt);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Bytes parciais que não fecharam frame: entrega o que houver para o analisador.
                lock (_splitLock)
                    foreach (var f in _splitter.Flush()) Publish(f, TelegramSource.MasterRx, PduDirection.Response, "Resposta incompleta no timeout.");
                return new MasterResult { Status = MasterStatus.Timeout, Request = reqTg, Errors = [$"Sem resposta em {ResponseTimeout.TotalMilliseconds:0} ms."] };
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private Telegram Publish(RtuRawFrame f, TelegramSource source, PduDirection? dir, string? extraError = null)
    {
        var tg = Telegram.FromRtu(f, source, dir, _endpoint, Interlocked.Increment(ref _seq));
        if (extraError is not null)
            tg = new Telegram
            {
                Sequence = tg.Sequence, Timestamp = tg.Timestamp, EndTimestamp = tg.EndTimestamp, Transport = tg.Transport,
                Source = tg.Source, Raw = tg.Raw, Direction = tg.Direction, UnitId = tg.UnitId, Pdu = tg.Pdu,
                CrcValid = tg.CrcValid, Endpoint = tg.Endpoint, GapBefore = tg.GapBefore, FrameErrors = [.. tg.FrameErrors, extraError],
            };
        TelegramObserved?.Invoke(tg);
        return tg;
    }

    private async Task ReadLoopAsync()
    {
        var buf = new byte[512];
        var ct = _cts.Token;
        // Timer que fecha frames pelo silêncio quando não chegam mais bytes.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(1));
        var pollTask = Task.Run(async () =>
        {
            try
            {
                while (await poll.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    IReadOnlyList<RtuRawFrame> done;
                    lock (_splitLock) done = _splitter.PendingBytes > 0 ? _splitter.Poll(_clock.UtcNow) : [];
                    foreach (var f in done) _frames.Writer.TryWrite(f);
                }
            }
            catch (OperationCanceledException) { }
        });

        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0) break;
                var now = _clock.UtcNow;
                _lastActivity = now;
                IReadOnlyList<RtuRawFrame> done;
                lock (_splitLock) done = _splitter.Push(buf.AsSpan(0, n), now);
                foreach (var f in done) _frames.Writer.TryWrite(f);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            _cts.Cancel();
            try { await pollTask.ConfigureAwait(false); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_port is not null) { try { _port.Close(); } catch { } }
        else await _stream.DisposeAsync().ConfigureAwait(false);
        try { await _reader.ConfigureAwait(false); } catch { }
        _port?.Dispose();
        _cts.Dispose();
        _lock.Dispose();
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static Parity ToPortParity(SerialParity p) => p switch
    {
        SerialParity.Odd => Parity.Odd, SerialParity.Even => Parity.Even,
        SerialParity.Mark => Parity.Mark, SerialParity.Space => Parity.Space, _ => Parity.None,
    };

    private static StopBits ToPortStopBits(SerialStopBits s) => s switch
    {
        SerialStopBits.OnePointFive => StopBits.OnePointFive, SerialStopBits.Two => StopBits.Two, _ => StopBits.One,
    };
}
