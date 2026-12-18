using System.Text.Json;
using ModStudio.Core.Devices;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Item do menu "Ferramentas" (ou do rodapé) da barra lateral.</summary>
public sealed partial class NavItem : ObservableObject
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    /// <summary>Geometria de caminho (dados de Path, 24×24, traço).</summary>
    public required string Icon { get; init; }
    public required PageViewModel Page { get; init; }
    public string? Shortcut { get; init; }
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string? _badge;
}

/// <summary>
/// Janela principal: barra lateral (devices + menus), tela atual e projeto.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    public static string ProjectFilter => Strings.Main_ProjectFilter;

    private readonly Workspace _ws;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;

    public MainViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs, IFileAssociation? associations = null)
    {
        _ws = ws;
        _ui = ui;
        _dialogs = dialogs;
        Analysis   = new AnalysisViewModel(ws, ui, dialogs);
        DataTable  = new DataTableViewModel(ws, ui, dialogs);
        Charts     = new ChartsViewModel(ws, ui, dialogs);
        Slave      = new SlaveViewModel(ws, ui, dialogs);
        Capture    = new CaptureViewModel(ws, ui, dialogs);
        Statistics = new StatisticsViewModel(ws, ui);
        Settings   = new SettingsViewModel(ws, dialogs, associations);
        About      = new AboutViewModel(dialogs);

        Tools =
        [
            new() { Key = "analise",  Label = Strings.Nav_Telegrams, Page = Analysis,   Icon = "M4 6h16M4 12h10M4 18h7M18 15l3 3-3 3" },
            new() { Key = "graficos", Label = Strings.Nav_Charts,              Page = Charts,     Icon = "M3 3v18h18M7 15l4-5 3 3 5-7" },
            new() { Key = "captura",  Label = Strings.Nav_Capture,     Page = Capture,    Icon = "M12 3a9 9 0 1 0 9 9M12 7a5 5 0 1 0 5 5M12 12l7-7" },
            new() { Key = "estat",    Label = Strings.Nav_Statistics,          Page = Statistics, Icon = "M6 20V10M12 20V4M18 20v-7" },
        ];
        // Tabela de dados e Simulador abrem pelo clique no device (mestre / escravo) da barra lateral: fora do menu.
        _hidden =
        [
            new() { Key = "tabela",  Label = Strings.Table_Title,      Page = DataTable, Icon = "M3 5h18v14H3zM3 10h18M9 5v14" },
            new() { Key = "escravo", Label = Strings.Nav_Slave, Page = Slave,     Icon = "M5 4h14v6H5zM5 14h14v6H5zM9 7h.01M9 17h.01" },
        ];
        Footer =
        [
            new() { Key = "config", Label = Strings.Nav_Settings, Page = Settings, Icon = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z" },
            new() { Key = "sobre",  Label = Strings.Nav_About,         Page = About,    Icon = "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 11v5M12 8h.01" },
        ];

        ws.Devices.DevicesChanged += () => ui.Post(SyncDevices);
        ws.ProjectChanged += () => ui.Post(() => { OnPropertyChanged(nameof(WindowTitle)); OnPropertyChanged(nameof(ProjectName)); OnPropertyChanged(nameof(IsDirty)); });
        ws.StorageFailed += e => ui.Post(() => StorageWarning = UiLanguage.F(Strings.Main_StorageFailed, e.Message));
        Analysis.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnalysisViewModel.UnseenErrors))
                Tools[0].Badge = Analysis.UnseenErrors > 0 ? (Analysis.UnseenErrors > 999 ? "999+" : Analysis.UnseenErrors.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;
        };
        DataTable.SendToChartRequested += keys => { Charts.AddSeries(keys); NavigateTo("graficos"); };
        Settings.NotationChanged += () => { DataTable.Rebuild(); Slave.Rebuild(); Charts.RefreshNames(); };

        SyncDevices();
        Navigate(Tools[0]);
    }

    public Workspace Workspace => _ws;

    public AnalysisViewModel   Analysis   { get; }
    public DataTableViewModel  DataTable  { get; }
    public ChartsViewModel     Charts     { get; }
    public SlaveViewModel      Slave      { get; }
    public CaptureViewModel    Capture    { get; }
    public StatisticsViewModel Statistics { get; }
    public SettingsViewModel   Settings   { get; }
    public AboutViewModel      About      { get; }

    public IReadOnlyList<NavItem> Tools { get; }
    public IReadOnlyList<NavItem> Footer { get; }
    private readonly IReadOnlyList<NavItem> _hidden;
    private IEnumerable<NavItem> AllPages => Tools.Concat(Footer).Concat(_hidden);
    public ObservableCollection<DeviceItemViewModel> Devices { get; } = [];

    [ObservableProperty] private PageViewModel? _currentPage;
    [ObservableProperty] private DeviceItemViewModel? _selectedDevice;
    [ObservableProperty] private string? _storageWarning;

    public string ProjectName => _ws.ProjectName;
    public bool IsDirty => _ws.IsDirty;
    public string WindowTitle => $"{_ws.ProjectName}{(_ws.IsDirty ? " *" : "")} — Softenge ModStudio";
    public bool HasDevices => Devices.Count > 0;

    // ── Navegação ────────────────────────────────────────────────────────────

    [RelayCommand]
    public void Navigate(NavItem item)
    {
        if (CurrentPage == item.Page) return;
        CurrentPage?.Hide();
        foreach (var n in AllPages) n.IsActive = n == item;
        CurrentPage = item.Page;
        item.Page.Show();
    }

    public void NavigateTo(string key)
    {
        if (AllPages.FirstOrDefault(n => n.Key == key) is { } item) Navigate(item);
    }

    partial void OnSelectedDeviceChanged(DeviceItemViewModel? oldValue, DeviceItemViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        var d = newValue?.Device;
        DataTable.Device = d;
        Slave.Device = d;
        // Abre a tela que faz sentido para o papel do device, se a atual não servir.
        if (newValue is { IsMaster: true } && CurrentPage == Slave) NavigateTo("tabela");
        else if (newValue is { IsSlave: true } && CurrentPage == DataTable) NavigateTo("escravo");
    }

    [RelayCommand]
    private void SelectDevice(DeviceItemViewModel item)
    {
        SelectedDevice = item;
        // Clicar no device sempre abre a tela dele (a Tabela de dados só abre por aqui).
        NavigateTo(item.IsMaster ? "tabela" : "escravo");
    }

    private void SyncDevices()
    {
        var current = _ws.Devices.Devices;
        foreach (var vm in Devices.Where(v => !current.Contains(v.Device)).ToList())
        {
            vm.Dispose();
            Devices.Remove(vm);
        }
        for (int i = 0; i < current.Count; i++)
        {
            var existing = Devices.FirstOrDefault(v => v.Device == current[i]);
            if (existing is null) Devices.Insert(i, new DeviceItemViewModel(current[i], _ui, OnDeviceError));
            else if (Devices.IndexOf(existing) != i) Devices.Move(Devices.IndexOf(existing), i);
        }
        if (SelectedDevice is not null && !Devices.Contains(SelectedDevice)) SelectedDevice = Devices.FirstOrDefault();
        SelectedDevice ??= Devices.FirstOrDefault();
        OnPropertyChanged(nameof(HasDevices));
    }

    private void OnDeviceError(DeviceItemViewModel d, Exception e) => _dialogs.ShowError(d.Name, e.Message);

    // ── Devices ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AddDeviceAsync()
    {
        var dlg = new DeviceEditorViewModel();
        if (!_dialogs.Show(dlg)) return;
        var config = dlg.ToConfig();
        if (config.Role == DeviceRole.Slave && config.UnitIds.Count == 0) config.UnitIds = [1];
        var device = _ws.Devices.Add(config);
        _ws.MarkDirty();
        SyncDevices();
        SelectedDevice = Devices.FirstOrDefault(d => d.Device == device);
        NavigateTo(config.Role == DeviceRole.Master ? "tabela" : "escravo");
        await device.StartAsync();
    }

    [RelayCommand]
    private async Task EditDeviceAsync(DeviceItemViewModel? item)
    {
        item ??= SelectedDevice;
        if (item is null) return;
        var dlg = new DeviceEditorViewModel(item.Config);
        if (!_dialogs.Show(dlg)) return;
        bool wasOn = item.Device.IsStarted;
        if (wasOn) await item.Device.StopAsync();
        dlg.ApplyTo(item.Config);
        item.Device.ApplySlaveSettings();
        _ws.MarkDirty();
        item.Refresh();
        DataTable.Rebuild();
        Slave.Device = null;
        Slave.Device = SelectedDevice?.Device;
        if (wasOn) await item.Device.StartAsync();
    }

    [RelayCommand]
    private void DuplicateDevice(DeviceItemViewModel? item)
    {
        item ??= SelectedDevice;
        if (item is null) return;
        var copy = JsonSerializer.Deserialize<DeviceConfig>(JsonSerializer.Serialize(item.Config, ProjectFile.Json), ProjectFile.Json)!;
        copy.Id = Guid.NewGuid();
        copy.Name = item.Config.Name + Strings.Main_CopySuffix;
        foreach (var p in copy.Polls) p.Id = Guid.NewGuid();
        var d = _ws.Devices.Add(copy);
        _ws.MarkDirty();
        SyncDevices();
        SelectedDevice = Devices.FirstOrDefault(x => x.Device == d);
    }

    [RelayCommand]
    private async Task RemoveDeviceAsync(DeviceItemViewModel? item)
    {
        item ??= SelectedDevice;
        if (item is null) return;
        if (!_dialogs.Confirm(Strings.Main_RemoveDevice, UiLanguage.F(Strings.Main_RemoveDeviceAsk, item.Name))) return;
        await _ws.Devices.RemoveAsync(item.Device);
        _ws.MarkDirty();
        SyncDevices();
    }

    [RelayCommand]
    private async Task AllOfflineAsync()
    {
        foreach (var d in _ws.Devices.Devices) await d.StopAsync();
    }

    // ── Projeto ──────────────────────────────────────────────────────────────

    public IReadOnlyList<string> RecentProjects => _ws.Settings.RecentProjects.Where(File.Exists).ToList();

    /// <summary>Pergunta se salva antes de perder alterações. Falso = cancelar.</summary>
    public bool ConfirmDiscard()
    {
        if (!_ws.IsDirty) return true;
        // Fechar a pergunta (X ou Esc) cancela: nunca descarta sem um "Não" explícito.
        return _dialogs.AskYesNoCancel(Strings.Main_ProjectChanged, UiLanguage.F(Strings.Main_SaveChangesAsk, _ws.ProjectName)) switch
        {
            true => Save(),
            false => true,
            null => false,
        };
    }

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        if (!ConfirmDiscard()) return;
        await _ws.NewProjectAsync();
        SyncDevices();
    }

    [RelayCommand]
    private async Task OpenProjectAsync(string? path)
    {
        if (!ConfirmDiscard()) return;
        path ??= _dialogs.OpenFile(Strings.Main_OpenProject, ProjectFilter);
        if (path is null) return;
        await OpenPathAsync(path);
    }

    /// <summary>Abre sem perguntar (linha de comando, duplo clique no .modstudio).</summary>
    public async Task OpenPathAsync(string path)
    {
        try
        {
            await _ws.OpenProjectAsync(path);
            SyncDevices();
            OnPropertyChanged(nameof(RecentProjects));
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            _dialogs.ShowError(Strings.Main_OpenProject, UiLanguage.F(Strings.Main_OpenFailed, Path.GetFileName(path), e.Message));
        }
    }

    [RelayCommand] private void SaveProject() => Save();
    [RelayCommand] private void SaveProjectAs() => Save(forceDialog: true);

    private bool Save(bool forceDialog = false)
    {
        string? path = forceDialog ? null : _ws.ProjectPath;
        path ??= _dialogs.SaveFile(Strings.Main_SaveProject, ProjectFilter, (_ws.ProjectPath is null ? Strings.Main_DefaultProjectName : Path.GetFileNameWithoutExtension(_ws.ProjectPath)) + ".modstudio");
        if (path is null) return false;
        try
        {
            _ws.SaveProject(path);
            OnPropertyChanged(nameof(RecentProjects));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Strings.Main_SaveProject, e.Message);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Analysis.Dispose();
        DataTable.Dispose();
        Charts.Dispose();
        Slave.Dispose();
        Statistics.Dispose();
        await Capture.DisposeAsync();
        foreach (var d in Devices) d.Dispose();
    }
}
