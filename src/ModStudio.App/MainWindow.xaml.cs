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

    /// <summary>
    /// Recria só a tela aberta (depois de trocar o tema): cores que vêm de conversores e o
    /// gráfico leem a paleta ao serem criados. A barra lateral fica como está.
    /// </summary>
    public void RefreshPage()
    {
        PageHost.Content = null;
        PageHost.SetBinding(System.Windows.Controls.ContentControl.ContentProperty, new System.Windows.Data.Binding(nameof(MainViewModel.CurrentPage)));
    }

    /// <summary>"Recentes" abre a lista no clique esquerdo; vazia, avisa em vez de abrir um menu em branco.</summary>
    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        if (ViewModel.RecentProjects.Count == 0)
        {
            button.ToolTip = ModStudio.Core.Localization.Strings.Main_NoRecent;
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
