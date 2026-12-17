using ModStudio.Core.Protocol;
using ModStudio.Core.Transport;

namespace ModStudio.Core.Master;

/// <summary>Estado de uma leitura cíclica: últimos valores e contadores (como o "Tx/Err" do Modbus Poll).</summary>
public sealed class PollState
{
    public required PollDefinition Definition { get; init; }
    public long Requests { get; internal set; }
    public long Successes { get; internal set; }
    public long Failures { get; internal set; }
    public int  ConsecutiveFailures { get; internal set; }
    public MasterResult? LastResult { get; internal set; }
    public DateTime? LastUpdate { get; internal set; }
    public ushort[]? Registers { get; internal set; }
    public bool[]?   Bits { get; internal set; }
    /// <summary>
    /// Leitura impossível (quantidade fora do limite do protocolo ou faixa além de 65535, por
    /// exemplo num projeto editado à mão): fica parada com este motivo, sem derrubar as outras.
    /// </summary>
    public string? ConfigError { get; internal set; }
    internal DateTime NextDue;
}

/// <summary>
/// Executa as leituras cíclicas num mestre. Cada definição tem seu intervalo; como o
/// barramento é um só, as transações saem uma de cada vez, na ordem de vencimento.
/// Escritas pedidas no meio passam na frente da próxima leitura.
/// </summary>
public sealed class Poller : IAsyncDisposable
{
    private readonly IModbusMaster _master;
    private readonly List<PollState> _polls = [];
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _wake = new(0);
    private Task? _loop;

    public Poller(IModbusMaster master) => _master = master;

    /// <summary>Pausa mínima entre transações seguidas (alguns escravos RTU precisam).</summary>
    public TimeSpan InterPollDelay { get; set; } = TimeSpan.Zero;
    /// <summary>
    /// Novas tentativas, no mesmo ciclo, quando a leitura dá timeout, CRC errado ou resposta
    /// inválida. Conta um pedido e, se todas falharem, uma falha. 0 = sem novas tentativas.
    /// </summary>
    public int Retries { get; set; }

    public event Action<PollState>? PollCompleted;

    public IReadOnlyList<PollState> Polls { get { lock (_lock) return _polls.ToArray(); } }

    public PollState Add(PollDefinition def)
    {
        var st = new PollState { Definition = def, NextDue = DateTime.UtcNow, ConfigError = Validate(def) };
        lock (_lock) _polls.Add(st);
        _wake.Release();
        return st;
    }

    /// <summary>Motivo, em português, de a leitura não poder ser enviada; null se estiver ok.</summary>
    public static string? Validate(PollDefinition def)
    {
        bool bits = def.Function is FunctionCode.ReadCoils or FunctionCode.ReadDiscreteInputs;
        bool regs = def.Function is FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters;
        if (!bits && !regs) return $"Função {(byte)def.Function:X2} não serve para leitura cíclica (só 01 a 04).";
        int max = bits ? 2000 : 125;
        if (def.Quantity < 1 || def.Quantity > max) return $"Quantidade {def.Quantity} fora do limite do protocolo (1 a {max}).";
        if (def.Address + def.Quantity > 0x10000) return $"A faixa {def.Address}+{def.Quantity} passa do endereço 65535.";
        return null;
    }

    public void Remove(Guid id)
    {
        lock (_lock) _polls.RemoveAll(p => p.Definition.Id == id);
    }

    public void Start()
    {
        _loop ??= Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>Escrita avulsa (05, 06, 0F, 10, 16…), executada entre as leituras.</summary>
    public Task<MasterResult> WriteAsync(byte unitId, ModbusPdu request, CancellationToken ct = default) =>
        _master.ExecuteAsync(unitId, request, ct);

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                PollState? next;
                lock (_lock) next = _polls.Where(p => p.Definition.Enabled && p.ConfigError is null).MinBy(p => p.NextDue);
                if (next is null)
                {
                    await _wake.WaitAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                    continue;
                }

                var wait = next.NextDue - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await _wake.WaitAsync(wait, ct).ConfigureAwait(false);   // acorda antes se entrar poll novo
                    continue;
                }

                await RunOnceAsync(next, ct).ConfigureAwait(false);
                if (InterPollDelay > TimeSpan.Zero) await Task.Delay(InterPollDelay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunOnceAsync(PollState st, CancellationToken ct)
    {
        var def = st.Definition;
        MasterResult result;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                result = await _master.ExecuteAsync(def.UnitId, def.BuildRequest(), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // Sem conexão: conta como falha (sem nova tentativa); quem cuida da reconexão é o Device.
                result = new MasterResult
                {
                    Status = MasterStatus.InvalidResponse,
                    Request = Capture.Telegram.FromTcpBytes([], DateTime.UtcNow, Capture.TelegramSource.MasterTx, PduDirection.Request),
                    Errors = [e.Message],
                };
                break;
            }
            if (attempt >= Retries || result.Status is not (MasterStatus.Timeout or MasterStatus.CrcError or MasterStatus.InvalidResponse)) break;
        }

        st.Requests++;
        st.LastResult = result;
        st.LastUpdate = DateTime.UtcNow;
        if (result.Status == MasterStatus.Ok)
        {
            st.Successes++;
            st.ConsecutiveFailures = 0;
            st.Registers = result.Decoded?.Registers ?? st.Registers;
            st.Bits = result.Decoded?.Bits ?? st.Bits;
        }
        else
        {
            st.Failures++;
            st.ConsecutiveFailures++;
        }
        // Próximo a partir do vencimento anterior (sem acumular atraso), mas sem rajada se atrasou muito.
        var due = st.NextDue + def.Interval;
        st.NextDue = due < DateTime.UtcNow ? DateTime.UtcNow + def.Interval : due;
        PollCompleted?.Invoke(st);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _cts.Dispose();
        _wake.Dispose();
    }
}
