using System.Reflection;
using System.Windows;

namespace ModStudio.App;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Versão {v?.ToString(3)}  ·  © {DateTime.Now.Year} Softenge";
    }

    public void SetStatus(string text) => StatusText.Text = text;
}
