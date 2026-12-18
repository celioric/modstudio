using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App.Views;

public partial class DataTableView : UserControl
{
    public DataTableView() => InitializeComponent();

    private DataTableViewModel? Vm => DataContext as DataTableViewModel;

    /// <summary>Espaço mínimo que o título ("Mapa de Memória", em qualquer idioma) precisa ao lado dos botões.</summary>
    private const double TitleRoom = 240;
    private bool _compact;
    private double _fullActionsWidth;

    /// <summary>
    /// Os cinco botões com texto não cabem ao lado do título na janela estreita (e o texto muda com o
    /// idioma): quando faltaria espaço, viram só ícone, com o nome na dica, como na faixa da Captura.
    /// </summary>
    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HeaderActions.ActualWidth <= 0) return;
        if (!_compact) _fullActionsWidth = HeaderActions.ActualWidth;
        bool compact = HeaderDock.ActualWidth < _fullActionsWidth + TitleRoom;
        if (compact == _compact) return;
        _compact = compact;
        var template = (DataTemplate)FindResource(compact ? "IconOnlyContent" : "IconContent");
        foreach (var b in HeaderActions.Children.OfType<ButtonBase>())
        {
            b.ContentTemplate = template;
            if (b.ToolTip is null || b.ToolTip as string == b.Content as string)
                b.ToolTip = compact ? b.Content : null;
        }
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && sender is FrameworkElement { DataContext: PollTabViewModel tab })
        {
            vm.SelectedTab = tab;
            vm.Update();
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Table, d) is DataGridRow { Item: RegisterRowViewModel row }
            && Vm is { } vm && !row.IsContinuation)
        {
            vm.WriteCommand.Execute(row);
        }
    }
}
