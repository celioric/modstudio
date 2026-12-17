using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace ModStudio.App.Views;

public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

    /// <summary>Site e e-mail da Softenge: abre no navegador / cliente de e-mail padrão.</summary>
    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
        e.Handled = true;
    }
}
