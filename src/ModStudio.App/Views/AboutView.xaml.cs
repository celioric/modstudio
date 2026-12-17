using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ModStudio.App.Views;

public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

    /// <summary>Cartões de contato: site e e-mail abrem no programa padrão; o telefone é copiado.</summary>
    private void OnContact(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target }) return;
        if (target.StartsWith("copy:", StringComparison.Ordinal))
        {
            try { Clipboard.SetText(target[5..]); } catch (System.Runtime.InteropServices.ExternalException) { return; }
            PhoneLabel.Text = "COPIADO";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); PhoneLabel.Text = "TELEFONE"; };
            t.Start();
            return;
        }
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
