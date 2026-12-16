using System.Reflection;
using System.Windows;
using System.Windows.Media.Animation;

namespace ModStudio.App;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Versão {v?.ToString(3)}  ·  © {DateTime.Now.Year} Softenge";
    }

    /// <summary>Texto da etapa e, se informado, quanto já foi feito (0 a 1): a barra anda até lá.</summary>
    public void SetStatus(string text, double? progress = null)
    {
        StatusText.Text = text;
        if (progress is double p) SetProgress(p);
    }

    public void SetProgress(double fraction)
    {
        var anim = new DoubleAnimation(Math.Clamp(fraction, 0.04, 1.0), TimeSpan.FromMilliseconds(350))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        ProgressScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, anim);
    }
}
