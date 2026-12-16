using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using ModStudio.App.Services;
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

        // Números e datas em pt-BR (vírgula decimal) em toda a interface.
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        DispatcherUnhandledException += OnUnhandled;

        // Versão portátil = executável em arquivo único: não há ModStudio.dll solto ao lado do .exe.
        _paths = AppPaths.Resolve(AppContext.BaseDirectory, singleFile: !File.Exists(Path.Combine(AppContext.BaseDirectory, "ModStudio.dll")));

        var splash = new SplashWindow(MinimumSplash);
        splash.Show();
        var started = DateTime.UtcNow;

        try
        {
            splash.SetStatus("Lendo configurações…", 0.2);
            var settings = await Task.Run(() => AppSettings.Load(_paths.SettingsFile));

            splash.SetStatus("Preparando a base temporária…", 0.45);
            _workspace = await Task.Run(() => new Workspace(settings, tempDirectory: _paths.TempDirectory));

            splash.SetStatus("Preparando a interface…", 0.7);
            ThemeManager.Initialize(settings.Theme);
            var dialogs = new DialogService();
            _main = new MainViewModel(_workspace, new WpfDispatcher(Dispatcher), dialogs, new RegistryFileAssociation());
            _main.Settings.ThemeChanged += ThemeManager.Set;
            // Portátil movido de pasta: a associação do .modstudio passa a apontar para este .exe.
            _main.Settings.RepairStaleAssociation();
            _main.About.DataLocation = _paths.IsPortable
                ? $"Versão portátil: configurações e base temporária em {Path.GetDirectoryName(_paths.SettingsFile)}"
                : $"Configurações em {Path.GetDirectoryName(_paths.SettingsFile)}";

            var project = e.Args.FirstOrDefault(a => a.EndsWith(".modstudio", StringComparison.OrdinalIgnoreCase) && File.Exists(a));
            if (project is not null)
            {
                splash.SetStatus($"Abrindo {Path.GetFileName(project)}…", 0.85);
                await _main.OpenPathAsync(project);
            }
        }
        catch (Exception ex)
        {
            splash.Close();
            MessageBox.Show($"O ModStudio não conseguiu iniciar:\n\n{ex.Message}", "Softenge ModStudio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var remaining = MinimumSplash - (DateTime.UtcNow - started);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        await splash.CompleteAsync();

        var main = new MainWindow(_main);
        // Conversores (cores de estado, bytes, gráfico) leem o tema ao montar a tela: recria o conteúdo.
        ThemeManager.Changed += () => { var dc = main.DataContext; main.DataContext = null; main.DataContext = dc; };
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
            MessageBox.Show(MainWindow, $"Erro inesperado:\n\n{e.Exception.Message}\n\nDetalhes em {log}\n\nO ModStudio vai continuar aberto; salve o projeto se possível.",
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
