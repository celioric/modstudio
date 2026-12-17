using System.Net;
using System.Net.Sockets;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Tcp;

namespace ModStudio.Core.Slave;

/// <summary>Conexão aberta no escravo TCP.</summary>
public sealed class SlaveConnection
{
    public required string   Endpoint    { get; init; }
    public required DateTime ConnectedAt { get; init; }
    public long Requests;
    internal TcpClient Tcp = null!;
}

/// <summary>
/// Escravo (servidor) Modbus TCP, base no <c>ModbusTcpSlave</c> do simulador do GRTD2000:
/// limite de conexões simultâneas, responde a qualquer Unit ID (ou só aos configurados)
/// e publica cada telegrama recebido e enviado para o analisador.
/// </summary>
public sealed class TcpSlave : IAsyncDisposable
{
    private readonly List<SlaveConnection> _clients = [];
    private readonly ITelegramClock _clock;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private long _seq;

    public TcpSlave(SlaveProcessor processor, ITelegramClock? clock = null)
    {
        Processor = processor;
        _clock = clock ?? HighResolutionClock.Shared;
    }

    public SlaveProcessor Processor { get; }
    public int  MaxConnections { get; set; } = 10;
    /// <summary>Unit IDs atendidos. Vazio = todos (comportamento comum de equipamentos TCP).</summary>
    public HashSet<byte> UnitIds { get; } = [];
    public bool IsRunning => _listener is not null;
    public IPEndPoint? LocalEndpoint => _listener?.LocalEndpoint as IPEndPoint;

    public event Action<Telegram>?  TelegramObserved;
    public event Action?            ConnectionsChanged;
    public event Action<string>?    Log;

    public SlaveConnection[] Connections { get { lock (_clients) return _clients.ToArray(); } }

    public void Start(IPAddress address, int port = 502)
    {
        if (_listener is not null) return;
        var l = new TcpListener(address, port);
        l.Start();
        _listener = l;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(l, ct));
        Log?.Invoke($"Slave (Data Server) TCP escutando em {l.LocalEndpoint}");
    }

    public void Stop()
    {
        if (_listener is null) return;
        _cts?.Cancel();
        try { _listener.Stop(); } catch (SocketException) { }
        _listener = null;
        SlaveConnection[] all;
        lock (_clients) { all = _clients.ToArray(); _clients.Clear(); }
        foreach (var c in all) c.Tcp.Dispose();
        ConnectionsChanged?.Invoke();
        Log?.Invoke("Slave (Data Server) TCP parado");
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _cts?.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }

            string ep = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
            SlaveConnection? conn = null;
            lock (_clients)
                if (_clients.Count < MaxConnections)
                    _clients.Add(conn = new SlaveConnection { Endpoint = ep, ConnectedAt = DateTime.Now, Tcp = tcp });

            if (conn is null)
            {
                Log?.Invoke($"Conexão de {ep} recusada: limite de {MaxConnections}");
                tcp.Dispose();
                continue;
            }
            tcp.NoDelay = true;
            Log?.Invoke($"Conectado: {ep}");
            ConnectionsChanged?.Invoke();
            _ = Task.Run(() => ServeAsync(conn, ct));
        }
    }

    private async Task ServeAsync(SlaveConnection conn, CancellationToken ct)
    {
        var tcp = conn.Tcp;
        string channel = $"{conn.Endpoint} ↔ {tcp.Client.LocalEndPoint}";
        var reassembler = new TcpStreamReassembler();
        var buf = new byte[1024];
        try
        {
            var stream = tcp.GetStream();
            while (!ct.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0) break;
                foreach (var item in reassembler.Push(buf.AsSpan(0, n), _clock.UtcNow))
                {
                    var rx = Telegram.FromTcp(item, TelegramSource.SlaveRx, PduDirection.Request,
                                              $"{conn.Endpoint} → {tcp.Client.LocalEndPoint}", Interlocked.Increment(ref _seq)) with { Channel = channel };
                    TelegramObserved?.Invoke(rx);
                    if (item.Frame is not { } frame) continue;
                    if (UnitIds.Count > 0 && !UnitIds.Contains(frame.UnitId)) continue;   // não é comigo

                    Interlocked.Increment(ref conn.Requests);
                    var rsp = Processor.Process(frame.Pdu);
                    if (rsp is null) continue;
                    if (Processor.Behavior.ResponseDelay > TimeSpan.Zero) await Task.Delay(Processor.Behavior.ResponseDelay, ct).ConfigureAwait(false);

                    var raw = TcpFrame.Encode(frame.TransactionId, frame.UnitId, rsp);
                    var ts = _clock.UtcNow;
                    await stream.WriteAsync(raw, ct).ConfigureAwait(false);
                    TelegramObserved?.Invoke(Telegram.FromTcpBytes(raw, ts, TelegramSource.SlaveTx, PduDirection.Response,
                        $"{tcp.Client.LocalEndPoint} → {conn.Endpoint}", Interlocked.Increment(ref _seq)) with { Channel = channel });
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            bool removed;
            lock (_clients) removed = _clients.Remove(conn);
            tcp.Dispose();
            if (removed)
            {
                Log?.Invoke($"Desconectado: {conn.Endpoint}");
                ConnectionsChanged?.Invoke();
            }
        }
    }
}
