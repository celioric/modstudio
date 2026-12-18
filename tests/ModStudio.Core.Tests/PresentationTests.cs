using System.Net;
using System.Net.Sockets;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Data;
using ModStudio.Core.Devices;
using ModStudio.Core.Master;
using ModStudio.Core.Protocol;
using ModStudio.Core.Slave;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels;
using ModStudio.Presentation.ViewModels.Dialogs;
using ModStudio.Storage;

namespace ModStudio.Core.Tests;

/// <summary>Diálogos falsos: cada teste diz o que "o técnico" preenche.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public Func<DialogViewModel, bool>? OnShow;
    public bool ConfirmAnswer = true;
    public string? NextFile;
    public List<string> Errors = [];
    public List<string> Infos = [];

    public string? OpenFile(string title, string filter) => NextFile;
    public string? SaveFile(string title, string filter, string defaultName) => NextFile;
    public bool Confirm(string title, string message) => ConfirmAnswer;
    public bool? YesNoCancelAnswer = false;
    public bool? AskYesNoCancel(string title, string message) => YesNoCancelAnswer;
    public void ShowError(string title, string message) => Errors.Add(message);
    public void ShowInfo(string title, string message) => Infos.Add(message);
    public bool Show(DialogViewModel dialog) => (OnShow?.Invoke(dialog) ?? false) && dialog.TryConfirm();
    public void OpenUrl(string url) { }
}

public class AddressAndTagTests
{
    [Theory]
    [InlineData(DataTable.HoldingRegister, 0, "40001")]
    [InlineData(DataTable.HoldingRegister, 9998, "49999")]
    [InlineData(DataTable.HoldingRegister, 9999, "410000")]
    [InlineData(DataTable.InputRegister, 9, "30010")]
    [InlineData(DataTable.Coil, 0, "00001")]
    [InlineData(DataTable.DiscreteInput, 4, "10005")]
    public void Modicon_format(DataTable t, int addr, string expected) =>
        Assert.Equal(expected, AddressFormat.Format(t, addr, AddressNotation.Modicon));

    [Theory]
    [InlineData("40001", DataTable.HoldingRegister, 0)]
    [InlineData("1", DataTable.HoldingRegister, 0)]
    [InlineData("410000", DataTable.HoldingRegister, 9999)]
    [InlineData("30010", DataTable.InputRegister, 9)]
    [InlineData("00001", DataTable.Coil, 0)]
    [InlineData("100", DataTable.HoldingRegister, 99)]
    public void Modicon_parse(string text, DataTable t, int expected)
    {
        Assert.True(AddressFormat.TryParse(text, t, AddressNotation.Modicon, out var a));
        Assert.Equal(expected, a);
    }

    [Fact]
    public void Protocol_notation_is_zero_based()
    {
        Assert.Equal("0", AddressFormat.Format(DataTable.HoldingRegister, 0, AddressNotation.Protocol));
        Assert.True(AddressFormat.TryParse("0", DataTable.HoldingRegister, AddressNotation.Protocol, out var a));
        Assert.Equal(0, a);
    }

    [Fact]
    public void Tag_formats_float_cdab_and_scaled_int()
    {
        var f = new RegisterTag { Type = RegisterDataType.Float32, Order = WordOrder.CDAB, Decimals = 1 };
        var regs = RegisterCodec.Encode(13802.4, RegisterDataType.Float32, WordOrder.CDAB);
        Assert.Equal("13802.4", TagFormatter.Format(f, regs));

        var t = new RegisterTag { Type = RegisterDataType.Int16, Scale = 0.1, Unit = "°C" };
        Assert.Equal("68.4", TagFormatter.Format(t, [684]));
        Assert.True(TagFormatter.TryParse(t, "68.4", out var raw));
        Assert.Equal(new ushort[] { 684 }, raw);
        Assert.True(TagFormatter.TryParse(t, "-0,3", out raw));
        Assert.Equal(unchecked((ushort)-3), raw[0]);
    }

    [Fact]
    public void Plain_int16_shows_signed_without_thousands_separator()
    {
        var t = new RegisterTag { Type = RegisterDataType.Int16 };
        Assert.Equal("-1", TagFormatter.Format(t, [0xFFFF]));
        Assert.Equal("1500", TagFormatter.Format(t, [1500]));
        var h = new RegisterTag { Type = RegisterDataType.Hex16 };
        Assert.True(TagFormatter.TryParse(h, "0x00FF", out var r));
        Assert.Equal(255, r[0]);
    }
}

public class SimulationTests
{
    [Fact]
    public void Compute_shapes()
    {
        var sine = new RegisterSimulation { Kind = SimulationKind.Sine, Min = 0, Max = 100, PeriodSeconds = 4 };
        Assert.Equal(50, RegisterSimulator.Compute(sine, 0, 0, () => 0), 6);
        Assert.Equal(100, RegisterSimulator.Compute(sine, 1, 0, () => 0), 6);
        var ramp = new RegisterSimulation { Kind = SimulationKind.Ramp, Min = 10, Max = 20, PeriodSeconds = 10 };
        Assert.Equal(15, RegisterSimulator.Compute(ramp, 5, 0, () => 0), 6);
        var counter = new RegisterSimulation { Kind = SimulationKind.Counter, Min = 0, Max = 2, PeriodSeconds = 1 };
        Assert.Equal([0.0, 1, 2, 0], new[] { 0.5, 1.5, 2.5, 3.5 }.Select(t => RegisterSimulator.Compute(counter, t, 0, () => 0)));
        var rnd = new RegisterSimulation { Kind = SimulationKind.Random, Min = 100, Max = 200 };
        Assert.Equal(150, RegisterSimulator.Compute(rnd, 0, 0, () => 0.5), 6);
    }

    [Fact]
    public void Step_writes_map_and_bits()
    {
        var map = new RegisterMap();
        var sim = new RegisterSimulator(map);
        sim.Step([
            new RegisterSimulation { Table = DataTable.HoldingRegister, Address = 5, Kind = SimulationKind.Ramp, Min = 0, Max = 1000, PeriodSeconds = 10 },
            new RegisterSimulation { Table = DataTable.Coil, Address = 1, Kind = SimulationKind.Square, Min = 0, Max = 1, PeriodSeconds = 2 },
        ], 3.5);
        Assert.Equal(350, map[DataTable.HoldingRegister, 5]);
        Assert.Equal(0, map[DataTable.Coil, 1]);   // segunda metade do período: baixo
    }
}

public class PresentationTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static async Task Until(Func<bool> cond, ImmediateDispatcher ui, int ms = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("Condição não atingida.");
            ui.TickAll();
            await Task.Delay(50);
        }
    }

    private static (Workspace Ws, ImmediateDispatcher Ui, FakeDialogs Dialogs, MainViewModel Main) Create(string? settingsPath = null)
    {
        var settings = AppSettings.Load(settingsPath ?? Path.Combine(Path.GetTempPath(), $"ms-settings-{Guid.NewGuid():N}.json"));
        var store = new CaptureStore(Path.Combine(Path.GetTempPath(), $"ms-test-{Guid.NewGuid():N}.db"), deleteOnDispose: true);
        var ws = new Workspace(settings, store);
        var ui = new ImmediateDispatcher();
        var dialogs = new FakeDialogs();
        return (ws, ui, dialogs, new MainViewModel(ws, ui, dialogs));
    }

    [Fact]
    public async Task Gear_next_to_a_memory_area_adds_a_range_there()
    {
        var (ws, ui, dialogs, main) = Create();
        await using var _ = ws;
        await using var __ = main;
        dialogs.OnShow = d =>
        {
            var e = (DeviceEditorViewModel)d;
            e.Name = "Escravo"; e.IsMaster = false; e.IsRtu = false; e.Host = "127.0.0.1"; e.Port = FreePort().ToString(); e.UnitIds = "1";
            return true;
        };
        await main.AddDeviceCommand.ExecuteAsync(null);
        Assert.Equal(DataTable.HoldingRegister, main.Slave.SelectedTable.Table);
        Assert.False(main.Slave.HasRanges);           // sem faixas, "Apagar faixas" fica escondido

        DataTable? offered = null;
        dialogs.OnShow = d => { var r = (RangeEditorViewModel)d; offered = r.Table.Value; r.Start = "30001"; r.Count = "5"; return true; };
        main.Slave.AddRangeCommand.Execute(main.Slave.Tables.First(t => t.Table == DataTable.InputRegister));

        Assert.Equal(DataTable.InputRegister, offered);
        Assert.Equal(DataTable.InputRegister, main.Slave.SelectedTable.Table);
        var range = Assert.Single(main.Devices.Single().Config.SlaveRanges);
        Assert.Equal(new AddressRange(DataTable.InputRegister, 0, 5), range);
        Assert.True(main.Slave.HasRanges);

        main.Slave.ClearRangesCommand.Execute(null);
        Assert.Empty(main.Devices.Single().Config.SlaveRanges);
        Assert.False(main.Slave.HasRanges);

        // Faixa com formato: Float32 CDAB em 4 registradores = 2 valores.
        dialogs.OnShow = d =>
        {
            var r = (RangeEditorViewModel)d;
            r.Start = "40001"; r.Count = "3";
            r.Format = r.Formats.First(f => f.Value == RegisterDataType.Float32);
            Assert.False(r.TryConfirm());                     // 3 não é múltiplo de 2
            Assert.Contains("múltipla de 2", r.Error);
            r.Count = "4";
            Assert.Null(r.Error);                             // corrigiu: o aviso some na hora
            r.Order = r.Orders.First(o => o.Value == WordOrder.CDAB);
            return true;
        };
        main.Slave.AddRangeCommand.Execute(main.Slave.Tables.First(t => t.Table == DataTable.HoldingRegister));
        var tags = main.Devices.Single().Config.Tags.Where(t => t.Table == DataTable.HoldingRegister).OrderBy(t => t.Address).ToList();
        Assert.Equal(new ushort[] { 0, 2 }, tags.Select(t => t.Address).ToArray());
        Assert.All(tags, t => { Assert.Equal(RegisterDataType.Float32, t.Type); Assert.Equal(WordOrder.CDAB, t.Order); });
    }

    [Fact]
    public async Task Clicking_the_selected_master_returns_to_its_table()
    {
        var (ws, ui, dialogs, main) = Create();
        await using var _ = ws;
        await using var __ = main;
        dialogs.OnShow = d =>
        {
            var e = (DeviceEditorViewModel)d;
            e.Name = "CLP"; e.IsMaster = true; e.IsRtu = false; e.Host = "127.0.0.1"; e.Port = FreePort().ToString(); e.UnitIds = "1";
            return true;
        };
        await main.AddDeviceCommand.ExecuteAsync(null);
        var master = main.Devices.Single();
        Assert.Same(main.DataTable, main.CurrentPage);

        main.NavigateTo("escravo");                  // Simulador aberto pelo menu, mestre ainda selecionado
        main.SelectDeviceCommand.Execute(master);
        Assert.Same(main.DataTable, main.CurrentPage);
    }

    [Fact]
    public async Task Master_and_slave_in_the_same_project_end_to_end()
    {
        var (ws, ui, dialogs, main) = Create();
        await using var _ = ws;
        await using var __ = main;
        int port = FreePort();

        // 1. Adiciona um escravo TCP pelo diálogo, como o técnico faria.
        dialogs.OnShow = d =>
        {
            var e = (DeviceEditorViewModel)d;
            e.Name = "Medidor simulado"; e.IsMaster = false; e.IsRtu = false; e.Host = "127.0.0.1"; e.Port = port.ToString(); e.UnitIds = "1";
            return true;
        };
        await main.AddDeviceCommand.ExecuteAsync(null);
        var slave = main.Devices.Single();
        Assert.Same(main.Slave, main.CurrentPage);
        await Until(() => slave.State == ConnectionState.Online, ui);

        // Valor digitado no simulador, com tag de escala.
        slave.Config.Tags.Add(new RegisterTag { Table = DataTable.HoldingRegister, Address = 2, Name = "Temperatura", Scale = 0.1, Unit = "°C" });
        main.Slave.Rebuild();
        var row = main.Slave.Rows.Single(r => r.Address == 2);
        Assert.True(main.Slave.SetValue(row, "68,4"));
        Assert.Equal(684, slave.Device.Map[DataTable.HoldingRegister, 2]);
        Assert.True(ws.IsDirty);

        // 2. Adiciona o mestre e uma leitura cíclica.
        dialogs.OnShow = d =>
        {
            var e = (DeviceEditorViewModel)d;
            e.Name = "CLP"; e.IsMaster = true; e.IsRtu = false; e.Host = "127.0.0.1"; e.Port = port.ToString(); e.UnitIds = "1";
            return true;
        };
        await main.AddDeviceCommand.ExecuteAsync(null);
        var master = main.Devices.Single(d => d.IsMaster);
        Assert.Same(main.DataTable, main.CurrentPage);
        master.Config.Tags.Add(new RegisterTag { Table = DataTable.HoldingRegister, Address = 2, Name = "Temperatura", Scale = 0.1, Unit = "°C" });

        dialogs.OnShow = d =>
        {
            var p = (PollEditorViewModel)d;
            p.Address = "40001"; p.Quantity = "10"; p.IntervalMs = "100";
            return true;
        };
        main.DataTable.AddPollCommand.Execute(null);
        Assert.Single(master.Config.Polls);
        await Until(() => master.State == ConnectionState.Online, ui);
        await Until(() => main.DataTable.SelectedTab!.Rows.Single(r => r.Address == 2).Value == "68.4", ui);
        Assert.Equal("Temperatura", main.DataTable.SelectedTab!.Rows.Single(r => r.Address == 2).Name);
        // Device em destaque acima da grade, com o ID do escravo na faixa e em cada linha (a aba não repete o ID).
        Assert.Equal("CLP", main.DataTable.DeviceName);
        Assert.Equal(ConnectionState.Online, main.DataTable.DeviceState);
        Assert.StartsWith("Online", main.DataTable.DeviceStateText);
        Assert.Equal("ID 1", main.DataTable.SelectedTab!.UnitIdText);
        Assert.DoesNotContain("ID", main.DataTable.SelectedTab!.Header);
        Assert.All(main.DataTable.SelectedTab!.Rows, r => Assert.Equal(1, r.UnitId));

        // 3. Escrita pelo mestre chega ao escravo.
        dialogs.OnShow = d => { ((WriteValueViewModel)d).Value = "70,0"; return true; };
        await main.DataTable.WriteCommand.ExecuteAsync(main.DataTable.SelectedTab!.Rows.Single(r => r.Address == 2));
        Assert.False(main.DataTable.MessageIsError, main.DataTable.Message);
        Assert.Equal(700, slave.Device.Map[DataTable.HoldingRegister, 2]);

        // 4. Análise vê as transações dos dois lados, sem erros.
        main.NavigateTo("analise");
        await Until(() => main.Analysis.TotalCount >= 8, ui);
        Assert.Equal(0, main.Analysis.ErrorCount);
        Assert.True(main.Analysis.OkTransactions > 0);
        Assert.Equal(0, main.Analysis.FailedTransactions);
        Assert.Equal("100.0%", main.Analysis.OkPercentText);
        Assert.Equal("0.0%", main.Analysis.ErrorPercentText);
        Assert.Contains(main.Analysis.Rows, r => r.Channel == "CLP" && r.Status == "OK");
        Assert.Contains(main.Analysis.Rows, r => r.Channel.StartsWith("Medidor simulado · ", StringComparison.Ordinal));
        main.Analysis.SelectedQuickFilter = main.Analysis.QuickFilters[1];
        Assert.Empty(main.Analysis.Rows);
        main.Analysis.SelectedQuickFilter = main.Analysis.QuickFilters[0];
        main.Analysis.FilterText = "canal=CLP fc=6";
        Assert.All(main.Analysis.Rows, r => Assert.Equal("CLP", r.Channel));
        Assert.Contains(main.Analysis.Rows, r => r.Function.StartsWith("06 ", StringComparison.Ordinal));
        main.Analysis.FilterText = "";
        main.Analysis.Selected = main.Analysis.Rows.First(r => r.IsRequest);
        Assert.Contains(main.Analysis.Detail!.Bytes, b => b.Role == ByteRole.Function);

        // 5. Gráfico: a série do mestre tem pontos com a escala da tag.
        main.DataTable.SendToChartCommand.Execute(null);
        Assert.Same(main.Charts, main.CurrentPage);
        var serie = main.Charts.Series.Single(s => s.Key.Address == 2);
        Assert.Equal("Temperatura", serie.Name);
        await Until(() => main.Charts.Load(serie).Values.LastOrDefault() == 70.0, ui);

        // 6. Escravo forçado a responder exceção: o mestre entra em "Online" (exceção é resposta) e a análise conta erro.
        main.SelectedDevice = slave;
        main.NavigateTo("escravo");
        main.Slave.ForcedException = main.Slave.Exceptions.First(e => e.Code == ExceptionCode.ServerDeviceBusy);
        await Until(() => main.Analysis.ErrorCount > 0, ui);
        await Until(() => main.Analysis.FailedTransactions > 0, ui);
        Assert.True(main.Analysis.HasFailures);
        Assert.True(main.Tools[0].Badge is not null);
        main.Slave.ForcedException = main.Slave.Exceptions[0];

        // 7. Projeto salvo e reaberto.
        string path = Path.Combine(Path.GetTempPath(), $"ms-{Guid.NewGuid():N}.modstudio");
        try
        {
            dialogs.NextFile = path;
            main.SaveProjectAsCommand.Execute(null);
            Assert.False(ws.IsDirty);
            await main.NewProjectCommand.ExecuteAsync(null);
            Assert.Empty(main.Devices);
            await main.OpenProjectCommand.ExecuteAsync(path);
            Assert.Equal(2, main.Devices.Count);
            var reopened = main.Devices.Single(d => d.IsMaster).Config;
            Assert.Single(reopened.Polls);
            Assert.Equal("Temperatura", reopened.FindTag(DataTable.HoldingRegister, 2)!.Name);
            var slaveCfg = main.Devices.Single(d => d.IsSlave);
            Assert.Equal(700, slaveCfg.Device.Map[DataTable.HoldingRegister, 2]);
            Assert.All(main.Devices, d => Assert.Equal(ConnectionState.Offline, d.State));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Slave_ranges_answer_exception_outside_and_simulation_runs()
    {
        var (ws, ui, dialogs, main) = Create();
        await using var _ = ws;
        await using var __ = main;
        int port = FreePort();
        var cfg = new DeviceConfig { Name = "Esc", Role = DeviceRole.Slave, Host = "127.0.0.1", Port = port, UnitIds = [1] };
        cfg.SlaveRanges.Add(new AddressRange(DataTable.HoldingRegister, 0, 10));
        cfg.Simulations.Add(new RegisterSimulation { Table = DataTable.HoldingRegister, Address = 0, Kind = SimulationKind.Counter, Min = 0, Max = 1000, PeriodSeconds = 0.1 });
        var dev = ws.Devices.Add(cfg);
        await dev.StartAsync();
        main.SelectedDevice = main.Devices.Single();
        main.NavigateTo("escravo");
        Assert.Equal(10, main.Slave.Rows.Count);
        await Until(() => dev.Map[DataTable.HoldingRegister, 0] > 2, ui);

        await using var m = new Core.Transport.TcpMaster();
        await m.ConnectAsync("127.0.0.1", port);
        var ok = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(0, 10));
        Assert.Equal(Core.Transport.MasterStatus.Ok, ok.Status);
        var bad = await m.ExecuteAsync(1, PduBuilder.ReadHoldingRegisters(5, 10));
        Assert.Equal(Core.Transport.MasterStatus.Exception, bad.Status);

        await Until(() => main.Slave.Log.Count >= 2, ui);
        Assert.NotEmpty(main.Slave.Connections);
        await Until(() => main.Slave.Rows[0].LastRead.Length > 0, ui);
    }

    [Fact]
    public void Device_editor_validates()
    {
        var e = new DeviceEditorViewModel { Name = "X", IsMaster = true, IsRtu = false, Host = "10.0.0.1", Port = "70000" };
        Assert.False(e.TryConfirm());
        e.Port = "502";
        e.UnitIds = "1, 2";
        Assert.False(e.TryConfirm());   // mestre: um ID só
        e.UnitIds = "3";
        Assert.True(e.TryConfirm());
        var c = e.ToConfig();
        Assert.Equal([(byte)3], c.UnitIds);

        var s = new DeviceEditorViewModel { Name = "S", IsMaster = false, IsRtu = false, Host = "0.0.0.0", Port = "1502", UnitIds = "1-3, 7" };
        Assert.True(s.TryConfirm());
        Assert.Equal([(byte)1, 2, 3, 7], s.ToConfig().UnitIds);
    }

    [Fact]
    public void Write_dialog_builds_pdus()
    {
        var w = new WriteValueViewModel(AddressNotation.Modicon, 1, DataTable.HoldingRegister, 9,
            new RegisterTag { Type = RegisterDataType.Float32, Order = WordOrder.CDAB }, null) { Value = "1,5" };
        Assert.True(w.TryConfirm());
        var pdu = w.BuildRequest();
        Assert.Equal(FunctionCode.WriteMultipleRegisters, pdu.Function);
        var info = PduDecoder.DecodeRequest(pdu);
        Assert.Equal((ushort)9, info.Address!.Value);
        Assert.Equal(RegisterCodec.Encode(1.5, RegisterDataType.Float32, WordOrder.CDAB), info.Registers);

        var single = new WriteValueViewModel(AddressNotation.Modicon, 1, DataTable.HoldingRegister, 0, null, null) { Value = "1;2" };
        Assert.False(single.TryConfirm());   // 06 só escreve um
        var coil = new WriteValueViewModel(AddressNotation.Modicon, 1, DataTable.Coil, 3, null, null) { Value = "on" };
        Assert.True(coil.TryConfirm());
        Assert.Equal(FunctionCode.WriteSingleCoil, coil.BuildRequest().Function);
    }
}

public class ChartsTests
{
    private static (Workspace Ws, ChartsViewModel Vm, FakeDialogs Dialogs, DateTime Start) Create()
    {
        var settings = AppSettings.Load(Path.Combine(Path.GetTempPath(), $"ms-settings-{Guid.NewGuid():N}.json"));
        var store = new CaptureStore(Path.Combine(Path.GetTempPath(), $"ms-chart-{Guid.NewGuid():N}.db"), deleteOnDispose: true);
        var ws = new Workspace(settings, store);
        // 10 minutos de amostras, uma por segundo: valor = segundo (0..599); endereço 1 = −segundo.
        var now0 = DateTime.UtcNow.AddMinutes(-10);
        var start = new DateTime(now0.Ticks - now0.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var samples = new List<ValueSample>();
        for (int i = 0; i < 600; i++)
        {
            samples.Add(new ValueSample(start.AddSeconds(i), "CLP", 1, DataTable.HoldingRegister, 0, (ushort)i));
            samples.Add(new ValueSample(start.AddSeconds(i), "CLP", 1, DataTable.HoldingRegister, 1, (ushort)(i * 2)));
        }
        store.AddSamples(samples);
        var dialogs = new FakeDialogs();
        var vm = new ChartsViewModel(ws, new ImmediateDispatcher(), dialogs);
        var now = start.AddSeconds(599).ToLocalTime();
        vm.Clock = () => now;
        vm.AddSeries([new SeriesKey("CLP", 1, DataTable.HoldingRegister, 0), new SeriesKey("CLP", 1, DataTable.HoldingRegister, 1)]);
        return (ws, vm, dialogs, start.ToLocalTime());
    }

    [Fact]
    public async Task Time_base_presets_and_window_navigation()
    {
        var (ws, vm, _, start) = Create();
        await using var _ws = ws;
        var s = vm.Series[0];

        // Ao vivo, 5 min: Atual é o último, Mín/Máx do trecho visível.
        Assert.True(vm.IsLive);
        Assert.Equal(TimeSpan.FromMinutes(5), vm.ViewTo - vm.ViewFrom);
        Assert.Equal("599", s.LastValue);
        Assert.Equal("299", s.Min);
        Assert.Equal("599", s.Max);

        // Base de tempo: 2 min pelo campo, 1 min pelo atalho.
        vm.WindowValue = 2;
        Assert.Equal(TimeSpan.FromMinutes(2), vm.ViewTo - vm.ViewFrom);
        Assert.Equal("479", s.Min);
        vm.SetPresetCommand.Execute("1 min");
        Assert.Equal("min", vm.WindowUnit);
        Assert.Equal(TimeSpan.FromMinutes(1), vm.ViewTo - vm.ViewFrom);
        vm.WindowUnit = "s";
        vm.WindowValue = 30;
        Assert.Equal(TimeSpan.FromSeconds(30), vm.ViewTo - vm.ViewFrom);

        // ◄ recua uma janela e pausa; ► volta e, ao alcançar o presente, retoma o ao vivo.
        vm.StepBackCommand.Execute(null);
        Assert.False(vm.IsLive);
        Assert.Equal("569", s.Max);   // janela anterior: 539..569 s
        Assert.Equal("539", s.Min);
        vm.StepForwardCommand.Execute(null);
        Assert.True(vm.IsLive);

        // Período De/Até pelo diálogo.
        var from = start.AddSeconds(100);
        var to = start.AddSeconds(200);
        var dlg = new PeriodPickerViewModel(from, to);
        Assert.True(dlg.TryConfirm());
        vm.SetPeriod(dlg.FromValue, dlg.ToValue);
        Assert.False(vm.IsLive);
        Assert.Equal("100", s.Min);
        Assert.Equal("200", s.Max);
        Assert.Equal("150", s.Mean);
        Assert.Equal("599", s.LastValue);   // Atual é a última leitura, não o fim do trecho mostrado

        // Tudo: o período inteiro gravado.
        vm.ShowAllCommand.Execute(null);
        Assert.Equal("0", s.Min);
        Assert.Equal("599", s.Max);

        // Encaixar volta ao vivo.
        vm.FitCommand.Execute(null);
        Assert.True(vm.IsLive);
    }

    [Fact]
    public async Task Reading_cursors_delta_and_invert()
    {
        var (ws, vm, _, start) = Create();
        await using var _ws = ws;
        var a = vm.Series[0];
        var b = vm.Series[1];

        vm.SetCursors(start.AddSeconds(400), start.AddSeconds(450.4));
        Assert.True(vm.CursorsVisible);
        Assert.Equal("400", a.Cursor1);
        Assert.Equal("450", a.Cursor2);       // amostra mais próxima
        Assert.Equal("50", a.Delta);
        Assert.Equal("100", b.Delta);
        Assert.Contains("Δt 50.4 s", vm.CursorTimeText);

        // ×(−1): inverte leituras, cursores e estatísticas.
        a.Invert = true;
        Assert.Equal("-400", a.Cursor1);
        Assert.Equal("-50", a.Delta);
        Assert.Equal("-599", a.LastValue);
        Assert.Equal("-599", a.Min);

        // Zoom/arrasto da tela: pausa e recarrega se sair do que está carregado.
        vm.SetView(start.AddSeconds(10), start.AddSeconds(20));
        Assert.False(vm.IsLive);
        Assert.Equal("-20", a.Min);
        Assert.Equal("-10", a.Max);
        Assert.Equal("-599", a.LastValue);

        vm.SetCursors(null, null);
        Assert.False(vm.CursorsVisible);
        Assert.Equal("—", a.Cursor1);
        Assert.Equal("", vm.CursorTimeText);
    }

    [Theory]
    [InlineData("15/12/2026 10:00:00", "15/12/2026 11:00", null)]
    [InlineData("15/12/2026 11:00", "15/12/2026 10:00", "O fim precisa ser depois do início.")]
    [InlineData("ontem", "15/12/2026 10:00", "Início inválido. Use dd/mm/aaaa hh:mm:ss.")]
    [InlineData("01/10/2026 10:00", "15/12/2026 10:00", "Período máximo de 31 dias.")]
    public void Period_dialog_validation(string from, string to, string? error)
    {
        var d = new PeriodPickerViewModel(DateTime.Now.AddHours(-1), DateTime.Now) { From = from, To = to };
        Assert.Equal(error is null, d.TryConfirm());
        Assert.Equal(error, d.Error);
    }

    [Fact]
    public void Span_format()
    {
        Assert.Equal("2.4 s", ChartsViewModel.FormatSpan(TimeSpan.FromSeconds(2.4)));
        Assert.Equal("1m 38s", ChartsViewModel.FormatSpan(TimeSpan.FromSeconds(98)));
        Assert.Equal("1h 05m", ChartsViewModel.FormatSpan(TimeSpan.FromMinutes(65)));
    }
}

public class AppPathsTests
{
    [Fact]
    public void Portable_keeps_data_next_to_the_exe()
    {
        var dir = Directory.CreateTempSubdirectory("ms-portable-").FullName;
        try
        {
            // Instalado: pastas do usuário.
            Assert.Same(AppPaths.Installed, AppPaths.Resolve(dir, singleFile: false));

            // Arquivo único (versão portátil): tudo em ModStudio-dados ao lado do .exe.
            var p = AppPaths.Resolve(dir, singleFile: true);
            Assert.True(p.IsPortable);
            Assert.Equal(Path.Combine(dir, "ModStudio-dados", "settings.json"), p.SettingsFile);
            Assert.StartsWith(Path.Combine(dir, "ModStudio-dados"), p.TempDirectory);

            // Marcador modstudio.portable também liga o modo portátil na versão em pasta.
            File.WriteAllText(Path.Combine(dir, AppPaths.PortableMarker), "");
            Assert.True(AppPaths.Resolve(dir, singleFile: false).IsPortable);

            // Configuração gravada e relida na pasta portátil; base temporária idem.
            var s = AppSettings.Load(p.SettingsFile);
            s.TcpServerPorts = "502, 1502";
            s.Save();
            Assert.Equal("502, 1502", AppSettings.Load(p.SettingsFile).TcpServerPorts);
            using (var store = CaptureStore.CreateTemporary(p.TempDirectory))
                Assert.Single(Directory.GetFiles(p.TempDirectory, "*.db"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class TempStoreCleanupTests
{
    [Fact]
    public void Orphan_session_databases_are_removed_on_start()
    {
        var dir = Directory.CreateTempSubdirectory("ms-orphans-").FullName;
        try
        {
            // Sessão de um processo que não existe mais (PID impossível) e a do processo atual.
            string orphan = Path.Combine(dir, "sessao-20261215-181554-999999999.db");
            File.WriteAllText(orphan, "");
            File.WriteAllText(orphan + "-wal", "");
            File.WriteAllText(orphan + "-shm", "");
            using var store = CaptureStore.CreateTemporary(dir);
            Assert.False(File.Exists(orphan));
            Assert.False(File.Exists(orphan + "-wal"));
            Assert.Single(Directory.GetFiles(dir, "sessao-*.db"));   // só a desta sessão

            // Uma segunda janela aberta ao mesmo tempo não apaga a base da primeira.
            Thread.Sleep(5);
            using var second = CaptureStore.CreateTemporary(dir);
            Assert.Equal(2, Directory.GetFiles(dir, "sessao-*.db").Length);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

internal sealed class FakeAssociation(string current) : IFileAssociation
{
    public string? Registered;
    public int Registrations;
    public string CurrentExe { get; } = current;
    public string? RegisteredExe() => Registered;
    public void Register() { Registered = CurrentExe; Registrations++; }
    public void Unregister() => Registered = null;
}

public class FileAssociationTests
{
    [Theory]
    [InlineData("\"C:\\Ferramentas\\ModStudio v1\\ModStudio.exe\" \"%1\"", "C:\\Ferramentas\\ModStudio v1\\ModStudio.exe")]
    [InlineData("C:\\ModStudio.exe \"%1\"", "C:\\ModStudio.exe")]
    [InlineData("C:\\ModStudio.exe", "C:\\ModStudio.exe")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Exe_from_command(string? command, string? expected) =>
        Assert.Equal(expected, FileAssociation.ExeFromCommand(command));

    [Fact]
    public void Command_round_trip() =>
        Assert.Equal(@"D:\pen drive\ModStudio.exe", FileAssociation.ExeFromCommand(FileAssociation.CommandFor(@"D:\pen drive\ModStudio.exe")));

    private static (SettingsViewModel Vm, FakeAssociation Assoc, string Exe) Create(string? registered)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ms-assoc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "ModStudio.exe");
        File.WriteAllText(exe, "");
        var assoc = new FakeAssociation(exe) { Registered = registered };
        var settings = AppSettings.Load(Path.Combine(dir, "settings.json"));
        var ws = new Workspace(settings, new CaptureStore(Path.Combine(dir, "t.db"), deleteOnDispose: true));
        return (new SettingsViewModel(ws, new FakeDialogs(), assoc), assoc, exe);
    }

    [Fact]
    public void Associate_and_remove()
    {
        var (vm, assoc, exe) = Create(null);
        Assert.True(vm.AssociationAvailable);
        Assert.False(vm.AssociatedHere);
        Assert.Contains("ainda não abrem", vm.AssociationText);

        vm.AssociateCommand.Execute(null);
        Assert.Equal(exe, assoc.Registered);
        Assert.True(vm.AssociatedHere);

        vm.RemoveAssociationCommand.Execute(null);
        Assert.Null(assoc.Registered);
        Assert.False(vm.AssociatedHere);
    }

    [Fact]
    public void Moved_exe_is_repaired_on_start()
    {
        var (vm, assoc, exe) = Create(@"Z:\nao-existe\ModStudio.exe");
        Assert.Contains("não existe mais", vm.AssociationText);
        Assert.True(vm.RepairStaleAssociation());
        Assert.Equal(exe, assoc.Registered);
        Assert.True(vm.AssociatedHere);
    }

    [Fact]
    public void Another_existing_copy_is_left_alone()
    {
        string other = Path.Combine(Path.GetTempPath(), $"ms-outro-{Guid.NewGuid():N}.exe");
        File.WriteAllText(other, "");
        try
        {
            var (vm, assoc, _) = Create(other);
            Assert.False(vm.RepairStaleAssociation());
            Assert.Equal(0, assoc.Registrations);
            Assert.Contains("outra cópia", vm.AssociationText);
        }
        finally { File.Delete(other); }
    }

    [Fact]
    public void Without_association_service_nothing_shows() =>
        Assert.False(new SettingsViewModel(new Workspace(AppSettings.Load(Path.Combine(Path.GetTempPath(), $"ms-{Guid.NewGuid():N}.json")),
            new CaptureStore(Path.Combine(Path.GetTempPath(), $"ms-{Guid.NewGuid():N}.db"), deleteOnDispose: true)), new FakeDialogs()).AssociationAvailable);
}

public class CaptureListTests
{
    private static Telegram Tg(TelegramSource source, PduDirection dir, long seq) => Telegram.FromRtuBytes(
        dir == PduDirection.Request ? [0x0A, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0xB1] : [0x0A, 0x03, 0x02, 0x00, 0x2E, 0x1C, 0x5A],
        DateTime.UtcNow, source, dir, sequence: seq);

    [Fact]
    public void Sniffer_telegrams_go_to_the_capture_list_not_to_analysis()
    {
        var settings = AppSettings.Load(Path.Combine(Path.GetTempPath(), $"ms-{Guid.NewGuid():N}.json"));
        var ws = new Workspace(settings, new CaptureStore(Path.Combine(Path.GetTempPath(), $"ms-{Guid.NewGuid():N}.db"), deleteOnDispose: true));
        var ui = new ImmediateDispatcher();
        var dialogs = new FakeDialogs();
        var main = new MainViewModel(ws, ui, dialogs);

        ws.Feed(Tg(TelegramSource.Captured, PduDirection.Request, 1) with { Channel = "COM3" });
        ws.Feed(Tg(TelegramSource.Captured, PduDirection.Response, 2) with { Channel = "COM3" });
        ws.Feed(Tg(TelegramSource.MasterTx, PduDirection.Request, 3) with { Channel = "CLP" });
        ws.Feed(Tg(TelegramSource.MasterRx, PduDirection.Response, 4) with { Channel = "CLP" });
        main.Analysis.Flush();
        main.Capture.Telegrams.Flush();

        Assert.Equal(2, main.Capture.Telegrams.TotalCount);
        Assert.All(main.Capture.Telegrams.Rows, r => Assert.Equal("COM3", r.Channel));
        Assert.Equal(2, main.Analysis.TotalCount);
        Assert.All(main.Analysis.Rows, r => Assert.Equal("CLP", r.Channel));
        Assert.True(main.Capture.Telegrams.CanImport);
        Assert.False(main.Analysis.CanImport);

        // Limpar a captura não mexe na Análise.
        main.Capture.Telegrams.ClearCommand.Execute(null);
        Assert.Equal(0, main.Capture.Telegrams.TotalCount);
        Assert.Equal(2, main.Analysis.TotalCount);
    }
}

public class AddressRetargetTests
{
    [Theory]
    [InlineData("40011", DataTable.HoldingRegister, DataTable.InputRegister, "30011")]
    [InlineData("40001", DataTable.HoldingRegister, DataTable.Coil, "00001")]
    [InlineData("30005", DataTable.InputRegister, DataTable.DiscreteInput, "10005")]
    [InlineData("410000", DataTable.HoldingRegister, DataTable.InputRegister, "310000")]
    [InlineData("abc", DataTable.HoldingRegister, DataTable.InputRegister, "abc")]
    public void Modicon_prefix_follows_the_table(string text, DataTable from, DataTable to, string expected) =>
        Assert.Equal(expected, AddressFormat.Retarget(text, from, to, AddressNotation.Modicon));

    [Fact]
    public void Protocol_notation_is_left_alone() =>
        Assert.Equal("10", AddressFormat.Retarget("10", DataTable.HoldingRegister, DataTable.Coil, AddressNotation.Protocol));

    [Fact]
    public void Poll_editor_changes_the_address_with_the_function()
    {
        var vm = new PollEditorViewModel(AddressNotation.Modicon, 1);
        vm.Address = "40011";
        vm.Function = vm.Functions.First(f => f.Value == FunctionCode.ReadInputRegisters);
        Assert.Equal("30011", vm.Address);
        vm.Function = vm.Functions.First(f => f.Value == FunctionCode.ReadDiscreteInputs);
        Assert.Equal("10011", vm.Address);
        vm.Function = vm.Functions.First(f => f.Value == FunctionCode.ReadCoils);
        Assert.Equal("00011", vm.Address);
    }
}

public class ThemeSettingTests
{
    [Fact]
    public void Default_is_auto_and_choice_is_saved_and_announced()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ms-theme-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "settings.json");
        var ws = new Workspace(AppSettings.Load(file), new CaptureStore(Path.Combine(dir, "t.db"), deleteOnDispose: true));
        var vm = new SettingsViewModel(ws, new FakeDialogs());
        Assert.True(vm.ThemeAuto);

        var announced = new List<AppTheme>();
        vm.ThemeChanged += announced.Add;
        vm.ThemeDark = true;
        vm.ThemeDark = true; // sem mudança, sem novo aviso
        Assert.Equal(new[] { AppTheme.Dark }, announced);
        Assert.False(vm.ThemeAuto);
        Assert.False(vm.ThemeLight);
        Assert.Equal(AppTheme.Dark, AppSettings.Load(file).Theme);
        Assert.StartsWith("Salvo às", vm.SavedText);

        vm.ThemeLight = true;
        Assert.Equal(AppTheme.Light, AppSettings.Load(file).Theme);
        Assert.Contains("\"Light\"", File.ReadAllText(file));
    }

    [Fact]
    public async Task Every_change_is_saved_without_a_save_button()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ms-auto-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "settings.json");
        var ws = new Workspace(AppSettings.Load(file), new CaptureStore(Path.Combine(dir, "t.db"), deleteOnDispose: true));
        var dialogs = new FakeDialogs();
        var vm = new SettingsViewModel(ws, dialogs);
        Assert.Null(vm.SavedText);

        int notation = 0;
        vm.NotationChanged += () => notation++;
        vm.Protocol = true;
        Assert.Equal(AddressNotation.Protocol, AppSettings.Load(file).AddressNotation);
        Assert.Equal(1, notation);
        Assert.StartsWith("Salvo às", vm.SavedText);

        vm.MaxTelegrams = "50000";
        vm.RetentionMinutes = "30";
        vm.ServerPorts = "502, 1502";
        var back = AppSettings.Load(file);
        Assert.Equal(50000, back.MaxTelegramsInMemory);
        Assert.Equal(30, back.RetentionMinutes);
        Assert.Equal("502, 1502", back.TcpServerPorts);

        // Inválido: avisa e não grava.
        vm.MaxTelegrams = "12";
        Assert.NotNull(vm.Message);
        Assert.Equal(50000, AppSettings.Load(file).MaxTelegramsInMemory);

        // Timeout da análise pergunta; "não" volta o valor gravado.
        int before = ws.Settings.AnalyzerTimeoutMs;
        dialogs.ConfirmAnswer = false;
        vm.TimeoutMs = (before + 100).ToString();
        await Task.Delay(50);
        Assert.Equal(before.ToString(), vm.TimeoutMs);
        Assert.Equal(before, AppSettings.Load(file).AnalyzerTimeoutMs);
        dialogs.ConfirmAnswer = true;
        vm.TimeoutMs = (before + 100).ToString();
        await Task.Delay(200);
        Assert.Equal(before + 100, AppSettings.Load(file).AnalyzerTimeoutMs);
    }
}

public class PollFormatTests
{
    private static PollDefinition Holding(ushort addr, ushort qty) =>
        new() { UnitId = 1, Function = FunctionCode.ReadHoldingRegisters, Address = addr, Quantity = qty };

    [Fact]
    public void New_poll_applies_float_to_every_value_and_keeps_names()
    {
        var tags = new List<RegisterTag>
        {
            new() { Table = DataTable.HoldingRegister, Address = 0, Name = "Tensão", Unit = "V" },
            new() { Table = DataTable.HoldingRegister, Address = 1, Name = "vira 2ª parte" },
        };
        var vm = new PollEditorViewModel(AddressNotation.Modicon, 1) { Quantity = "4" };
        Assert.True(vm.IsRegister);
        vm.Format = vm.Formats.First(f => f.Value == RegisterDataType.Float32);
        vm.Order = vm.Orders.First(o => o.Value == WordOrder.CDAB);
        Assert.True(vm.UsesOrder);
        Assert.True(vm.TryConfirm());
        var p = new PollDefinition();
        vm.ApplyTo(p);
        vm.ApplyFormatTo(p, tags);

        Assert.Equal(new ushort[] { 0, 2 }, tags.Select(t => t.Address).Order());
        Assert.All(tags, t => { Assert.Equal(RegisterDataType.Float32, t.Type); Assert.Equal(WordOrder.CDAB, t.Order); });
        Assert.Equal("Tensão", tags.Single(t => t.Address == 0).Name);
        Assert.Equal("V", tags.Single(t => t.Address == 0).Unit);
    }

    [Fact]
    public void Odd_quantity_with_32_bits_is_refused()
    {
        var vm = new PollEditorViewModel(AddressNotation.Modicon, 1) { Quantity = "3" };
        vm.Format = vm.Formats.First(f => f.Value == RegisterDataType.UInt32);
        Assert.False(vm.TryConfirm());
        Assert.Contains("múltipla de 2", vm.Error);
    }

    [Fact]
    public void Edit_shows_current_format_or_mixed_and_mixed_keeps_tags()
    {
        var p = Holding(10, 4);
        var tags = new List<RegisterTag>
        {
            new() { Table = DataTable.HoldingRegister, Address = 10, Type = RegisterDataType.Hex16 },
            new() { Table = DataTable.HoldingRegister, Address = 11, Type = RegisterDataType.Hex16 },
            new() { Table = DataTable.HoldingRegister, Address = 12, Type = RegisterDataType.Hex16 },
            new() { Table = DataTable.HoldingRegister, Address = 13, Type = RegisterDataType.Hex16 },
        };
        var same = new PollEditorViewModel(AddressNotation.Modicon, 1, p, tags);
        Assert.Equal(RegisterDataType.Hex16, same.Format.Value);

        tags[3].Type = RegisterDataType.Binary16;
        var mixed = new PollEditorViewModel(AddressNotation.Modicon, 1, p, tags);
        Assert.Null(mixed.Format.Value);
        mixed.ApplyFormatTo(p, tags);
        Assert.Equal(RegisterDataType.Binary16, tags[3].Type);

        // Voltar a "inteiro com sinal" sem nome nem escala apaga os tags (é o padrão).
        same.Format = same.Formats.First(f => f.Value == RegisterDataType.Int16);
        same.ApplyFormatTo(p, tags);
        Assert.Empty(tags);
    }

    [Fact]
    public void Coils_have_no_format()
    {
        var vm = new PollEditorViewModel(AddressNotation.Modicon, 1);
        vm.Function = vm.Functions.First(f => f.Value == FunctionCode.ReadCoils);
        Assert.False(vm.IsRegister);
        var tags = new List<RegisterTag>();
        var p = new PollDefinition(); vm.ApplyTo(p); vm.ApplyFormatTo(p, tags);
        Assert.Empty(tags);
    }
}

public class DiscardPromptTests
{
    [Theory]
    [InlineData(null, false)]   // X / Esc / Cancelar: não fecha
    [InlineData(false, true)]   // Não: descarta e segue
    public void Closing_the_save_prompt_never_discards(bool? answer, bool proceeds)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ms-discard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var ws = new Workspace(AppSettings.Load(Path.Combine(dir, "s.json")), new CaptureStore(Path.Combine(dir, "t.db"), deleteOnDispose: true));
        var dialogs = new FakeDialogs { YesNoCancelAnswer = answer };
        var main = new MainViewModel(ws, new ImmediateDispatcher(), dialogs);
        ws.MarkDirty();
        Assert.Equal(proceeds, main.ConfirmDiscard());
    }

    [Fact]
    public void Huge_and_tiny_floats_use_scientific_notation()
    {
        var tag = new RegisterTag { Type = RegisterDataType.Float32 };
        Assert.Equal("3.403E+38", TagFormatter.Format(tag, RegisterCodec.Encode(3.4028235e38, RegisterDataType.Float32, WordOrder.ABCD)));
        Assert.Equal("98.65", TagFormatter.Format(tag, RegisterCodec.Encode(98.65, RegisterDataType.Float32, WordOrder.ABCD)));
        Assert.Equal("1.5E-8", TagFormatter.Format(tag, RegisterCodec.Encode(1.5e-8, RegisterDataType.Float32, WordOrder.ABCD)));
    }
}

public class BitsPanelTests
{
    private static string Bits(IEnumerable<BitCell> cells) => string.Concat(cells.Select(c => c.Text));

    [Fact]
    public void Word_shows_16_bits_msb_first()
    {
        var b = new BitsViewModel();
        b.Target(DataTable.HoldingRegister, 0, AddressNotation.Modicon, hasNext: true, tag: null);
        Assert.Equal(new string('·', 16), Bits(b.Low));
        b.SetValues(0x8005, 0x1234);
        Assert.False(b.IsDword);
        Assert.Equal("1000000000000101", Bits(b.Low));
        Assert.Equal("0x8005", b.HexText);
        Assert.Equal("32773", b.UnsignedText);
        Assert.Equal("-32763", b.SignedText.Replace('\u2212', '-'));
        Assert.Equal("40001", b.Title);
    }

    [Fact]
    public void Dword_joins_with_next_register_and_can_swap_words()
    {
        var b = new BitsViewModel();
        b.Target(DataTable.HoldingRegister, 0, AddressNotation.Modicon, hasNext: true, tag: null);
        b.SetValues(0x0001, 0x8000);
        b.IsDword = true;
        Assert.Equal("0x00018000", b.HexText);
        Assert.Equal("0000000000000001", Bits(b.High));
        Assert.Equal("1000000000000000", Bits(b.Low));
        Assert.Equal("40001–40002", b.Title);
        b.SwapWords = true;
        Assert.Equal("0x80000001", b.HexText);
    }

    [Fact]
    public void Opens_as_dword_for_32_bit_tags_and_falls_back_at_the_end_of_the_poll()
    {
        var b = new BitsViewModel();
        var tag = new RegisterTag { Type = RegisterDataType.Float32, Order = WordOrder.CDAB };
        b.Target(DataTable.HoldingRegister, 0, AddressNotation.Modicon, hasNext: true, tag);
        Assert.True(b.IsDword);
        Assert.True(b.SwapWords);
        b.Target(DataTable.HoldingRegister, 9, AddressNotation.Modicon, hasNext: false, tag: null);
        Assert.False(b.IsDword);
        Assert.False(b.CanDword);
        // De um float CDAB para uma linha de 16 bits: volta a word, sem troca.
        b.Target(DataTable.HoldingRegister, 0, AddressNotation.Modicon, hasNext: true, tag);
        b.Target(DataTable.HoldingRegister, 2, AddressNotation.Modicon, hasNext: true, tag: null);
        Assert.False(b.IsDword);
        Assert.False(b.SwapWords);
    }
}

public class NavigationMenuTests
{
    [Fact]
    public void Data_table_is_not_in_the_menu_but_still_opens()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ms-nav-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var ws = new Workspace(AppSettings.Load(Path.Combine(dir, "s.json")), new CaptureStore(Path.Combine(dir, "t.db"), deleteOnDispose: true));
        var main = new MainViewModel(ws, new ImmediateDispatcher(), new FakeDialogs());
        Assert.DoesNotContain(main.Tools, n => n.Key is "tabela" or "escravo");
        main.NavigateTo("tabela");
        Assert.Same(main.DataTable, main.CurrentPage);
        Assert.All(main.Tools, n => Assert.False(n.IsActive));
        main.NavigateTo("escravo");
        Assert.Same(main.Slave, main.CurrentPage);
        main.NavigateTo("graficos");
        Assert.Same(main.Charts, main.CurrentPage);
    }
}

public class TagRangeTests
{
    [Fact]
    public void Range_is_saved_in_the_project_file()
    {
        string path = Path.Combine(Path.GetTempPath(), $"proj-{Guid.NewGuid():N}.modstudio");
        try
        {
            var p = new ProjectFile
            {
                Devices = [new DeviceConfig { Name = "Gerador", Tags = [new RegisterTag { Address = 10, Name = "Potência", Unit = "kW", Min = -50, Max = 150 }, new RegisterTag { Address = 11 }] }],
            };
            p.Save(path);
            var tags = ProjectFile.Load(path).Devices[0].Tags;
            Assert.Equal(-50, tags[0].Min);
            Assert.Equal(150, tags[0].Max);
            Assert.Null(tags[1].Min);
            Assert.Null(tags[1].Max);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Tag_editor_reads_validates_and_writes_the_range()
    {
        var vm = new TagEditorViewModel(DataTable.HoldingRegister, 10, AddressNotation.Protocol,
            new RegisterTag { Address = 10, Min = 0, Max = 12.5 });
        Assert.Equal("0", vm.Min);
        Assert.Equal("12.5", vm.Max);

        vm.Min = "20";
        Assert.False(vm.TryConfirm());
        vm.Min = "abc";
        Assert.False(vm.TryConfirm());
        vm.Min = "";
        vm.Max = "13,5";                       // vírgula também vale
        Assert.True(vm.TryConfirm());
        var t = vm.ToTag();
        Assert.Null(t.Min);
        Assert.Equal(13.5, t.Max);
    }

    private static ChartSeriesViewModel S(double? min, double? max, bool invert = false) =>
        new() { Key = new SeriesKey("c", 1, DataTable.HoldingRegister, 0), Tag = new RegisterTag { Min = min, Max = max }, Invert = invert };

    [Fact]
    public void Axis_range_fixes_a_side_only_when_every_series_defines_it()
    {
        Assert.Equal((0d, 150d), ChartSeriesViewModel.AxisRange([S(0, 150)]));
        Assert.Equal((-10d, 200d), ChartSeriesViewModel.AxisRange([S(0, 150), S(-10, 200)]));
        Assert.Equal(((double?)0, (double?)null), ChartSeriesViewModel.AxisRange([S(0, 150), S(0, null)]));
        Assert.Equal(((double?)null, (double?)null), ChartSeriesViewModel.AxisRange([S(0, 150), new ChartSeriesViewModel { Key = new SeriesKey("c", 1, DataTable.HoldingRegister, 1) }]));
        Assert.Equal((-150d, 0d), ChartSeriesViewModel.AxisRange([S(0, 150, invert: true)]));
    }
}

public class TagRangeOnlyTests
{
    [Fact]
    public void A_tag_with_only_a_range_is_not_default()
    {
        Assert.True(new RegisterTag().IsDefault);
        Assert.False(new RegisterTag { Min = 0 }.IsDefault);
        Assert.False(new RegisterTag { Max = 50 }.IsDefault);
    }
}
