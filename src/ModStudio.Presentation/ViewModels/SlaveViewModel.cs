using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Data;
using ModStudio.Core.Devices;
using ModStudio.Core.Protocol;
using ModStudio.Core.Slave;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Um endereço do mapa do escravo simulado.</summary>
public sealed partial class SlaveRowViewModel : ObservableObject
{
    public required DataTable Table { get; init; }
    public required ushort Address { get; init; }
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _simulation = "Fixo";
    [ObservableProperty] private string _lastRead = "";
    [ObservableProperty] private string _lastWrite = "";
    [ObservableProperty] private bool _writtenRecently;
    [ObservableProperty] private bool _isContinuation;
    public RegisterTag? Tag { get; set; }
    public bool IsBit => Table is DataTable.Coil or DataTable.DiscreteInput;
    internal DateTime WrittenUtc;
}

public sealed record SlaveTableOption(DataTable Table, string Label);
public sealed record SlaveLogLine(string Text, bool IsWrite, bool IsError);
public sealed record SlaveConnectionRow(string Endpoint, string Since, string Requests);
public sealed record ExceptionOption(ExceptionCode? Code, string Label);

/// <summary>
/// Tela "Simulador de escravo": o mapa de registradores do device escravo selecionado,
/// com edição de valores, simulações, comportamento sob falha e o que os mestres pedem.
/// </summary>
public sealed partial class SlaveViewModel : PageViewModel, IDisposable
{
    private const int DefaultRows = 100;
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal
    private readonly Workspace _ws;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly IDisposable _timer;
    private readonly ConcurrentQueue<Telegram> _requests = new();
    private readonly ConcurrentQueue<MapChange> _remoteWrites = new();
    private Device? _subscribed;
    private bool _loadingBehavior;

    public SlaveViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs)
    {
        _ws = ws;
        _ui = ui;
        _dialogs = dialogs;
        _selectedTable = Tables[0];
        _forcedException = Exceptions[0];
        _timer = ui.StartTimer(TimeSpan.FromMilliseconds(300), () => { if (IsVisible) Update(); });
    }

    public override string Title => "Simulador de Slave (Data Server)";

    public IReadOnlyList<SlaveTableOption> Tables { get; } =
    [
        new(DataTable.HoldingRegister, "Holding registers (4x)"), new(DataTable.InputRegister, "Input registers (3x)"),
        new(DataTable.Coil, "Coils (0x)"), new(DataTable.DiscreteInput, "Discrete inputs (1x)"),
    ];

    public IReadOnlyList<ExceptionOption> Exceptions { get; } =
    [
        new(null, "Nunca"), new(ExceptionCode.IllegalFunction, "01 Função ilegal"), new(ExceptionCode.IllegalDataAddress, "02 Endereço inválido"),
        new(ExceptionCode.IllegalDataValue, "03 Valor inválido"), new(ExceptionCode.ServerDeviceFailure, "04 Falha no Slave (Data Server)"),
        new(ExceptionCode.ServerDeviceBusy, "06 Slave (Data Server) ocupado"),
    ];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDevice), nameof(EmptyMessage), nameof(IsRtu))] private Device? _device;
    [ObservableProperty] private SlaveTableOption _selectedTable;
    public ObservableCollection<SlaveRowViewModel> Rows { get; } = [];
    [ObservableProperty] private SlaveRowViewModel? _selectedRow;
    [ObservableProperty] private string _rangesText = "";
    /// <summary>A aba aberta tem faixas cadastradas (só então "Apagar faixas" aparece).</summary>
    [ObservableProperty] private bool _hasRanges;
    public ObservableCollection<SlaveConnectionRow> Connections { get; } = [];
    public ObservableCollection<SlaveLogLine> Log { get; } = [];

    // Comportamento
    [ObservableProperty] private string _responseDelayMs = "0";
    [ObservableProperty] private string _noResponsePercent = "0";
    [ObservableProperty] private string _corruptCrcPercent = "0";
    [ObservableProperty] private ExceptionOption _forcedException;
    [ObservableProperty] private string? _behaviorError;

    public bool HasDevice => Device is { Config.Role: DeviceRole.Slave };
    public bool HasConnections => Connections.Count > 0;
    public bool IsRtu => Device?.Config.Transport == TransportKind.Rtu;
    public string EmptyMessage => Device switch
    {
        null => "Selecione um device Slave (Data Server) na barra lateral, ou adicione um com o papel \"Slave (Data Server)\".",
        { Config.Role: DeviceRole.Master } => $"\"{Device.Config.Name}\" é um Master (Data Client). As leituras dele ficam na Tabela de dados.",
        _ => "",
    };

    partial void OnDeviceChanged(Device? value)
    {
        if (_subscribed is { } old)
        {
            old.TelegramObserved -= OnTelegram;
            old.Map.Changed -= OnMapChanged;
            old.SlaveConnectionsChanged -= OnConnections;
        }
        _subscribed = HasDevice ? value : null;
        if (_subscribed is { } d)
        {
            d.TelegramObserved += OnTelegram;
            d.Map.Changed += OnMapChanged;
            d.SlaveConnectionsChanged += OnConnections;
        }
        Log.Clear();
        LoadBehavior();
        Rebuild();
        RefreshConnections();
    }

    partial void OnSelectedTableChanged(SlaveTableOption value) => Rebuild();
    [RelayCommand] private void SelectTable(SlaveTableOption t) => SelectedTable = t;

    // ── Mapa ─────────────────────────────────────────────────────────────────

    public void Rebuild()
    {
        Rows.Clear();
        Subtitle = Device is { } dv ? $"{dv.Config.Name} · {DeviceItemViewModel.Describe(dv.Config)} · IDs {string.Join(", ", dv.Config.UnitIds)}" : "";
        if (!HasDevice) { RangesText = ""; HasRanges = false; return; }
        var c = Device!.Config;
        var table = SelectedTable.Table;
        var n = _ws.Settings.AddressNotation;
        var ranges = c.SlaveRanges.Where(r => r.Table == table).OrderBy(r => r.Start).ToList();
        HasRanges = ranges.Count > 0;
        IEnumerable<int> addresses = ranges.Count > 0
            ? ranges.SelectMany(r => Enumerable.Range(r.Start, r.Count)).Distinct().Order()
            : Enumerable.Range(0, DefaultRows);
        RangesText = ranges.Count > 0
            ? "Faixas: " + string.Join("; ", ranges.Select(r => $"{AddressFormat.Format(table, r.Start, n)}–{AddressFormat.Format(table, r.Start + r.Count - 1, n)}"))
            : $"Sem faixas cadastradas: a tabela inteira responde. Mostrando os primeiros {DefaultRows} endereços.";

        int skip = 0;
        foreach (int a in addresses.Take(10000))
        {
            var addr = (ushort)a;
            var tag = c.FindTag(table, addr);
            var row = new SlaveRowViewModel { Table = table, Address = addr, AddressText = AddressFormat.Format(table, addr, n) };
            if (skip > 0) { row.IsContinuation = true; row.Name = "↳"; skip--; }
            else
            {
                row.Tag = tag;
                row.Name = tag?.Name ?? "";
                if (tag is not null && tag.RegisterCount > 1 && !row.IsBit) skip = tag.RegisterCount - 1;
            }
            row.Simulation = c.Simulations.FirstOrDefault(s => s.Table == table && s.Address == addr)?.Describe() ?? "Fixo";
            Rows.Add(row);
        }
        Update();
    }

    /// <summary>Lê o mapa e aplica o que chegou da rede (timer com a tela visível).</summary>
    public void Update()
    {
        if (!HasDevice) return;
        var d = Device!;
        var now = DateTime.UtcNow;
        var map = d.Map;
        var table = SelectedTable.Table;

        var writes = new List<MapChange>();
        while (_remoteWrites.TryDequeue(out var w)) writes.Add(w);
        var reads = new List<(DataTable T, int Start, int Count)>();
        while (_requests.TryDequeue(out var t)) LogRequest(t, reads);

        string clock = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var row in Rows)
        {
            if (writes.Any(w => w.Table == row.Table && row.Address >= w.Address && row.Address < w.Address + w.Count))
            {
                row.WrittenUtc = now;
                row.LastWrite = clock;
            }
            if (reads.Any(r => r.T == row.Table && row.Address >= r.Start && row.Address < r.Start + r.Count)) row.LastRead = clock;
            row.WrittenRecently = now - row.WrittenUtc < TimeSpan.FromSeconds(2);
            if (row.IsContinuation) { row.Value = ""; continue; }
            if (row.IsBit) { row.Value = map[table, row.Address] != 0 ? "1" : "0"; continue; }
            int count = Math.Min(row.Tag?.RegisterCount ?? 1, 65536 - row.Address);
            var regs = map.ReadRegisters(table, row.Address, count);
            row.Value = row.Tag is { } tag ? TagFormatter.Format(tag, regs) : ((short)regs[0]).ToString(CultureInfo.InvariantCulture);
        }
    }

    private void LogRequest(Telegram t, List<(DataTable, int, int)> reads)
    {
        if (t.Source != TelegramSource.SlaveRx) return;
        var info = t.Pdu is { } pdu ? PduDecoder.DecodeRequest(pdu) : null;
        var n = _ws.Settings.AddressNotation;
        var table = info is null ? null : TelegramRowViewModel.TableOf(info.Function);
        bool isWrite = info?.Function is FunctionCode.WriteSingleCoil or FunctionCode.WriteSingleRegister or FunctionCode.WriteMultipleCoils
                                       or FunctionCode.WriteMultipleRegisters or FunctionCode.MaskWriteRegister;
        if (info is { Address: { } a } && table is { } tb && !isWrite) reads.Add((tb, a, info.Quantity ?? 1));
        if (info?.Function == FunctionCode.ReadWriteMultipleRegisters && info.Address is { } ra) reads.Add((DataTable.HoldingRegister, ra, info.Quantity ?? 1));

        string what = info is null ? (t.CrcValid == false ? "quadro com CRC errado" : "quadro inválido")
            : table is { } tt && info.Address is { } ad
                ? $"{(byte)info.Function:X2} · {AddressFormat.Format(tt, ad, n)}" + (info.Function == FunctionCode.WriteSingleRegister && info.Registers is [var v] ? $" = {v}"
                    : info.Quantity is { } q ? $" ×{q}" : "")
                : $"{(byte)info.Function:X2}";
        string from = t.Channel is { } ch && ch.Contains(" · ", StringComparison.Ordinal) ? ch[(ch.IndexOf(" · ", StringComparison.Ordinal) + 3)..] : "";
        string line = $"{t.Timestamp.ToLocalTime():HH:mm:ss.fff} · ID {t.UnitId?.ToString(CultureInfo.InvariantCulture) ?? "?"} · {what}{(from.Length > 0 ? " · " + from : "")}";
        Log.Insert(0, new SlaveLogLine(line, isWrite, info is null));
        while (Log.Count > 200) Log.RemoveAt(Log.Count - 1);
    }

    private void OnTelegram(Telegram t) { if (t.Source == TelegramSource.SlaveRx) _requests.Enqueue(t); }
    private void OnMapChanged(MapChange c) { if (c.Source == MapChangeSource.Remote) _remoteWrites.Enqueue(c); }
    private void OnConnections(Device _) => _ui.Post(RefreshConnections);

    private void RefreshConnections()
    {
        Connections.Clear();
        if (Device is null) return;
        foreach (var c in Device.SlaveConnections)
            Connections.Add(new SlaveConnectionRow(c.Endpoint, c.ConnectedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                                                   Interlocked.Read(ref c.Requests).ToString("N0", PtBr)));
        OnPropertyChanged(nameof(HasConnections));
    }

    /// <summary>Edição direta do valor na grade.</summary>
    public bool SetValue(SlaveRowViewModel row, string text)
    {
        if (Device is null || row.IsContinuation) return false;
        var map = Device.Map;
        if (row.IsBit)
        {
            string s = text.Trim().ToLowerInvariant();
            bool? b = s is "1" or "on" or "true" ? true : s is "0" or "off" or "false" ? false : null;
            if (b is null) return false;
            map.WriteBits(row.Table, row.Address, [b.Value]);
        }
        else
        {
            var tag = row.Tag ?? new RegisterTag { Table = row.Table, Address = row.Address, Type = RegisterDataType.Int16 };
            if (!TagFormatter.TryParse(tag, text, out var regs) && !(tag.Type == RegisterDataType.Int16 && TryUnsigned(text, out regs))) return false;
            if (row.Address + regs.Length > 65536) return false;
            map.WriteRegisters(row.Table, row.Address, regs);
        }
        SaveInitialValues();
        Update();
        return true;
    }

    private static bool TryUnsigned(string text, out ushort[] regs)
    {
        bool ok = ushort.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v);
        regs = ok ? [v] : [];
        return ok;
    }

    /// <summary>O mapa mudou à mão: o projeto passa a ter alterações (o mapa é salvo junto).</summary>
    private void SaveInitialValues() => _ws.MarkDirty();

    // ── Comandos ─────────────────────────────────────────────────────────────

    /// <summary>Nova faixa na área de memória indicada (botão de engrenagem da aba) ou na aba aberta.</summary>
    [RelayCommand]
    private void AddRange(SlaveTableOption? table)
    {
        if (!HasDevice) return;
        if (table is not null) SelectedTable = table;
        var dlg = new RangeEditorViewModel(_ws.Settings.AddressNotation, SelectedTable.Table);
        if (!_dialogs.Show(dlg)) return;
        Device!.Config.SlaveRanges.Add(dlg.ToRange());
        dlg.ApplyFormatTo(Device.Config.Tags);
        Device.ApplySlaveSettings();
        _ws.MarkDirty();
        SelectedTable = Tables.First(t => t.Table == dlg.Table.Value);
        Rebuild();
    }

    [RelayCommand]
    private void ClearRanges()
    {
        if (!HasDevice) return;
        var table = SelectedTable.Table;
        if (!Device!.Config.SlaveRanges.Any(r => r.Table == table)) return;
        if (!_dialogs.Confirm("Faixas", $"Apagar as faixas de {SelectedTable.Label}? A tabela inteira volta a responder.")) return;
        Device.Config.SlaveRanges.RemoveAll(r => r.Table == table);
        Device.ApplySlaveSettings();
        _ws.MarkDirty();
        Rebuild();
    }

    [RelayCommand]
    private void EditTag(SlaveRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is null || !HasDevice || row.IsContinuation) return;
        var c = Device!.Config;
        var dlg = new TagEditorViewModel(row.Table, row.Address, _ws.Settings.AddressNotation, c.FindTag(row.Table, row.Address));
        if (!_dialogs.Show(dlg)) return;
        c.Tags.RemoveAll(t => t.Table == row.Table && t.Address == row.Address);
        var tag = dlg.ToTag();
        if (tag.Name.Length > 0 || tag.Type != RegisterDataType.Int16 || tag.HasScaling || tag.Unit.Length > 0 || tag.Decimals is not null) c.Tags.Add(tag);
        _ws.MarkDirty();
        Rebuild();
    }

    [RelayCommand]
    private void EditSimulation(SlaveRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is null || !HasDevice || row.IsContinuation) return;
        var c = Device!.Config;
        var dlg = new SimulationEditorViewModel(row.Table, row.Address, _ws.Settings.AddressNotation,
            c.Simulations.FirstOrDefault(s => s.Table == row.Table && s.Address == row.Address));
        if (!_dialogs.Show(dlg)) return;
        // Lista nova (o laço do device itera uma cópia; troca atômica).
        var list = c.Simulations.Where(s => !(s.Table == row.Table && s.Address == row.Address)).ToList();
        if (dlg.ToSimulation() is { } sim) list.Add(sim);
        c.Simulations = list;
        _ws.MarkDirty();
        row.Simulation = dlg.ToSimulation()?.Describe() ?? "Fixo";
    }

    private void LoadBehavior()
    {
        _loadingBehavior = true;
        var c = Device?.Config;
        ResponseDelayMs = ((int)(c?.SlaveResponseDelay.TotalMilliseconds ?? 0)).ToString(CultureInfo.InvariantCulture);
        NoResponsePercent = ((c?.SlaveNoResponseRate ?? 0) * 100).ToString("0.#", PtBr);
        CorruptCrcPercent = ((c?.SlaveCorruptCrcRate ?? 0) * 100).ToString("0.#", PtBr);
        ForcedException = Exceptions.FirstOrDefault(e => e.Code == c?.SlaveForcedException) ?? Exceptions[0];
        BehaviorError = null;
        _loadingBehavior = false;
    }

    partial void OnResponseDelayMsChanged(string value) => ApplyBehavior();
    partial void OnNoResponsePercentChanged(string value) => ApplyBehavior();
    partial void OnCorruptCrcPercentChanged(string value) => ApplyBehavior();
    partial void OnForcedExceptionChanged(ExceptionOption value) => ApplyBehavior();

    /// <summary>Vale na hora, com o escravo online.</summary>
    private void ApplyBehavior()
    {
        if (_loadingBehavior || !HasDevice) return;
        if (!int.TryParse(ResponseDelayMs, out int delay) || delay is < 0 or > 60000) { BehaviorError = "Atraso entre 0 e 60000 ms."; return; }
        if (!TagEditorViewModel.TryNum(NoResponsePercent, out var nr) || nr is < 0 or > 100) { BehaviorError = "Ignorar pedidos: 0 a 100 %."; return; }
        if (!TagEditorViewModel.TryNum(CorruptCrcPercent, out var cc) || cc is < 0 or > 100) { BehaviorError = "Corromper CRC: 0 a 100 %."; return; }
        BehaviorError = null;
        var c = Device!.Config;
        c.SlaveResponseDelay = TimeSpan.FromMilliseconds(delay);
        c.SlaveNoResponseRate = nr / 100;
        c.SlaveCorruptCrcRate = cc / 100;
        c.SlaveForcedException = ForcedException.Code;
        Device.ApplySlaveSettings();
        _ws.MarkDirty();
    }

    // ── Importar / exportar mapa ────────────────────────────────────────────

    [RelayCommand]
    private void ExportMap()
    {
        if (!HasDevice) return;
        var path = _dialogs.SaveFile("Exportar mapa", "CSV (*.csv)|*.csv", $"{Device!.Config.Name}-mapa.csv");
        if (path is null) return;
        try
        {
            using var w = new StreamWriter(path, false, new UTF8Encoding(true));
            w.WriteLine("Tabela;Endereco;Valor;Nome");
            foreach (var table in Tables.Select(t => t.Table))
            {
                var c = Device.Config;
                var ranges = c.SlaveRanges.Where(r => r.Table == table).ToList();
                IEnumerable<int> addrs = ranges.Count > 0 ? ranges.SelectMany(r => Enumerable.Range(r.Start, r.Count)).Distinct().Order()
                    : c.InitialValues.Where(v => v.Table == table).Select(v => (int)v.Address).Concat(c.Tags.Where(t => t.Table == table).Select(t => (int)t.Address)).Distinct().Order();
                foreach (int a in addrs)
                    w.WriteLine($"{TableCode(table)};{a};{Device.Map[table, (ushort)a]};{c.FindTag(table, (ushort)a)?.Name}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError("Exportar mapa", e.Message); }
    }

    /// <summary>CSV "Tabela;Endereco;Valor;Nome" (tabela: 0, 1, 3, 4 ou HR/IR/CO/DI; endereço 0-based).</summary>
    [RelayCommand]
    private void ImportMap()
    {
        if (!HasDevice) return;
        var path = _dialogs.OpenFile("Importar mapa", "CSV (*.csv;*.txt)|*.csv;*.txt|Todos os arquivos (*.*)|*.*");
        if (path is null) return;
        var c = Device!.Config;
        int n = 0, lineNo = 0;
        var errors = new List<string>();
        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                lineNo++;
                var f = raw.Split(raw.Contains(';') ? ';' : ',');
                if (f.Length < 3 || !TryTable(f[0], out var table)) { if (lineNo > 1) errors.Add($"linha {lineNo}"); continue; }
                if (!ushort.TryParse(f[1].Trim(), out var addr) || !int.TryParse(f[2].Trim(), out var val) || val is < -32768 or > 65535) { errors.Add($"linha {lineNo}"); continue; }
                Device.Map[table, addr] = unchecked((ushort)val);   // -1 vira 65535, como no registrador
                if (f.Length > 3 && f[3].Trim().Length > 0)
                {
                    var tag = c.FindTag(table, addr);
                    if (tag is null) c.Tags.Add(new RegisterTag { Table = table, Address = addr, Name = f[3].Trim() });
                    else tag.Name = f[3].Trim();
                }
                n++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dialogs.ShowError("Importar mapa", e.Message); return; }
        SaveInitialValues();
        Rebuild();
        _dialogs.ShowInfo("Importar mapa", $"{n} endereços importados." + (errors.Count > 0 ? $" Linhas ignoradas: {string.Join(", ", errors.Take(10))}{(errors.Count > 10 ? "…" : "")}." : ""));
    }

    private static string TableCode(DataTable t) => t switch { DataTable.Coil => "CO", DataTable.DiscreteInput => "DI", DataTable.InputRegister => "IR", _ => "HR" };

    private static bool TryTable(string s, out DataTable t)
    {
        (bool ok, t) = s.Trim().ToUpperInvariant() switch
        {
            "0" or "CO" or "COIL" or "0X" => (true, DataTable.Coil),
            "1" or "DI" or "1X" => (true, DataTable.DiscreteInput),
            "3" or "IR" or "3X" => (true, DataTable.InputRegister),
            "4" or "HR" or "4X" => (true, DataTable.HoldingRegister),
            _ => (false, DataTable.HoldingRegister),
        };
        return ok;
    }

    public void Dispose()
    {
        _timer.Dispose();
        Device = null;
    }
}
