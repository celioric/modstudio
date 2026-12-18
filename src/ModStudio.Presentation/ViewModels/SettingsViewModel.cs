using System.Globalization;
using ModStudio.Core.Localization;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Tela "Configurações".</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;

    private readonly IFileAssociation? _assoc;

    public SettingsViewModel(Workspace ws, IDialogService dialogs, IFileAssociation? associations = null)
    {
        _ws = ws;
        _dialogs = dialogs;
        _assoc = associations;
        Load();
        LoadAssociation();
    }

    public override string Title => Strings.Settings_Title;

    /// <summary>Endereços mudaram de notação (as telas abertas se redesenham).</summary>
    public event Action? NotationChanged;

    /// <summary>Tema escolhido (vale na hora, sem precisar de "Salvar").</summary>
    public event Action<AppTheme>? ThemeChanged;

    // ── Tema ─────────────────────────────────────────────────────────────────

    public AppTheme Theme
    {
        get => _ws.Settings.Theme;
        set
        {
            if (_ws.Settings.Theme == value) return;
            _ws.Settings.Theme = value;
            Saved();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThemeAuto)); OnPropertyChanged(nameof(ThemeLight)); OnPropertyChanged(nameof(ThemeDark));
            ThemeChanged?.Invoke(value);
        }
    }
    // ── Idioma (vale ao reabrir) ───────────────────────────────────────────────

    /// <summary>Idioma escolhido: a tela oferece reabrir o programa para aplicar.</summary>
    public event Action<AppLanguage>? LanguageChanged;

    public AppLanguage Language
    {
        get => _ws.Settings.Language;
        set
        {
            if (_ws.Settings.Language == value) return;
            _ws.Settings.Language = value;
            Saved();
            OnPropertyChanged();
            OnPropertyChanged(nameof(LanguageAuto)); OnPropertyChanged(nameof(LanguagePortuguese));
            OnPropertyChanged(nameof(LanguageEnglish)); OnPropertyChanged(nameof(LanguageSpanish));
            LanguageChanged?.Invoke(value);
        }
    }
    public bool LanguageAuto       { get => Language == AppLanguage.Auto;       set { if (value) Language = AppLanguage.Auto; } }
    public bool LanguagePortuguese { get => Language == AppLanguage.Portuguese; set { if (value) Language = AppLanguage.Portuguese; } }
    public bool LanguageEnglish    { get => Language == AppLanguage.English;    set { if (value) Language = AppLanguage.English; } }
    public bool LanguageSpanish    { get => Language == AppLanguage.Spanish;    set { if (value) Language = AppLanguage.Spanish; } }

    public bool ThemeAuto  { get => Theme == AppTheme.Auto;  set { if (value) Theme = AppTheme.Auto; } }
    public bool ThemeLight { get => Theme == AppTheme.Light; set { if (value) Theme = AppTheme.Light; } }
    public bool ThemeDark  { get => Theme == AppTheme.Dark;  set { if (value) Theme = AppTheme.Dark; } }

    [ObservableProperty] private bool _modicon;
    [ObservableProperty] private string _timeoutMs = "";
    [ObservableProperty] private string _slowMs = "";
    [ObservableProperty] private string _maxTelegrams = "";
    [ObservableProperty] private string _retentionMinutes = "";
    [ObservableProperty] private string _serverPorts = "";
    [ObservableProperty] private string? _message;
    /// <summary>"Salvo às 18:20:05": confirmação discreta no lugar do antigo botão Salvar.</summary>
    [ObservableProperty] private string? _savedText;

    public bool Protocol { get => !Modicon; set => Modicon = !value; }

    // ── Salvamento automático ────────────────────────────────────────────────
    // Cada campo grava sozinho quando muda (a tela tira o foco/Enter dos campos de texto).
    // Valor inválido não grava: a mensagem explica e o arquivo fica com o último válido.

    private bool _loading;

    partial void OnModiconChanged(bool value)
    {
        OnPropertyChanged(nameof(Protocol));
        if (_loading) return;
        var notation = value ? AddressNotation.Modicon : AddressNotation.Protocol;
        if (_ws.Settings.AddressNotation == notation) return;
        _ws.Settings.AddressNotation = notation;
        Saved();
        NotationChanged?.Invoke();
    }

    partial void OnMaxTelegramsChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out int max) || max is < 1000 or > 2_000_000) { Message = Strings.Settings_ErrMaxTelegrams; return; }
        if (_ws.Settings.MaxTelegramsInMemory != max) { _ws.Settings.MaxTelegramsInMemory = max; Saved(); } else Message = null;
    }

    partial void OnRetentionMinutesChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out int ret) || ret is < 0 or > 100_000) { Message = Strings.Settings_ErrRetention; return; }
        if (_ws.Settings.RetentionMinutes != ret) { _ws.Settings.RetentionMinutes = ret; Saved(); } else Message = null;
    }

    partial void OnServerPortsChanged(string value)
    {
        if (_loading) return;
        if (_ws.Settings.TcpServerPorts != value) { _ws.Settings.TcpServerPorts = value; Saved(); }
    }

    partial void OnTimeoutMsChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out int to) || to is < 10 or > 60000) { Message = Strings.Settings_ErrTimeout; return; }
        _ = ApplyAnalyzerAsync(to, _ws.Settings.SlowResponseMs);
    }

    partial void OnSlowMsChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out int slow) || slow is < 0 or > 60000) { Message = Strings.Settings_ErrSlow; return; }
        _ = ApplyAnalyzerAsync(_ws.Settings.AnalyzerTimeoutMs, slow);
    }

    /// <summary>Timeout e resposta lenta reiniciam a análise: pergunta antes; se não, volta o valor.</summary>
    private async Task ApplyAnalyzerAsync(int timeout, int slow)
    {
        var s = _ws.Settings;
        if (s.AnalyzerTimeoutMs == timeout && s.SlowResponseMs == slow) { Message = null; return; }
        if (!_dialogs.Confirm(Strings.Settings_Title, Strings.Settings_ConfirmRestartAnalysis))
        {
            Load();
            Message = null;
            return;
        }
        s.AnalyzerTimeoutMs = timeout;
        s.SlowResponseMs = slow;
        Saved();
        await _ws.ApplySettingsAsync();
    }

    private void Saved()
    {
        _ws.Settings.Save();
        Message = null;
        SavedText = UiLanguage.F(Strings.Settings_SavedAt, DateTime.Now.ToString("HH:mm:ss"));
    }

    public string DatabasePath => _ws.Store.Path;
    public string SettingsPath => _ws.Settings.FilePath ?? "";

    protected override void OnShown() { Load(); LoadAssociation(); Message = null; SavedText = null; }

    // ── Arquivos .modstudio (duplo clique) ────────────────────────────────

    /// <summary>Falso quando o app não sabe mexer na associação (testes, outro sistema).</summary>
    public bool AssociationAvailable => _assoc is not null;
    [ObservableProperty] private bool _associatedHere;
    [ObservableProperty] private string _associationText = "";

    private void LoadAssociation()
    {
        if (_assoc is null) return;
        string? exe = _assoc.RegisteredExe();
        AssociatedHere = FileAssociation.SamePath(exe, _assoc.CurrentExe);
        AssociationText = exe is null
            ? Strings.Settings_AssocNone
            : AssociatedHere
                ? Strings.Settings_AssocHere
                : File.Exists(exe)
                    ? UiLanguage.F(Strings.Settings_AssocOther, exe)
                    : UiLanguage.F(Strings.Settings_AssocMissing, exe);
    }

    [RelayCommand]
    private void Associate()
    {
        if (_assoc is null) return;
        try
        {
            _assoc.Register();
            Message = Strings.Settings_AssocDone;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _dialogs.ShowError(Strings.Settings_AssocTitle, UiLanguage.F(Strings.Settings_AssocWriteError, e.Message));
        }
        LoadAssociation();
    }

    [RelayCommand]
    private void RemoveAssociation()
    {
        if (_assoc is null) return;
        try
        {
            _assoc.Unregister();
            Message = Strings.Settings_AssocRemoved;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _dialogs.ShowError(Strings.Settings_AssocTitle, UiLanguage.F(Strings.Settings_AssocRemoveError, e.Message));
        }
        LoadAssociation();
    }

    /// <summary>
    /// Na abertura: se a associação aponta para um ModStudio que foi movido ou apagado (comum na
    /// versão portátil), passa a apontar para este. Não mexe em associação com outra cópia que existe.
    /// </summary>
    public bool RepairStaleAssociation()
    {
        if (_assoc is null) return false;
        try
        {
            string? exe = _assoc.RegisteredExe();
            if (exe is null || File.Exists(exe) || FileAssociation.SamePath(exe, _assoc.CurrentExe)) return false;
            _assoc.Register();
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
        finally { LoadAssociation(); }
    }

    private void Load()
    {
        _loading = true;
        try { LoadFields(); }
        finally { _loading = false; }
    }

    private void LoadFields()
    {
        var s = _ws.Settings;
        Modicon = s.AddressNotation == AddressNotation.Modicon;
        TimeoutMs = s.AnalyzerTimeoutMs.ToString(CultureInfo.InvariantCulture);
        SlowMs = s.SlowResponseMs.ToString(CultureInfo.InvariantCulture);
        MaxTelegrams = s.MaxTelegramsInMemory.ToString(CultureInfo.InvariantCulture);
        RetentionMinutes = s.RetentionMinutes.ToString(CultureInfo.InvariantCulture);
        ServerPorts = s.TcpServerPorts;
    }
}
