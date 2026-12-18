using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;

namespace ModStudio.App;

/// <summary>
/// Tela de abertura. A barra anda com o tempo (chega perto do fim quando a splash mínima acaba)
/// e nunca fica atrás da etapa já concluída; só completa em <see cref="CompleteAsync"/>.
/// </summary>
public partial class SplashWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TimeSpan _expected;
    private double _floor;      // etapa já concluída (0 a 1)
    private double _shown;      // o que a barra mostra agora
    private bool _complete;

    public SplashWindow() : this(TimeSpan.FromMilliseconds(1800)) { }

    /// <param name="expected">Duração prevista da abertura: a barra chega a ~90% nesse tempo.</param>
    public SplashWindow(TimeSpan expected)
    {
        InitializeComponent();
        _expected = expected;
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = ModStudio.Core.Localization.UiLanguage.F(ModStudio.Core.Localization.Strings.Splash_Version, v?.ToString(3), DateTime.Now.Year.ToString());
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher);
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Texto da etapa e, se informado, a fração já feita (a barra não volta para trás).</summary>
    public void SetStatus(string text, double? progress = null)
    {
        StatusText.Text = text;
        if (progress is double p) _floor = Math.Max(_floor, Math.Clamp(p, 0, 0.95));
    }

    /// <summary>Leva a barra até o fim e espera ela chegar lá.</summary>
    public async Task CompleteAsync()
    {
        _complete = true;
        var limit = Stopwatch.StartNew();
        while (_shown < 0.995 && limit.ElapsedMilliseconds < 600) await Task.Delay(16);
        Tick();
    }

    private void Tick()
    {
        // Pelo tempo: sobe depressa no começo e desacelera, ~90% ao fim do tempo previsto.
        double t = _clock.Elapsed.TotalMilliseconds / _expected.TotalMilliseconds;
        double byTime = 0.92 * (1 - Math.Pow(1 - Math.Min(t, 1), 2));
        double target = _complete ? 1.0 : Math.Max(_floor, byTime);
        _shown += (target - _shown) * (_complete ? 0.25 : 0.12);
        if (_complete && 1.0 - _shown < 0.005) _shown = 1.0;

        double full = Math.Max(0, ProgressTrack.ActualWidth - 2);
        // Mínimo do tamanho da altura, para a ponta arredondada aparecer desde o começo.
        ProgressFill.Width = full <= 0 ? 0 : Math.Max(ProgressFill.ActualHeight, full * _shown);
    }
}
