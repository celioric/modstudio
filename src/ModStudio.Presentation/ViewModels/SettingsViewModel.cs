using System.Globalization;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Tela "Configurações".</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;

    public SettingsViewModel(Workspace ws, IDialogService dialogs)
    {
        _ws = ws;
        _dialogs = dialogs;
        Load();
    }

    public override string Title => "Configurações";

    /// <summary>Endereços mudaram de notação (as telas abertas se redesenham).</summary>
    public event Action? NotationChanged;

    [ObservableProperty] private bool _modicon;
    [ObservableProperty] private string _timeoutMs = "";
    [ObservableProperty] private string _slowMs = "";
    [ObservableProperty] private string _maxTelegrams = "";
    [ObservableProperty] private string _retentionMinutes = "";
    [ObservableProperty] private string _serverPorts = "";
    [ObservableProperty] private string? _message;

    public bool Protocol { get => !Modicon; set => Modicon = !value; }
    partial void OnModiconChanged(bool value) => OnPropertyChanged(nameof(Protocol));

    public string DatabasePath => _ws.Store.Path;
    public string SettingsPath => _ws.Settings.FilePath ?? "";

    protected override void OnShown() { Load(); Message = null; }

    private void Load()
    {
        var s = _ws.Settings;
        Modicon = s.AddressNotation == AddressNotation.Modicon;
        TimeoutMs = s.AnalyzerTimeoutMs.ToString(CultureInfo.InvariantCulture);
        SlowMs = s.SlowResponseMs.ToString(CultureInfo.InvariantCulture);
        MaxTelegrams = s.MaxTelegramsInMemory.ToString(CultureInfo.InvariantCulture);
        RetentionMinutes = s.RetentionMinutes.ToString(CultureInfo.InvariantCulture);
        ServerPorts = s.TcpServerPorts;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!int.TryParse(TimeoutMs, out int to) || to is < 10 or > 60000) { Message = "Timeout da análise entre 10 e 60000 ms."; return; }
        if (!int.TryParse(SlowMs, out int slow) || slow is < 0 or > 60000) { Message = "Resposta lenta entre 0 (desligado) e 60000 ms."; return; }
        if (!int.TryParse(MaxTelegrams, out int max) || max is < 1000 or > 2_000_000) { Message = "Telegramas na lista entre 1.000 e 2.000.000."; return; }
        if (!int.TryParse(RetentionMinutes, out int ret) || ret is < 0 or > 100_000) { Message = "Histórico dos gráficos: minutos, ou 0 para guardar tudo."; return; }

        var s = _ws.Settings;
        var notation = Modicon ? AddressNotation.Modicon : AddressNotation.Protocol;
        bool analyzerChanged = s.AnalyzerTimeoutMs != to || s.SlowResponseMs != slow;
        if (analyzerChanged && !_dialogs.Confirm("Configurações", "Mudar o timeout ou a resposta lenta reinicia a análise (a lista atual é apagada). Continuar?")) return;

        bool notationChanged = s.AddressNotation != notation;
        s.AddressNotation = notation;
        s.AnalyzerTimeoutMs = to;
        s.SlowResponseMs = slow;
        s.MaxTelegramsInMemory = max;
        s.RetentionMinutes = ret;
        s.TcpServerPorts = ServerPorts;
        s.Save();
        if (analyzerChanged) await _ws.ApplySettingsAsync();
        if (notationChanged) NotationChanged?.Invoke();
        Message = "Configurações salvas.";
    }
}
