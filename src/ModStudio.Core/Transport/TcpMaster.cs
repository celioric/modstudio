using System.Net.Sockets;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;
using ModStudio.Core.Tcp;

namespace ModStudio.Core.Transport;

/// <summary>
/// Mestre Modbus TCP. Diferente do FluentModbus usado no GRTD2000, expõe cada
/// telegrama cru com horário (<see cref="IModbusMaster.TelegramObserved"/>) e não
/// descarta respostas atrasadas ou com Transaction ID errado: elas aparecem no
/// analisador com o erro indicado.
/// </summary>
public sealed class TcpMaster : IModbusMaster
{
    private readonly ITelegramClock       _clock;
    private readonly SemaphoreSlim        _lock = new(1, 1);
    private readonly TcpStreamReassembler _reassembler = new();
    private readonly Queue<TcpStreamItem> _pending = new();
    private readonly byte[]               _readBuf = new byte[1024];
    private TcpClient?     _client;
    private NetworkStream? _stream;
    private ushort         _nextTid;
    private long           _seq;
    private string         _endpoint = "";

    public TcpMaster(ITelegramClock? clock = null) => _clock = clock ?? HighResolutionClock.Shared;

    public event Action<Telegram>? TelegramObserved;
    public TimeSpan ResponseTimeout { get; set; } = TimeSpan.FromSeconds(1);
    public bool IsConnected => _client?.Connected == true;

    public async Task ConnectAsync(string host, int port = 502, CancellationToken ct = default)
    {
        await DisconnectAsync().ConfigureAwait(false);
        var c = new TcpClient { NoDelay = true };
        await c.ConnectAsync(host, port, ct).ConfigureAwait(false);
        _client = c;
        _stream = c.GetStream();
        _endpoint = $"{c.Client.LocalEndPoint} → {c.Client.RemoteEndPoint}";
    }

    public Task DisconnectAsync()
    {
        _stream?.Dispose(); _client?.Dispose();
        _stream = null; _client = null;
        _pending.Clear();
        _reassembler.Flush();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _lock.Dispose();
    }

    public async Task<MasterResult> ExecuteAsync(byte unitId, ModbusPdu request, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("Master (Data Client) TCP não conectado.");
            ushort tid = ++_nextTid;
            byte[] frame = TcpFrame.Encode(tid, unitId, request);

            DateTime sentAt = _clock.UtcNow;
            try
            {
                await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // A conexão já tinha caído: o pedido nem saiu. Não é exceção para quem chama,
                // é um resultado (o device passa a "falha" ao ver IsConnected = false).
                var lost = Telegram.FromTcpBytes(frame, sentAt, TelegramSource.MasterTx, PduDirection.Request, _endpoint, ++_seq);
                return await ConnectionLostAsync(lost, e).ConfigureAwait(false);
            }
            sentAt = _clock.UtcNow;
            var reqTg = Telegram.FromTcpBytes(frame, sentAt, TelegramSource.MasterTx, PduDirection.Request, _endpoint, ++_seq);
            TelegramObserved?.Invoke(reqTg);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ResponseTimeout);
            try
            {
                while (true)
                {
                    var item = await NextItemAsync(stream, timeout.Token).ConfigureAwait(false);
                    if (item is null)
                    {
                        await DisconnectAsync().ConfigureAwait(false);
                        return new MasterResult { Status = MasterStatus.InvalidResponse, Request = reqTg, Errors = ["Conexão fechada pelo Slave (Data Server)."] };
                    }

                    var tg = Telegram.FromTcp(item, TelegramSource.MasterRx, PduDirection.Response, _endpoint, ++_seq);
                    if (item.Frame is not null && item.Frame.TransactionId != tid)
                    {
                        // Resposta atrasada de um pedido que já deu timeout: mostra e continua esperando.
                        tg = WithError(tg, $"Transaction ID {item.Frame.TransactionId} inesperado (aguardando {tid}).");
                        TelegramObserved?.Invoke(tg);
                        continue;
                    }
                    TelegramObserved?.Invoke(tg);
                    if (item.Frame is null) continue;   // lixo no fluxo: continua esperando a resposta
                    return MasterResultBuilder.FromResponse(reqTg, tg, request, sentAt);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new MasterResult { Status = MasterStatus.Timeout, Request = reqTg, Errors = [$"Sem resposta em {ResponseTimeout.TotalMilliseconds:0} ms."] };
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // RST do escravo (ex.: limite de conexões, Unit ID recusado): no Windows a leitura
                // lança "conexão forçadamente cancelada" em vez de devolver 0 bytes.
                return await ConnectionLostAsync(reqTg, e).ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<MasterResult> ConnectionLostAsync(Telegram request, Exception e)
    {
        await DisconnectAsync().ConfigureAwait(false);
        string why = e is IOException { InnerException: SocketException se } ? $"{se.SocketErrorCode}" : e.Message;
        return new MasterResult { Status = MasterStatus.InvalidResponse, Request = request, Errors = [$"Conexão fechada pelo Slave (Data Server): {why}."] };
    }

    private async Task<TcpStreamItem?> NextItemAsync(NetworkStream stream, CancellationToken ct)
    {
        while (_pending.Count == 0)
        {
            int n = await stream.ReadAsync(_readBuf, ct).ConfigureAwait(false);
            if (n == 0) return null;
            foreach (var it in _reassembler.Push(_readBuf.AsSpan(0, n), _clock.UtcNow)) _pending.Enqueue(it);
        }
        return _pending.Dequeue();
    }

    private static Telegram WithError(Telegram t, string error) => new()
    {
        Sequence = t.Sequence, Timestamp = t.Timestamp, EndTimestamp = t.EndTimestamp, Transport = t.Transport,
        Source = t.Source, Raw = t.Raw, Direction = t.Direction, UnitId = t.UnitId, TransactionId = t.TransactionId,
        Pdu = t.Pdu, Endpoint = t.Endpoint, FrameErrors = [.. t.FrameErrors, error],
    };
}
