using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using ModStudio.App.Services;
using ModStudio.Core.Localization;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App;

public partial class App : Application
{
    /// <summary>Tempo mínimo de splash, para não piscar em máquinas rápidas.</summary>
    private static readonly TimeSpan MinimumSplash = TimeSpan.FromMilliseconds(1800);

    private Workspace? _workspace;
    private static AppPaths _paths = AppPaths.Installed;

    /// <summary>Pastas de dados: do usuário (instalado) ou ao lado do .exe (portátil).</summary>
    public static AppPaths Paths => _paths;
    private MainViewModel? _main;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Idioma do Windows, lido antes de trocarmos a cultura da thread (vale para "Automático").
        var windowsLanguage = CultureInfo.CurrentUICulture;

        DispatcherUnhandledException += OnUnhandled;

        // Versão portátil = executável em arquivo único: não há ModStudio.dll solto ao lado do .exe.
        _paths = AppPaths.Resolve(AppContext.BaseDirectory, singleFile: !File.Exists(Path.Combine(AppContext.BaseDirectory, "ModStudio.dll")));

        // As preferências vêm antes da splash: o idioma vale desde o primeiro texto.
        var settings = AppSettings.Load(_paths.SettingsFile);
        UiLanguage.Apply(settings.Language, windowsLanguage);

        // Textos no idioma escolhido; números com ponto decimal e datas dd/MM/aaaa (NumberCulture) em todos.
        var culture = ModStudio.Core.Data.NumberCulture.Value;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = UiLanguage.Culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = UiLanguage.Culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        var splash = new SplashWindow(MinimumSplash);
        splash.Show();
        var started = DateTime.UtcNow;

        try
        {
            splash.SetStatus(Strings.Splash_TempDb, 0.45);
            _workspace = await Task.Run(() => new Workspace(settings, tempDirectory: _paths.TempDirectory));

            splash.SetStatus(Strings.Splash_Ui, 0.7);
            ThemeManager.Initialize(settings.Theme);
            var dialogs = new DialogService();
            _main = new MainViewModel(_workspace, new WpfDispatcher(Dispatcher), dialogs, new RegistryFileAssociation());
            _main.Settings.ThemeChanged += ThemeManager.Set;
            _main.Settings.LanguageChanged += _ => OfferRestart(dialogs);
            // Portátil movido de pasta: a associação do .modstudio passa a apontar para este .exe.
            _main.Settings.RepairStaleAssociation();
            _main.About.DataLocation = _paths.IsPortable
                ? UiLanguage.F(Strings.About_DataPortable, Path.GetDirectoryName(_paths.SettingsFile))
                : UiLanguage.F(Strings.About_DataInstalled, Path.GetDirectoryName(_paths.SettingsFile));

            var project = e.Args.FirstOrDefault(a => a.EndsWith(".modstudio", StringComparison.OrdinalIgnoreCase) && File.Exists(a));
            if (project is not null)
            {
                splash.SetStatus(UiLanguage.F(Strings.Splash_Opening, Path.GetFileName(project)), 0.85);
                await _main.OpenPathAsync(project);
            }
        }
        catch (Exception ex)
        {
            splash.Close();
            MessageBox.Show(UiLanguage.F(Strings.App_StartFailed, ex.Message), "Softenge ModStudio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var remaining = MinimumSplash - (DateTime.UtcNow - started);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        await splash.CompleteAsync();

        var main = new MainWindow(_main);
        // Conversores (cores de estado, bytes, gráfico) leem o tema ao montar a tela: recria o conteúdo.
        ThemeManager.Changed += main.RefreshPage;
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        splash.Close();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.Shutdown();
        // Para devices, captura e timers e apaga a base temporária.
        try
        {
            var cleanup = Task.Run(async () =>
            {
                if (_main is not null) await _main.DisposeAsync();
                if (_workspace is not null) await _workspace.DisposeAsync();
            });
            cleanup.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException) { /* saindo de qualquer jeito */ }
        base.OnExit(e);
    }

    /// <summary>
    /// Idioma trocado em Configurações: os textos só mudam ao reabrir. Se a pessoa aceitar, fecha
    /// (com a pergunta de salvar o projeto, se houver alterações) e abre de novo no mesmo projeto.
    /// </summary>
    private void OfferRestart(DialogService dialogs)
    {
        if (MainWindow is not MainWindow main || !dialogs.Confirm(Strings.Settings_Language, Strings.Settings_LanguageRestart)) return;
        string? exe = Environment.ProcessPath;
        string? project = _workspace?.ProjectPath;
        main.Close();
        if (main.IsVisible || exe is null) return;   // fechamento cancelado na pergunta de salvar
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            if (project is not null && File.Exists(project)) psi.ArgumentList.Add(project);
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { LogError(ex); }
    }

    private bool _showingError;

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        string log = LogError(e.Exception);
        // Um erro que se repete a cada atualização da tela não pode empilhar caixas: só a primeira aparece.
        if (_showingError) return;
        _showingError = true;
        try
        {
            MessageBox.Show(MainWindow, UiLanguage.F(Strings.App_UnexpectedError, e.Exception.Message, log),
                "Softenge ModStudio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _showingError = false; }
    }

    /// <summary>Grava o erro completo (com a pilha) em erros.log, na pasta de dados (ver <see cref="AppPaths"/>).</summary>
    private static string LogError(Exception ex)
    {
        string dir = _paths.LogDirectory;
        string path = Path.Combine(dir, "erros.log");
        try
        {
            Directory.CreateDirectory(dir);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  v{typeof(App).Assembly.GetName().Version?.ToString(3)}\n{ex}\n\n");
        }
        catch (Exception io) when (io is IOException or UnauthorizedAccessException) { /* sem log, segue */ }
        return path;
    }
}
