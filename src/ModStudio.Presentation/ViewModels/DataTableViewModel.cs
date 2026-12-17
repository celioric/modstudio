using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Core.Devices;
using ModStudio.Core.Master;
using ModStudio.Core.Protocol;
using ModStudio.Core.Transport;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Uma linha da tabela: um endereço lido.</summary>
public sealed partial class RegisterRowViewModel : ObservableObject
{
    public required DataTable Table { get; init; }
    public required ushort Address { get; init; }
    /// <summary>ID do escravo (Unit ID) que responde por este endereço.</summary>
    public byte UnitId { get; init; }
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _format = "";
    [ObservableProperty] private string _value = "—";
    [ObservableProperty] private string _unit = "";
    [ObservableProperty] private string _hex = "";
    [ObservableProperty] private string _changedAt = "";
    [ObservableProperty] private bool _isChanged;
    /// <summary>Faz parte de um valor de 32/64 bits que começa num endereço anterior.</summary>
    [ObservableProperty] private bool _isContinuation;
    public RegisterTag? Tag { get; set; }
    internal DateTime ChangedUtc;
    internal string? LastRaw;
}

/// <summary>Uma leitura cíclica (aba da tabela).</summary>
public sealed partial class PollTabViewModel : ObservableObject
{
    public PollTabViewModel(PollDefinition def) => Definition = def;

    public PollDefinition Definition { get; }
    public ObservableCollection<RegisterRowViewModel> Rows { get; } = [];
    public string UnitIdText => $"ID {Definition.UnitId}";
    internal void DefinitionChanged() => OnPropertyChanged(nameof(UnitIdText));

    [ObservableProperty] private string _header = "";
    [ObservableProperty] private string _tx = "0";
    [ObservableProperty] private string _errors = "0";
    [ObservableProperty] private string _lastResponse = "—";
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private bool _hasError;
    internal DateTime? LastUpdate;
    /// <summary>Últimos registradores lidos (painel de bits).</summary>
    internal ushort[]? Registers;
}

/// <summary>
/// Tela "Tabela de dados": as leituras cíclicas do device mestre selecionado, como as
/// janelas do Modbus Poll, com nome, formato e unidade por endereço.
/// </summary>
public sealed partial class DataTableViewModel : PageViewModel, IDisposable
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal
    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;
    private readonly IDisposable _timer;

    public DataTableViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs)
    {
        _ws = ws;
        _dialogs = dialogs;
        _timer = ui.StartTimer(TimeSpan.FromMilliseconds(250), () => { if (IsVisible) Update(); });
    }

    public override string Title => "Tabela de dados";

    /// <summary>O técnico pediu para ver endereços no gráfico.</summary>
    public event Action<IReadOnlyList<SeriesKey>>? SendToChartRequested;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDevice), nameof(EmptyMessage), nameof(IsOnline))]
    private Device? _device;
    public ObservableCollection<PollTabViewModel> Tabs { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTab))] private PollTabViewModel? _selectedTab;
    [ObservableProperty] private RegisterRowViewModel? _selectedRow;
    [ObservableProperty] private bool _showBits;

    /// <summary>Painel com os bits da word/dword selecionada.</summary>
    public BitsViewModel Bits { get; } = new();

    partial void OnSelectedRowChanged(RegisterRowViewModel? value) { if (ShowBits) TargetBits(); }
    partial void OnSelectedTabChanged(PollTabViewModel? value) { if (ShowBits) TargetBits(); }
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _messageIsError;

    public bool HasDevice => Device is { Config.Role: DeviceRole.Master };
    public bool HasTab => SelectedTab is not null;
    public bool IsOnline => Device?.State == ConnectionState.Online;

    // Faixa de destaque do device acima da grade.
    public string DeviceName => Device?.Config.Name ?? "";
    public string DeviceSummary => Device is { } d ? DeviceItemViewModel.Describe(d.Config) : "";
    public ConnectionState DeviceState => Device?.State ?? ConnectionState.Offline;
    public string DeviceStateText => Device is { } d
        ? DeviceItemViewModel.StateTextOf(d) + (d.State == ConnectionState.Fault && d.LastError is { Length: > 0 } e ? $" · {e}" : "")
        : "";

    private void NotifyDevice()
    {
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(DeviceName));
        OnPropertyChanged(nameof(DeviceSummary));
        OnPropertyChanged(nameof(DeviceState));
        OnPropertyChanged(nameof(DeviceStateText));
    }

    public string EmptyMessage => Device switch
    {
        null => "Selecione um device Master (Data Client) na barra lateral, ou adicione um.",
        { Config.Role: DeviceRole.Slave } => $"\"{Device.Config.Name}\" é um Slave (Data Server) simulado. Os valores dele ficam na tela Simulador de Slave (Data Server).",
        _ => "",
    };

    partial void OnDeviceChanged(Device? value) => Rebuild();

    /// <summary>Recria abas e linhas (troca de device, notação ou leitura).</summary>
    public void Rebuild()
    {
        var keepId = SelectedTab?.Definition.Id;
        Tabs.Clear();
        Subtitle = "Leituras cíclicas do device Master (Data Client)";
        NotifyDevice();
        if (HasDevice)
        {
            foreach (var p in Device!.Config.Polls) Tabs.Add(BuildTab(p));
        }
        SelectedTab = Tabs.FirstOrDefault(t => t.Definition.Id == keepId) ?? Tabs.FirstOrDefault();
        Update();
    }

    private PollTabViewModel BuildTab(PollDefinition p)
    {
        var tab = new PollTabViewModel(p);
        FillTab(tab);
        return tab;
    }

    private void FillTab(PollTabViewModel tab)
    {
        var p = tab.Definition;
        var n = _ws.Settings.AddressNotation;
        var table = PollEditorViewModel.TableOf(p.Function);
        string first = AddressFormat.Format(table, p.Address, n), last = AddressFormat.Format(table, p.Address + p.Quantity - 1, n);
        tab.Header = (string.IsNullOrWhiteSpace(p.Name) ? $"FC{(byte)p.Function:X2}" : p.Name) + $" · {first}–{last}";
        tab.Rows.Clear();
        int skip = 0;
        RegisterTag? spanning = null;
        for (int i = 0; i < p.Quantity; i++)
        {
            ushort addr = (ushort)(p.Address + i);
            var tag = Device!.Config.FindTag(table, addr);
            var row = new RegisterRowViewModel { Table = table, Address = addr, UnitId = p.UnitId, AddressText = AddressFormat.Format(table, addr, n) };
            if (skip > 0)
            {
                row.IsContinuation = true;
                row.Name = $"↳ parte de {AddressFormat.Format(table, spanning!.Address, n)}";
                row.Value = "";
                skip--;
            }
            else
            {
                row.Tag = tag;
                row.Name = tag?.Name ?? "";
                row.Unit = tag?.Unit ?? "";
                row.Format = FormatLabel(table, tag);
                if (tag is not null && tag.RegisterCount > 1) { skip = tag.RegisterCount - 1; spanning = tag; }
            }
            tab.Rows.Add(row);
        }
    }

    internal static string FormatLabel(DataTable table, RegisterTag? tag)
    {
        if (table is DataTable.Coil or DataTable.DiscreteInput) return "Bit";
        if (tag is null) return "Inteiro com sinal";
        string t = tag.Type switch
        {
            RegisterDataType.Int16 => "Inteiro com sinal", RegisterDataType.UInt16 => "Sem sinal",
            RegisterDataType.Hex16 => "Hexadecimal", RegisterDataType.Binary16 => "Binário",
            RegisterDataType.Int32 => $"Int 32 {tag.Order}", RegisterDataType.UInt32 => $"UInt 32 {tag.Order}",
            RegisterDataType.Float32 => $"Float 32 {tag.Order}", RegisterDataType.Int64 => $"Int 64 {tag.Order}",
            RegisterDataType.UInt64 => $"UInt 64 {tag.Order}", RegisterDataType.Float64 => $"Float 64 {tag.Order}",
            _ => tag.Type.ToString(),
        };
        if (tag.Scale != 1) t += $" ×{tag.Scale.ToString("G", PtBr)}";
        if (tag.Offset != 0) t += $" {(tag.Offset > 0 ? "+" : "−")}{Math.Abs(tag.Offset).ToString("G", PtBr)}";
        return t;
    }

    /// <summary>Copia os valores do poller para as linhas (timer de 250 ms com a tela visível).</summary>
    public void Update()
    {
        NotifyDevice();
        if (Device?.Poller is not { } poller) { foreach (var t in Tabs) { t.LastError = null; t.HasError = false; } return; }
        var states = poller.Polls.ToDictionary(s => s.Definition.Id);
        var now = DateTime.UtcNow;
        foreach (var tab in Tabs)
        {
            if (!states.TryGetValue(tab.Definition.Id, out var st)) continue;
            tab.Tx = st.Requests.ToString("N0", PtBr);
            tab.Errors = st.Failures.ToString("N0", PtBr);
            tab.LastResponse = st.LastResult?.ResponseTime is { } rt ? $"{rt.TotalMilliseconds.ToString("0", PtBr)} ms" : "—";
            if (st.ConfigError is { } invalid)
            {
                tab.HasError = true;
                tab.LastError = $"Leitura não enviada: {invalid}";
                continue;
            }
            tab.HasError = st.LastResult is { IsSuccess: false };
            tab.LastError = st.LastResult switch
            {
                null or { IsSuccess: true } => null,
                { Status: MasterStatus.Exception } r => r.Decoded?.Exception is { } ex ? $"Exceção {ExceptionCodeInfo.Describe((byte)ex)}" : "Exceção",
                { Status: MasterStatus.Timeout } => "Sem resposta (timeout)",
                { Status: MasterStatus.CrcError } => "Resposta com CRC errado",
                var r => r.Errors.FirstOrDefault() ?? r.Status.ToString(),
            };
            if (tab != SelectedTab || st.LastUpdate == tab.LastUpdate && tab.Rows.All(r => !r.IsChanged)) continue;
            tab.LastUpdate = st.LastUpdate;
            ApplyValues(tab, st, now);
        }
    }

    private void ApplyValues(PollTabViewModel tab, PollState st, DateTime now)
    {
        var regs = st.Registers;
        tab.Registers = regs;
        if (ShowBits) PushBitValues();
        var bits = st.Bits;
        for (int i = 0; i < tab.Rows.Count; i++)
        {
            var row = tab.Rows[i];
            string raw;
            if (row.Table is DataTable.Coil or DataTable.DiscreteInput)
            {
                if (bits is null || i >= bits.Length) continue;
                raw = bits[i] ? "1" : "0";
                row.Value = bits[i] ? "1 · ON" : "0 · OFF";
                row.Hex = raw;
            }
            else
            {
                if (regs is null || i >= regs.Length) continue;
                raw = regs[i].ToString("X4", CultureInfo.InvariantCulture);
                row.Hex = raw;
                if (!row.IsContinuation)
                {
                    int count = row.Tag?.RegisterCount ?? 1;
                    if (i + count <= regs.Length)
                    {
                        var span = regs.AsSpan(i, count);
                        row.Value = row.Tag is { } tag ? TagFormatter.Format(tag, span) : ((short)regs[i]).ToString("N0", PtBr);
                        if (count > 1) raw = string.Join(" ", span.ToArray().Select(r => r.ToString("X4", CultureInfo.InvariantCulture)));
                        row.Hex = raw;
                    }
                }
            }
            if (row.LastRaw is not null && row.LastRaw != raw) row.ChangedUtc = now;
            if (row.LastRaw != raw && st.LastUpdate is { } lu) row.ChangedAt = lu.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            row.LastRaw = raw;
            row.IsChanged = now - row.ChangedUtc < TimeSpan.FromSeconds(1.5);
        }
    }

    // ── Comandos ─────────────────────────────────────────────────────────────

    [RelayCommand]
    private void AddPoll()
    {
        if (!HasDevice) return;
        var dlg = new PollEditorViewModel(_ws.Settings.AddressNotation, Device!.Config.UnitIds.FirstOrDefault((byte)1));
        if (!_dialogs.Show(dlg)) return;
        var def = new PollDefinition();
        dlg.ApplyTo(def);
        dlg.ApplyFormatTo(def, Device.Config.Tags);
        Device.Config.Polls.Add(def);
        Device.Poller?.Add(def);
        _ws.MarkDirty();
        foreach (var t in Tabs) { t.LastUpdate = null; FillTab(t); }   // o formato pode valer em abas que já leem esses endereços
        var tab = BuildTab(def);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    [RelayCommand]
    private void EditPoll()
    {
        if (SelectedTab is not { } tab || Device is null) return;
        var dlg = new PollEditorViewModel(_ws.Settings.AddressNotation, 1, tab.Definition, Device.Config.Tags);
        if (!_dialogs.Show(dlg)) return;
        // O poller guarda a definição: troca por uma nova para ele revalidar.
        Device.Poller?.Remove(tab.Definition.Id);
        dlg.ApplyTo(tab.Definition);
        dlg.ApplyFormatTo(tab.Definition, Device.Config.Tags);
        Device.Poller?.Add(tab.Definition);
        _ws.MarkDirty();
        tab.LastUpdate = null;
        tab.DefinitionChanged();
        foreach (var t in Tabs) { t.LastUpdate = null; FillTab(t); }   // outras abas podem ver os mesmos endereços
        Update();
    }

    [RelayCommand]
    private void RemovePoll()
    {
        if (SelectedTab is not { } tab || Device is null) return;
        if (!_dialogs.Confirm("Remover leitura", $"Remover a leitura \"{tab.Header}\"?")) return;
        Device.Poller?.Remove(tab.Definition.Id);
        Device.Config.Polls.Remove(tab.Definition);
        _ws.MarkDirty();
        Tabs.Remove(tab);
        SelectedTab = Tabs.FirstOrDefault();
    }

    [RelayCommand]
    private void EditTag(RegisterRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is null || Device is null || row.IsContinuation) return;
        var dlg = new TagEditorViewModel(row.Table, row.Address, _ws.Settings.AddressNotation, Device.Config.FindTag(row.Table, row.Address));
        if (!_dialogs.Show(dlg)) return;
        Device.Config.Tags.RemoveAll(t => t.Table == row.Table && t.Address == row.Address);
        var tag = dlg.ToTag();
        if (tag.Name.Length > 0 || tag.Type != RegisterDataType.Int16 || tag.HasScaling || tag.Unit.Length > 0 || tag.Decimals is not null)
            Device.Config.Tags.Add(tag);
        _ws.MarkDirty();
        foreach (var t in Tabs) { t.LastUpdate = null; FillTab(t); }
        Update();
    }

    private static bool IsRegisterRow(RegisterRowViewModel? row) => row is { Table: DataTable.HoldingRegister or DataTable.InputRegister };

    private bool CanShowBitsFor(RegisterRowViewModel? row) => IsRegisterRow(row ?? SelectedRow);

    [RelayCommand(CanExecute = nameof(CanShowBitsFor))]
    private void ShowBitsFor(RegisterRowViewModel? row)
    {
        row ??= SelectedRow;
        if (!IsRegisterRow(row)) return;
        SelectedRow = row;
        ShowBits = true;
        TargetBits();
    }

    [RelayCommand]
    private void CloseBits() => ShowBits = false;

    private void TargetBits()
    {
        if (SelectedTab is not { } tab || !IsRegisterRow(SelectedRow)) return;
        var row = SelectedRow!;
        int i = tab.Rows.IndexOf(row);
        if (i < 0) return;
        Bits.Target(row.Table, row.Address, _ws.Settings.AddressNotation, i + 1 < tab.Rows.Count, row.Tag);
        PushBitValues();
    }

    private void PushBitValues()
    {
        if (SelectedTab is not { } tab || SelectedRow is not { } row) return;
        int i = tab.Rows.IndexOf(row);
        var regs = tab.Registers;
        ushort? Reg(int k) => regs is not null && k >= 0 && k < regs.Length ? regs[k] : null;
        Bits.SetValues(Reg(i), Reg(i + 1));
    }

    [RelayCommand]
    private async Task WriteAsync(RegisterRowViewModel? row)
    {
        row ??= SelectedRow;
        if (Device is null || !HasDevice) return;
        if (!Device.IsStarted || Device.State != ConnectionState.Online)
        {
            _dialogs.ShowInfo("Escrever valor", $"\"{Device.Config.Name}\" precisa estar online para escrever.");
            return;
        }
        var table = row?.Table ?? (SelectedTab is { } t ? PollEditorViewModel.TableOf(t.Definition.Function) : DataTable.HoldingRegister);
        if (table == DataTable.InputRegister) table = DataTable.HoldingRegister;
        if (table == DataTable.DiscreteInput) table = DataTable.Coil;
        byte unit = SelectedTab?.Definition.UnitId ?? Device.Config.UnitIds.FirstOrDefault((byte)1);
        var dlg = new WriteValueViewModel(_ws.Settings.AddressNotation, unit, table, row?.Address ?? 0, row?.Tag, row is null || row.IsContinuation ? null : row.Table is DataTable.Coil or DataTable.DiscreteInput ? row.LastRaw : row.Value.Replace(".", "", StringComparison.Ordinal));
        if (!_dialogs.Show(dlg)) return;
        try
        {
            var result = await Device.ExecuteAsync(dlg.Unit, dlg.BuildRequest());
            (Message, MessageIsError) = result.Status switch
            {
                MasterStatus.Ok        => ($"Escrita confirmada em {result.ResponseTime?.TotalMilliseconds:0} ms.", false),
                MasterStatus.Broadcast => ("Broadcast enviado (sem resposta, como manda a norma).", false),
                MasterStatus.Exception => ($"O Slave (Data Server) recusou: exceção {(result.Decoded?.Exception is { } ex ? ExceptionCodeInfo.Describe((byte)ex) : "")}.", true),
                MasterStatus.Timeout   => ("Sem resposta do Slave (Data Server): timeout.", true),
                _ => ($"Falhou: {result.Errors.FirstOrDefault() ?? result.Status.ToString()}", true),
            };
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            (Message, MessageIsError) = ($"Falhou: {e.Message}", true);
        }
    }

    [RelayCommand]
    private void SendToChart(System.Collections.IList? selection)
    {
        if (Device is null || SelectedTab is not { } tab) return;
        var rows = selection?.OfType<RegisterRowViewModel>().ToList() is { Count: > 0 } sel ? sel : tab.Rows.Where(r => !r.IsContinuation).ToList();
        var keys = rows.Where(r => !r.IsContinuation)
                       .Select(r => new SeriesKey(Device.Config.Name, tab.Definition.UnitId, r.Table, r.Address)).ToList();
        if (keys.Count > 0) SendToChartRequested?.Invoke(keys);
    }

    public void Dispose() => _timer.Dispose();
}
