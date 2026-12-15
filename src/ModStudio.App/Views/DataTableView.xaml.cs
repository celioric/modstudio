using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App.Views;

public partial class DataTableView : UserControl
{
    public DataTableView() => InitializeComponent();

    private DataTableViewModel? Vm => DataContext as DataTableViewModel;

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
