using System.ComponentModel;
using System.Windows;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App;

public partial class MainWindow : Window
{
    private bool _closingConfirmed;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        ViewModel = vm;
    }

    public MainViewModel ViewModel { get; }

    /// <summary>"Recentes" abre a lista no clique esquerdo; vazia, avisa em vez de abrir um menu em branco.</summary>
    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        if (ViewModel.RecentProjects.Count == 0)
        {
            button.ToolTip = "Nenhum projeto aberto recentemente";
            return;
        }
        menu.ItemsSource = ViewModel.RecentProjects;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingConfirmed && !ViewModel.ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        _closingConfirmed = true;
        base.OnClosing(e);
    }
}
