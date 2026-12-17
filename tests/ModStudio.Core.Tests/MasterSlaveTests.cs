using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Devices;
using ModStudio.Core.Master;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Slave;
using ModStudio.Core.Transport;

namespace ModStudio.Core.Tests;

/// <summary>Par de streams ligados como um cabo serial: o que um escreve, o outro lê.</summary>
internal sealed class SerialLink
{
    private sealed class End(Channel<byte[]> rx, Channel<byte[]> tx) : Stream
    {
        private byte[] _cur = [];
        private int _pos;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos >= _cur.Length)
            {
                try { _cur = await rx.Reader.ReadAsync(ct); }
                catch (ChannelClosedException) { return 0; }
                _pos = 0;
            }
            int n = Math.Min(buffer.Length, _cur.Length - _pos);
            _cur.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
            tx.Writer.WriteAsync(buffer.ToArray(), ct);

        protected override void Dispose(bool disposing) { tx.Writer.TryComplete(); rx.Writer.TryComplete(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    public SerialLink()
    {
        var ab = Channel.CreateUnbounded<byte[]>();
        var ba = Channel.CreateUnbounded<byte[]>();
        A = new End(ba, ab);
        B = new End(ab, ba);
    }

    public Stream A { get; }
    public Stream B { get; }
}

public class SlaveProcessorTests
{
    private static (SlaveProcessor P, RegisterMap M) Make()
    {
        var m = new RegisterMap();
        return (new SlaveProcessor(m), m);
    }

    [Fact]
    public void Reads_and_writes_all_tables()
    {
        var (p, m) = Make();
        m.WriteRegisters(DataTable.HoldingRegister, 10, [1, 2, 3]);
        m.WriteRegisters(DataTable.InputRegister, 0, [77]);
        m.WriteBits(DataTable.DiscreteInput, 3, [true]);

        Assert.Equal("03 06 00 01 00 02 00 03", p.Process(PduBuilder.ReadHoldingRegisters(10, 3))!.ToString());
        Assert.Equal("04 02 00 4D", p.Process(PduBuilder.ReadInputRegisters(0, 1))!.ToString());
        Assert.Equal("02 01 08", p.Process(PduBuilder.ReadDiscreteInputs(0, 4))!.ToString());

        p.Process(PduBuilder.WriteMultipleCoils(0, [true, true, false, true]));
        Assert.Equal(new[] { true, true, false, true }, m.ReadBits(DataTable.Coil, 0, 4));
        p.Process(PduBuilder.WriteMultipleRegisters(100, [9, 8]));
        Assert.Equal(new ushort[] { 9, 8 }, m.ReadRegisters(DataTable.HoldingRegister, 100, 2));
    }

    [Fact]
    public void Mask_write_follows_spec_example()
    {
        var (p, m) = Make();
        m[DataTable.HoldingRegister, 4] = 0x12;
        p.Process(PduBuilder.MaskWriteRegister(4, 0xF2, 0x25));
        Assert.Equal(0x17, m[DataTable.HoldingRegister, 4]);   // exemplo da especificação
    }

    [Fact]
    public void Read_write_multiple_writes_before_reading()
    {
        var (p, _) = Make();
        var rsp = p.Process(PduBuilder.ReadWriteMultipleRegisters(0, 2, 1, [55]))!;
        Assert.Equal("17 04 00 00 00 37", rsp.ToString());
    }

    [Fact]
    public void Exceptions_for_bad_requests()
    {
        var (p, m) = Make();
        m.ValidRanges[DataTable.HoldingRegister] = [(0, 100)];
        Assert.Equal(ExceptionCode.IllegalDataAddress, p.Process(PduBuilder.ReadHoldingRegisters(99, 2))!.Exception);
        Assert.False(p.Process(PduBuilder.ReadHoldingRegisters(98, 2))!.IsException);
        Assert.Equal(ExceptionCode.IllegalDataValue, p.Process(PduBuilder.Raw(0x03, 0, 0, 0, 200))!.Exception);
        Assert.Equal(ExceptionCode.IllegalDataValue, p.Process(PduBuilder.Raw(0x05, 0, 0, 0x12, 0x34))!.Exception);
        Assert.Equal(ExceptionCode.IllegalFunction, p.Process(PduBuilder.Raw(0x41))!.Exception);
        Assert.Equal(ExceptionCode.IllegalDataValue, p.Process(PduBuilder.Raw(0x10, 0, 0, 0, 2, 4, 0))!.Exception);
    }

    [Fact]
    public void Behavior_forced_exception_disabled_function_and_silence()
    {
        var (p, _) = Make();
        p.Behavior.ForcedException = ExceptionCode.ServerDeviceBusy;
        Assert.Equal(ExceptionCode.ServerDeviceBusy, p.Process(PduBuilder.ReadCoils(0, 1))!.Exception);
        p.Behavior.ForcedException = null;
        p.Behavior.DisabledFunctions.Add(FunctionCode.ReadCoils);
        Assert.Equal(ExceptionCode.IllegalFunction, p.Process(PduBuilder.ReadCoils(0, 1))!.Exception);
        p.Behavior.NoResponseRate = 1;
        Assert.Null(p.Process(PduBuilder.ReadHoldingRegisters(0, 1)));
    }

    [Fact]
    public void Device_identification_and_report_server_id_decode()
    {
        var (p, _) = Make();
        var id = p.Process(PduBuilder.ReadDeviceIdentification())!;
        Assert.True(PduDecoder.DecodeResponse(id).IsValid);
        var sid = p.Process(PduBuilder.ReportServerId())!;
        Assert.True(PduDecoder.DecodeResponse(sid).IsValid);
    }

    [Fact]
    public void Map_change_event_reports_remote_writes()
    {
        var (p, m) = Make();
        var changes = new List<MapChange>();
        m.Changed += changes.Add;
        p.Process(PduBuilder.WriteSingleRegister(7, 1));
        Assert.Equal(new MapChange(DataTable.HoldingRegister, 7, 1, MapChangeSource.Remote), Assert.Single(changes));
    }
}

public class MasterSlaveTcpTests
{
    [Fact]
    public async Task Master_reads_and_writes_tcp_slave_and_analyzer_sees_both_sides()
    {
        var map = new RegisterMap();
        map.WriteRegisters(DataTable.HoldingRegister, 0, [10, 20, 30]);
        await using var slave = new TcpSlave(new SlaveProcessor(map));
        var slaveTelegrams = new List<Telegram>();
        slave.TelegramObserved += t => { lock (slaveTelegrams) slaveTelegrams.Add(t); };
        slave.Start(IPAddress.Loopback, 0);

        await using var master = new TcpMaster();
        var analyzer = new TelegramAnalyzer();
        master.TelegramObserved += t => { lock (analyzer) analyzer.Process(t); };
        await master.ConnectAsync("127.0.0.1", slave.LocalEndpoint!.Port);

        var r = await master.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 3));
        Assert.Equal(new ushort[] { 10, 20, 30 }, r.Decoded!.Registers);

        var w = await master.ExecuteAsync(1, PduBuilder.WriteMultipleRegisters(5, [7, 8]));
        Assert.Equal(MasterStatus.Ok, w.Status);
        Assert.Equal(new ushort[] { 7, 8 }, map.ReadRegisters(DataTable.HoldingRegister, 5, 2));

        Assert.Equal(2, analyzer.Statistics.Total.Ok);
        await Task.Delay(50);
        lock (slaveTelegrams) Assert.Equal(4, slaveTelegrams.Count);
    }

    [Fact]
    public async Task Slave_filters_unit_ids_and_limits_connections()
    {
        await using var slave = new TcpSlave(new SlaveProcessor(new RegisterMap())) { MaxConnections = 1 };
        slave.UnitIds.Add(5);
        slave.Start(IPAddress.Loopback, 0);
        int port = slave.LocalEndpoint!.Port;

        await using var m1 = new TcpMaster { ResponseTimeout = TimeSpan.FromMilliseconds(150) };
        await m1.ConnectAsync("127.0.0.1", port);
        Assert.Equal(MasterStatus.Ok, (await m1.ExecuteAsync(5, PduBuilder.ReadCoils(0, 1))).Status);
        Assert.Equal(MasterStatus.Timeout, (await m1.ExecuteAsync(6, PduBuilder.ReadCoils(0, 1))).Status);

        await using var m2 = new TcpMaster { ResponseTimeout = TimeSpan.FromMilliseconds(300) };
        await m2.ConnectAsync("127.0.0.1", port);   // aceita no TCP e o escravo fecha
        var r = await m2.ExecuteAsync(5, PduBuilder.ReadCoils(0, 1));
        Assert.NotEqual(MasterStatus.Ok, r.Status);
    }

    [Fact]
    public async Task Connection_reset_by_slave_is_a_result_not_an_exception()
    {
        // Escravo que derruba com RST (como no Windows quando recusa a conexão): a leitura lança
        // IOException, e o mestre precisa devolver resultado e marcar desconectado.
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = Task.Run(async () =>
        {
            using var s = await listener.AcceptSocketAsync();
            var buf = new byte[256];
            await s.ReceiveAsync(buf);                    // espera o pedido e responde com RST
            s.LingerState = new System.Net.Sockets.LingerOption(true, 0);
            s.Close();
        });

        await using var m = new TcpMaster { ResponseTimeout = TimeSpan.FromSeconds(2) };
        await m.ConnectAsync("127.0.0.1", port);
        var r = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 10));
        await accept;
        listener.Stop();

        Assert.Equal(MasterStatus.InvalidResponse, r.Status);
        Assert.Contains(r.Errors, e => e.Contains("Conexão fechada", StringComparison.Ordinal));
        Assert.False(m.IsConnected);

        // Depois disso o mestre está desconectado: novo pedido sem reconectar é erro de uso.
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 1)));
    }
}

public class MasterSlaveRtuTests
{
    [Fact]
    public async Task Rtu_master_and_slave_over_serial_link()
    {
        var link = new SerialLink();
        var timing = RtuTiming.From(SerialSettings.Parse("8E1", baudRate: 19200));
        var map = new RegisterMap();
        map.WriteRegisters(DataTable.InputRegister, 100, [1234, 5678]);
        await using var slave = new RtuSlave(link.B, timing, new SlaveProcessor(map), "COM2");
        slave.UnitIds.Clear(); slave.UnitIds.Add(17);
        slave.Start();
        await using var master = new RtuMaster(link.A, timing, "COM1");

        var r = await master.ExecuteAsync(17, PduBuilder.ReadInputRegisters(100, 2));
        Assert.Equal(MasterStatus.Ok, r.Status);
        Assert.Equal(new ushort[] { 1234, 5678 }, r.Decoded!.Registers);

        master.ResponseTimeout = TimeSpan.FromMilliseconds(150);
        Assert.Equal(MasterStatus.Timeout, (await master.ExecuteAsync(18, PduBuilder.ReadInputRegisters(100, 2))).Status);

        // Broadcast: escreve sem responder.
        Assert.Equal(MasterStatus.Broadcast, (await master.ExecuteAsync(0, PduBuilder.WriteSingleRegister(3, 99))).Status);
        await Task.Delay(50);
        Assert.Equal(99, map[DataTable.HoldingRegister, 3]);

        slave.Processor.Behavior.ForcedException = ExceptionCode.ServerDeviceBusy;
        Assert.Equal(MasterStatus.Exception, (await master.ExecuteAsync(17, PduBuilder.ReadCoils(0, 8))).Status);
    }
}

public class PollerTests
{
    [Fact]
    public async Task Polls_run_on_their_intervals_and_track_values()
    {
        var map = new RegisterMap();
        map.WriteRegisters(DataTable.HoldingRegister, 0, [42]);
        await using var slave = new TcpSlave(new SlaveProcessor(map));
        slave.Start(IPAddress.Loopback, 0);
        await using var master = new TcpMaster();
        await master.ConnectAsync("127.0.0.1", slave.LocalEndpoint!.Port);

        await using var poller = new Poller(master);
        var fast = poller.Add(new PollDefinition { Address = 0, Quantity = 1, Interval = TimeSpan.FromMilliseconds(20) });
        var slow = poller.Add(new PollDefinition { Function = FunctionCode.ReadCoils, Address = 0, Quantity = 8, Interval = TimeSpan.FromMilliseconds(200) });
        poller.Start();
        await Task.Delay(450);

        Assert.True(fast.Successes >= 5, $"rápido: {fast.Successes}");
        Assert.InRange(slow.Successes, 1, 5);
        Assert.Equal(new ushort[] { 42 }, fast.Registers);
        Assert.Equal(8, slow.Bits!.Length);

        map[DataTable.HoldingRegister, 0] = 7;
        var w = await poller.WriteAsync(1, PduBuilder.WriteSingleRegister(0, 9));
        Assert.Equal(MasterStatus.Ok, w.Status);
        await Task.Delay(60);
        Assert.Equal(new ushort[] { 9 }, fast.Registers);
    }

    [Fact]
    public async Task Impossible_poll_from_project_file_is_skipped_and_the_others_keep_running()
    {
        var map = new RegisterMap();
        map.WriteRegisters(DataTable.HoldingRegister, 0, [42]);
        await using var slave = new TcpSlave(new SlaveProcessor(map));
        slave.Start(IPAddress.Loopback, 0);
        await using var master = new TcpMaster();
        await master.ConnectAsync("127.0.0.1", slave.LocalEndpoint!.Port);

        await using var poller = new Poller(master);
        var beyond = poller.Add(new PollDefinition { Address = 65535, Quantity = 2, Interval = TimeSpan.FromMilliseconds(20) });
        var tooMany = poller.Add(new PollDefinition { Function = FunctionCode.ReadCoils, Quantity = 2001, Interval = TimeSpan.FromMilliseconds(20) });
        var good = poller.Add(new PollDefinition { Address = 0, Quantity = 1, Interval = TimeSpan.FromMilliseconds(20) });
        poller.Start();
        await Task.Delay(200);

        Assert.Contains("65535", beyond.ConfigError);
        Assert.Contains("2000", tooMany.ConfigError);
        Assert.Equal(0, beyond.Requests);
        Assert.Equal(0, tooMany.Requests);
        Assert.Null(good.ConfigError);
        Assert.True(good.Successes > 0);
        Assert.Equal(0, good.Failures);
    }

    [Fact]
    public void Rejects_write_function_as_poll() =>
        Assert.Throws<NotSupportedException>(() => new PollDefinition { Function = FunctionCode.WriteSingleRegister }.BuildRequest());
}

public class DeviceTests
{
    private static async Task WaitFor(Func<bool> cond, int ms = 3000)
    {
        for (int i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20);
        Assert.True(cond());
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    [Fact]
    public async Task Master_device_goes_fault_then_online_when_slave_appears_and_fault_when_it_goes()
    {
        int port = FreePort();
        await using var manager = new DeviceManager();
        var states = new List<ConnectionState>();
        manager.DeviceStateChanged += d => { lock (states) states.Add(d.State); };

        var master = manager.Add(new DeviceConfig
        {
            Name = "CLP", Role = DeviceRole.Master, Host = "127.0.0.1", Port = port,
            ReconnectInterval = TimeSpan.FromMilliseconds(100), ResponseTimeout = TimeSpan.FromMilliseconds(200),
            Polls = [new PollDefinition { Address = 0, Quantity = 2, Interval = TimeSpan.FromMilliseconds(50) }],
        });
        await master.StartAsync();
        await WaitFor(() => master.State == ConnectionState.Fault);
        Assert.NotNull(master.LastError);

        var slave = manager.Add(new DeviceConfig
        {
            Name = "Simulador", Role = DeviceRole.Slave, Host = "127.0.0.1", Port = port,
            InitialValues = [new InitialValue(DataTable.HoldingRegister, 1, 321)],
        });
        await slave.StartAsync();
        await WaitFor(() => slave.State == ConnectionState.Online);
        await WaitFor(() => master.State == ConnectionState.Online);
        await WaitFor(() => master.Poller?.Polls[0].Registers is [0, 321]);

        await slave.StopAsync();
        Assert.Equal(ConnectionState.Offline, slave.State);
        await WaitFor(() => master.State == ConnectionState.Fault);

        await master.StopAsync();
        Assert.Equal(ConnectionState.Offline, master.State);
        lock (states) Assert.Contains(ConnectionState.Connecting, states);
    }

    [Fact]
    public async Task Rtu_master_device_marks_fault_after_consecutive_timeouts()
    {
        var link = new SerialLink();   // ninguém do outro lado
        var dev = new Device(new DeviceConfig
        {
            Role = DeviceRole.Master, Transport = TransportKind.Rtu, BaudRate = 19200, FaultAfterFailures = 2,
            ResponseTimeout = TimeSpan.FromMilliseconds(60),
            Polls = [new PollDefinition { Interval = TimeSpan.FromMilliseconds(10) }],
        }) { SerialStreamFactory = () => link.A };
        await using (dev)
        {
            await dev.StartAsync();
            await WaitFor(() => dev.State == ConnectionState.Fault);
            Assert.Contains("falhas seguidas", dev.LastError);
        }
    }

    [Fact]
    public async Task Rtu_slave_device_answers_master_device()
    {
        var link = new SerialLink();
        var slave = new Device(new DeviceConfig
        {
            Role = DeviceRole.Slave, Transport = TransportKind.Rtu, BaudRate = 19200, UnitIds = [3],
            InitialValues = [new InitialValue(DataTable.Coil, 2, 1)],
        }) { SerialStreamFactory = () => link.B };
        var master = new Device(new DeviceConfig
        {
            Role = DeviceRole.Master, Transport = TransportKind.Rtu, BaudRate = 19200,
            Polls = [new PollDefinition { UnitId = 3, Function = FunctionCode.ReadCoils, Address = 0, Quantity = 4, Interval = TimeSpan.FromMilliseconds(30) }],
        }) { SerialStreamFactory = () => link.A };
        await using (slave)
        await using (master)
        {
            await slave.StartAsync();
            await master.StartAsync();
            await WaitFor(() => master.State == ConnectionState.Online);
            await WaitFor(() => master.Poller?.Polls[0].Bits is [false, false, true, false]);
        }
    }

    [Fact]
    public void Project_file_roundtrip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"proj-{Guid.NewGuid():N}.modstudio");
        try
        {
            var p = new ProjectFile
            {
                Name = "Subestação",
                Devices =
                [
                    new DeviceConfig { Name = "Regulador", Host = "192.168.0.1", Polls = [new PollDefinition { Address = 100, Quantity = 20 }] },
                    new DeviceConfig { Name = "Medidor", Role = DeviceRole.Slave, Transport = TransportKind.Rtu, PortName = "COM4", SerialFormat = "8E1",
                                       InitialValues = [new InitialValue(DataTable.HoldingRegister, 1, 5)] },
                ],
            };
            p.Save(path);
            string json = File.ReadAllText(path);
            Assert.Contains("\"Slave\"", json);          // enums legíveis
            var back = ProjectFile.Load(path);
            Assert.Equal("Subestação", back.Name);
            Assert.Equal(2, back.Devices.Count);
            Assert.Equal((ushort)20, back.Devices[0].Polls[0].Quantity);
            Assert.Equal(SerialParity.Even, back.Devices[1].Serial.Parity);
            Assert.Equal(5, back.Devices[1].InitialValues[0].Value);
        }
        finally { File.Delete(path); }
    }
}
