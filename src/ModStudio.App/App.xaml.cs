using System.Windows;

namespace ModStudio.App;

public partial class App : Application
{
    /// <summary>Tempo mínimo de splash, para não piscar em máquinas rápidas.</summary>
    private static readonly TimeSpan MinimumSplash = TimeSpan.FromMilliseconds(1800);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var splash = new SplashWindow();
        splash.Show();
        var started = DateTime.UtcNow;

        // Inicialização real entra aqui nas próximas etapas (SQLite, configurações, portas COM, Npcap).
        splash.SetStatus("Carregando núcleo de protocolo…");
        await Task.Run(() => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Core.Rtu.Crc16).TypeHandle));
        splash.SetStatus("Preparando a interface…");

        var remaining = MinimumSplash - (DateTime.UtcNow - started);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);

        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        splash.Close();
    }
}
