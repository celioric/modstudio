using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ModStudio.App.Views;

public partial class CaptureView : UserControl
{
    public CaptureView() => InitializeComponent();

    /// <summary>"Exportar ▾": abre o menu (CSV / pcap) logo abaixo do botão.</summary>
    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.DataContext = b.DataContext;
        menu.PlacementTarget = b;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
