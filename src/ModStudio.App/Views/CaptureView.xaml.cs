using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ModStudio.App.Views;

public partial class CaptureView : UserControl
{
    public CaptureView() => InitializeComponent();

    /// <summary>Largura da faixa de status abaixo da qual as ações da lista ficam só com ícone.</summary>
    private const double CompactBelow = 1200;
    private bool? _compact;

    /// <summary>
    /// Na janela estreita (mínimo 1100), estado + Abrir/Iniciar + Configuração/Pausar/Limpar/Exportar
    /// com texto não cabem: os quatro da direita viram só ícone, com o nome na dica.
    /// </summary>
    private void OnStripSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < CompactBelow;
        if (_compact == compact) return;
        _compact = compact;
        var template = (DataTemplate)FindResource(compact ? "IconOnlyContent" : "IconContent");
        foreach (var b in ListActions.Children.OfType<ButtonBase>().Append(SettingsToggle))
        {
            b.ContentTemplate = template;
            // Quem não tem dica própria ganha o nome como dica enquanto estiver só com ícone.
            if (b.ToolTip is null || _labelTips.Contains(b))
            {
                b.ToolTip = compact ? Label(b) : null;
                if (compact) _labelTips.Add(b); else _labelTips.Remove(b);
            }
        }
    }

    private readonly HashSet<ButtonBase> _labelTips = [];

    private static string Label(ButtonBase b) => (b.Content as string ?? "").TrimEnd('▾', '▴', ' ');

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
