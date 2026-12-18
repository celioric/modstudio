using ModStudio.Core.Analysis;
using System.Net;
using ModStudio.Core.Capture;
using ModStudio.Core.Master;
using ModStudio.Core.Rtu;
using ModStudio.Core.Slave;
using ModStudio.Core.Transport;

namespace ModStudio.Core.Devices;

public enum ConnectionState
{
    /// <summary>Desligado pelo técnico.</summary>
    Offline,
    Connecting,
    /// <summary>Comunicando normalmente (mestre com respostas, escravo escutando).</summary>
    Online,
    /// <summary>Não conecta, conexão caiu ou falhas seguidas no polling. Tenta reconectar se configurado.</summary>
    Fault,
}

/// <summary>
/// Um device da lista lateral: configuração + o que está rodando (mestre com polling
/// ou escravo simulado) + o estado de conexão que a tela mostra com o indicador.
/// <see cref="StartAsync"/> e <see cref="StopAsync"/> são o botão de acesso rápido.
/// </summary>
public sealed class Device : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _runCts;
    private Task? _supervisor;
    private IModbusMaster? _master;
    private TcpSlave? _tcpSlave;
    private RtuSlave? _rtuSlave;

    public Device(DeviceConfig config)
    {
        Config = config;
        Map = new RegisterMap();
        foreach (var v in config.InitialValues) Map[v.Table, v.Address] = v.Value;
        Processor = new SlaveProcessor(Map, new SlaveBehavior { DeviceName = config.Name });
        Simulator = new RegisterSimulator(Map);
        ApplySlaveSettings();
    }

    /// <summary>
    /// Copia o mapa do escravo (valores diferentes de zero) para os valores iniciais da
    /// configuração: o projeto salvo volta com o que estava na tela, inclusive o que os
    /// mestres escreveram.
    /// </summary>
    public void SnapshotMap()
    {
        if (Config.Role != DeviceRole.Slave) return;
        var list = new List<InitialValue>();
        foreach (var t in new[] { DataTable.Coil, DataTable.DiscreteInput })
        {
            var bits = Map.ReadBits(t, 0, 65536);
            for (int a = 0; a < bits.Length; a++) if (bits[a]) list.Add(new InitialValue(t, (ushort)a, 1));
        }
        foreach (var t in new[] { DataTable.InputRegister, DataTable.HoldingRegister })
        {
            var regs = Map.ReadRegisters(t, 0, 65536);
            for (int a = 0; a < regs.Length; a++) if (regs[a] != 0) list.Add(new InitialValue(t, (ushort)a, regs[a]));
        }
        Config.InitialValues = list;
    }

    /// <summary>
    /// Leva ao escravo em execução o que mudou na configuração (comportamento e faixas
    /// válidas). Pode ser chamado com o device online.
    /// </summary>
    public void ApplySlaveSettings()
    {
        var b = Processor.Behavior;
        b.ResponseDelay   = Config.SlaveResponseDelay;
        b.NoResponseRate  = Math.Clamp(Config.SlaveNoResponseRate, 0, 1);
        b.CorruptCrcRate  = Math.Clamp(Config.SlaveCorruptCrcRate, 0, 1);
        b.ForcedException = Config.SlaveForcedException;
        b.DeviceName      = Config.Name;
        lock (Map.ValidRanges)
        {
            Map.ValidRanges.Clear();
            foreach (var g in Config.SlaveRanges.GroupBy(r => r.Table))
                Map.ValidRanges[g.Key] = g.Select(r => (r.Start, r.Count)).ToList();
        }
    }

    public DeviceConfig Config { get; }
    public ConnectionState State { get; private set; } = ConnectionState.Offline;
    public string?   LastError   { get; private set; }
    public DateTime? LastErrorAt { get; private set; }
    public DateTime? OnlineSince { get; private set; }

    /// <summary>Mestre: o polling (nulo quando offline).</summary>
    public Poller? Poller { get; private set; }
    /// <summary>Escravo: o mapa simulado (existe mesmo offline, para editar antes de ligar).</summary>
    public RegisterMap    Map       { get; }
    public SlaveProcessor Processor { get; }
    public RegisterSimulator Simulator { get; }

    /// <summary>Escravo TCP: mestres conectados agora.</summary>
    public IReadOnlyList<SlaveConnection> SlaveConnections => _tcpSlave?.Connections ?? [];
    /// <summary>Escravo TCP: um mestre conectou ou desconectou.</summary>
    public event Action<Device>? SlaveConnectionsChanged;

    public bool IsStarted => _runCts is not null;

    public event Action<Device>?   StateChanged;
    public event Action<Telegram>? TelegramObserved;

    /// <summary>Para testes: substitui a porta serial por um stream.</summary>
    internal Func<Stream>? SerialStreamFactory { get; set; }

    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_runCts is not null) return;
            _runCts = new CancellationTokenSource();
            _supervisor = Task.Run(() => SuperviseAsync(_runCts.Token));
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_runCts is null) return;
            _runCts.Cancel();
            if (_supervisor is not null) await _supervisor.ConfigureAwait(false);
            _runCts.Dispose();
            _runCts = null;
            await TearDownAsync().ConfigureAwait(false);
            SetState(ConnectionState.Offline);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Escrita avulsa do mestre. Falha se o device não estiver rodando como mestre.</summary>
    public Task<MasterResult> ExecuteAsync(byte unitId, Protocol.ModbusPdu request, CancellationToken ct = default) =>
        (_master ?? throw new InvalidOperationException(Strings.Dev_NotMaster)).ExecuteAsync(unitId, request, ct);

    // ── Supervisão: conecta, observa e reconecta ─────────────────────────────

    private async Task SuperviseAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SetState(ConnectionState.Connecting);
            try
            {
                await BringUpAsync(ct).ConfigureAwait(false);
                if (Config.Role == DeviceRole.Slave || Config.Polls.Count == 0) SetState(ConnectionState.Online);

                // Fica aqui enquanto estiver tudo bem; sai se a conexão cair.
                // O escravo aproveita o laço para rodar as simulações.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!ct.IsCancellationRequested && !ConnectionLost())
                {
                    if (Config.Role == DeviceRole.Slave && Config.Simulations.Count > 0)
                        Simulator.Step(Config.Simulations.ToArray(), clock.Elapsed.TotalSeconds);
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
                if (ct.IsCancellationRequested) break;
                SetFault(Strings.Dev_ConnectionLost);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                SetFault(DescribeError(e));
            }

            await TearDownAsync().ConfigureAwait(false);
            if (!Config.AutoReconnect) break;
            try { await Task.Delay(Config.ReconnectInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private bool ConnectionLost() => _master is TcpMaster { IsConnected: false };

    private async Task BringUpAsync(CancellationToken ct)
    {
        if (Config.Role == DeviceRole.Master)
        {
            IModbusMaster master;
            if (Config.Transport == TransportKind.Tcp)
            {
                var tcp = new TcpMaster { ResponseTimeout = Config.ResponseTimeout };
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { await tcp.ConnectAsync(Config.Host, Config.Port, connectTimeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await tcp.DisposeAsync().ConfigureAwait(false);
                    throw new TimeoutException(UiLanguage.F(Strings.Dev_ConnectTimeout, Config.Host, Config.Port));
                }
                catch { await tcp.DisposeAsync().ConfigureAwait(false); throw; }
                master = tcp;
            }
            else
            {
                var rtu = SerialStreamFactory is { } f
                    ? new RtuMaster(f(), RtuTiming.From(Config.Serial), Config.PortName, options: Config.LinkOptions)
                    : RtuMaster.OpenSerial(Config.Serial, options: Config.LinkOptions);
                rtu.ResponseTimeout = Config.ResponseTimeout;
                rtu.IgnoreEcho = Config.IgnoreEcho;
                master = rtu;
            }
            master.TelegramObserved += Forward;
            _master = master;

            var poller = new Poller(master) { Retries = Config.Transport == TransportKind.Rtu ? Config.RtuRetries : 0 };
            poller.PollCompleted += OnPoll;
            foreach (var p in Config.Polls) poller.Add(p);
            Poller = poller;
            poller.Start();
        }
        else if (Config.Transport == TransportKind.Tcp)
        {
            var slave = new TcpSlave(Processor);
            foreach (var u in Config.UnitIds) slave.UnitIds.Add(u);
            slave.TelegramObserved += Forward;
            slave.ConnectionsChanged += OnSlaveConnections;
            _tcpSlave = slave;
            slave.Start(IPAddress.Parse(Config.Host), Config.Port);
        }
        else
        {
            var slave = SerialStreamFactory is { } f
                ? new RtuSlave(f(), RtuTiming.From(Config.Serial), Processor, Config.PortName, options: Config.LinkOptions)
                : RtuSlave.OpenSerial(Config.Serial, Processor, options: Config.LinkOptions);
            slave.UnitIds.Clear();
            foreach (var u in Config.UnitIds) slave.UnitIds.Add(u);
            slave.TelegramObserved += Forward;
            slave.Start();
            _rtuSlave = slave;
        }
    }

    private void OnPoll(PollState st)
    {
        if (st.LastResult?.Status is MasterStatus.Ok or MasterStatus.Exception)
        {
            // Exceção é resposta: o equipamento está vivo.
            SetState(ConnectionState.Online);
        }
        else if (st.ConsecutiveFailures >= Config.FaultAfterFailures)
        {
            var why = st.LastResult?.Errors.FirstOrDefault() ?? st.LastResult?.Status.ToString();
            SetFault(UiLanguage.F(Strings.Dev_FaultReads, st.ConsecutiveFailures, st.Definition, why));
        }
    }

    /// <summary>
    /// Os telegramas saem com o nome do device como canal: é o que a análise e os
    /// gráficos mostram, e não muda quando a porta TCP local muda numa reconexão.
    /// No escravo TCP cada mestre conectado é um canal à parte (os TIDs são por conexão).
    /// </summary>
    private void Forward(Telegram t)
    {
        string ch = Config.Role == DeviceRole.Slave && Config.Transport == TransportKind.Tcp && t.Channel is { } c
            ? $"{Config.Name} · {c.Split(' ')[0]}"
            : Config.Name;
        TelegramObserved?.Invoke(t with { Channel = ch });
    }

    private void OnSlaveConnections() => SlaveConnectionsChanged?.Invoke(this);

    private async Task TearDownAsync()
    {
        if (Poller is { } p) { p.PollCompleted -= OnPoll; await p.DisposeAsync().ConfigureAwait(false); Poller = null; }
        if (_master is { } m) { m.TelegramObserved -= Forward; await m.DisposeAsync().ConfigureAwait(false); _master = null; }
        if (_tcpSlave is { } ts) { ts.TelegramObserved -= Forward; ts.ConnectionsChanged -= OnSlaveConnections; await ts.DisposeAsync().ConfigureAwait(false); _tcpSlave = null; SlaveConnectionsChanged?.Invoke(this); }
        if (_rtuSlave is { } rs) { rs.TelegramObserved -= Forward; await rs.DisposeAsync().ConfigureAwait(false); _rtuSlave = null; }
    }

    private void SetFault(string error)
    {
        LastError = error;
        LastErrorAt = DateTime.Now;
        SetState(ConnectionState.Fault, force: true);
    }

    private void SetState(ConnectionState s, bool force = false)
    {
        if (State == s && !force) return;
        if (s == ConnectionState.Online && State != ConnectionState.Online) OnlineSince = DateTime.Now;
        State = s;
        StateChanged?.Invoke(this);
    }

    /// <summary>Texto curto para a falha, no idioma da interface (a mensagem do Windows vem sempre no idioma dele).</summary>
    public static string DescribeError(Exception e) => e switch
    {
        System.Net.Sockets.SocketException se => UiLanguage.F(Strings.Dev_NetFailText, se.SocketErrorCode switch
        {
            System.Net.Sockets.SocketError.ConnectionRefused => Strings.Net_Refused,
            System.Net.Sockets.SocketError.TimedOut => Strings.Net_TimedOut,
            System.Net.Sockets.SocketError.HostUnreachable or System.Net.Sockets.SocketError.NetworkUnreachable or System.Net.Sockets.SocketError.NetworkDown => Strings.Net_Unreachable,
            System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData or System.Net.Sockets.SocketError.TryAgain => Strings.Net_HostNotFound,
            System.Net.Sockets.SocketError.ConnectionReset or System.Net.Sockets.SocketError.ConnectionAborted => Strings.Net_Reset,
            System.Net.Sockets.SocketError.AddressAlreadyInUse => Strings.Net_InUse,
            System.Net.Sockets.SocketError.AddressNotAvailable => Strings.Net_NoAddress,
            var code => code.ToString(),
        }),
        UnauthorizedAccessException => Strings.Dev_PortInUse,
        FileNotFoundException or IOException when e.Message.Contains("COM", StringComparison.OrdinalIgnoreCase) => UiLanguage.F(Strings.Dev_PortUnavailable, e.Message),
        _ => e.Message,
    };

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public override string ToString() => $"{Config.Name} ({Config.Summary}) — {State}";
}
