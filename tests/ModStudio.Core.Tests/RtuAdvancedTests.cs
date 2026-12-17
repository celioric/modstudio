using System.Diagnostics;
using ModStudio.Core.Capture;
using ModStudio.Core.Devices;
using ModStudio.Core.Master;
using ModStudio.Core.Protocol;
using ModStudio.Core.Rtu;
using ModStudio.Core.Slave;
using ModStudio.Core.Transport;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Core.Tests;

/// <summary>Configuração avançada RTU: os padrões têm de ser o comportamento de antes.</summary>
public class RtuAdvancedTests
{
    [Fact]
    public void Defaults_are_the_previous_behavior()
    {
        var c = new DeviceConfig();
        Assert.Equal(RtuLinkOptions.Default, c.LinkOptions);
        Assert.Null(c.RtuSilenceMs);
        Assert.Equal(TimeSpan.FromMilliseconds(20), c.LinkOptions.UsbTolerance);
        Assert.Equal(TimeSpan.Zero, c.LinkOptions.InterRequestDelay);
        Assert.Equal(RtsMode.Off, c.RtuRts);
        Assert.False(c.RtuDtr);
        Assert.Equal(0, c.RtuRetries);
    }

    [Fact]
    public void Automatic_silence_keeps_the_old_floors()
    {
        var fast = RtuTiming.From(SerialSettings.Parse("8N2", baudRate: 19200));
        Assert.Equal(TimeSpan.FromMilliseconds(5), RtuLinkOptions.AutoMasterSilence(fast));
        Assert.Equal(TimeSpan.FromMilliseconds(3), RtuLinkOptions.AutoSlaveSilence(fast));
        var slow = RtuTiming.From(SerialSettings.Parse("8N1", baudRate: 1200));
        Assert.Equal(slow.T35, RtuLinkOptions.AutoMasterSilence(slow));
        Assert.Equal(slow.T35, RtuLinkOptions.AutoSlaveSilence(slow));
    }

    [Fact]
    public void Old_project_without_the_fields_loads_defaults_and_new_values_round_trip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"adv-{Guid.NewGuid():N}.modstudio");
        try
        {
            File.WriteAllText(path, """{ "Name": "Antigo", "Devices": [ { "Name": "R", "Transport": "Rtu", "PortName": "COM5" } ] }""");
            var old = ProjectFile.Load(path).Devices[0];
            Assert.Equal(RtuLinkOptions.Default, old.LinkOptions);

            var p = new ProjectFile { Name = "Novo", Devices = [new DeviceConfig
            {
                Transport = TransportKind.Rtu, RtuSilenceMs = 4.5, RtuUsbToleranceMs = 40, RtuInterRequestDelayMs = 50,
                RtuRetries = 2, RtuRts = RtsMode.Transmit, RtuDtr = true,
            }] };
            p.Save(path);
            var back = ProjectFile.Load(path).Devices[0];
            Assert.Equal(TimeSpan.FromMilliseconds(4.5), back.LinkOptions.Silence);
            Assert.Equal(TimeSpan.FromMilliseconds(40), back.LinkOptions.UsbTolerance);
            Assert.Equal(TimeSpan.FromMilliseconds(50), back.LinkOptions.InterRequestDelay);
            Assert.Equal(2, back.RtuRetries);
            Assert.Equal(RtsMode.Transmit, back.RtuRts);
            Assert.True(back.RtuDtr);
            Assert.Contains("\"Transmit\"", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    /// <summary>Mestre que dá timeout nas primeiras N transações e depois responde.</summary>
    private sealed class FlakyMaster(int failures) : IModbusMaster
    {
        public int Calls;
        public event Action<Telegram>? TelegramObserved { add { } remove { } }
        public TimeSpan ResponseTimeout { get; set; }
        public Task<MasterResult> ExecuteAsync(byte unitId, ModbusPdu request, CancellationToken ct = default)
        {
            var req = Telegram.FromTcpBytes([], DateTime.UtcNow, TelegramSource.MasterTx, PduDirection.Request);
            var status = Interlocked.Increment(ref Calls) <= failures ? MasterStatus.Timeout : MasterStatus.Ok;
            return Task.FromResult(new MasterResult { Status = status, Request = req, Errors = status == MasterStatus.Ok ? [] : ["timeout"] });
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Retries_hide_a_single_timeout_and_count_one_request()
    {
        var m = new FlakyMaster(1);
        await using var poller = new Poller(m) { Retries = 1 };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        poller.PollCompleted += _ => done.TrySetResult();
        var st = poller.Add(new PollDefinition { Address = 0, Quantity = 1, Interval = TimeSpan.FromSeconds(10) });
        poller.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, m.Calls);
        Assert.Equal(1, st.Requests);
        Assert.Equal(1, st.Successes);
        Assert.Equal(0, st.Failures);
    }

    [Fact]
    public async Task Without_retries_a_timeout_is_a_failure()
    {
        var m = new FlakyMaster(1);
        await using var poller = new Poller(m);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        poller.PollCompleted += _ => done.TrySetResult();
        var st = poller.Add(new PollDefinition { Address = 0, Quantity = 1, Interval = TimeSpan.FromSeconds(10) });
        poller.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, m.Calls);
        Assert.Equal(1, st.Failures);
        Assert.Equal(1, st.ConsecutiveFailures);
    }

    [Fact]
    public async Task Inter_request_delay_spaces_the_requests()
    {
        var link = new SerialLink();
        var timing = RtuTiming.From(SerialSettings.Parse("8N1", baudRate: 115200));
        var map = new RegisterMap();
        await using var slave = new RtuSlave(link.B, timing, new SlaveProcessor(map), "COM2");
        slave.Start();
        await using var master = new RtuMaster(link.A, timing, "COM1", options: new RtuLinkOptions { InterRequestDelay = TimeSpan.FromMilliseconds(150) });

        Assert.Equal(MasterStatus.Ok, (await master.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 1))).Status);
        var sw = Stopwatch.StartNew();
        Assert.Equal(MasterStatus.Ok, (await master.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 1))).Status);
        Assert.True(sw.ElapsedMilliseconds >= 135, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Editor_starts_with_the_defaults_and_writes_them_back()
    {
        var e = new DeviceEditorViewModel(new DeviceConfig { Name = "R", Transport = TransportKind.Rtu, PortName = "COM5", BaudRate = 19200, SerialFormat = "8N2" });
        Assert.False(e.ShowAdvanced);
        Assert.True(e.SilenceAuto);
        Assert.Equal("5.0", e.SilenceMs);
        Assert.Equal("20.0", e.UsbToleranceMs);
        Assert.Equal("0", e.InterRequestDelayMs);
        Assert.Equal("0", e.Retries);
        Assert.Equal(RtsMode.Off, e.Rts.Mode);
        Assert.False(e.Dtr);
        Assert.Contains("t3.5", e.AutoSilenceText);

        Assert.True(e.TryConfirm());
        Assert.Equal(RtuLinkOptions.Default, e.ToConfig().LinkOptions);

        e.SilenceAuto = false;
        e.SilenceMs = "4,5";
        e.Retries = "2";
        e.Rts = e.RtsChoices[2];
        Assert.True(e.TryConfirm());
        var c = e.ToConfig();
        Assert.Equal(4.5, c.RtuSilenceMs);
        Assert.Equal(2, c.RtuRetries);
        Assert.Equal(RtsMode.Transmit, c.RtuRts);

        e.Retries = "11";
        Assert.False(e.TryConfirm());

        e.RestoreAdvancedDefaultsCommand.Execute(null);
        Assert.True(e.TryConfirm());
        Assert.Equal(RtuLinkOptions.Default, e.ToConfig().LinkOptions);
        Assert.Equal(0, e.ToConfig().RtuRetries);
    }

}
