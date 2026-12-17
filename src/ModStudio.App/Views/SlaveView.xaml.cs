using System.Windows;
using System.Windows.Controls;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App.Views;

public partial class SlaveView : UserControl
{
    public SlaveView() => InitializeComponent();

    private SlaveViewModel? Vm => DataContext as SlaveViewModel;

    private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is SlaveRowViewModel { IsContinuation: true }) e.Cancel = true;
    }

    private void OnEditorLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox t) { t.Focus(); t.SelectAll(); }
    }

    /// <summary>O valor digitado vai para o mapa pelo ViewModel (que entende formato e escala).</summary>
    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || Vm is not { } vm || e.Row.Item is not SlaveRowViewModel row) return;
        if (e.EditingElement is ContentPresenter cp && FindTextBox(cp) is { } box && !vm.SetValue(row, box.Text))
        {
            MessageWindow.Show(Window.GetWindow(this), $"Valor inválido para {row.AddressText}: \"{box.Text}\".", "Simulador de Slave (Data Server)",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static TextBox? FindTextBox(DependencyObject d)
    {
        if (d is TextBox t) return t;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindTextBox(System.Windows.Media.VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }
}
