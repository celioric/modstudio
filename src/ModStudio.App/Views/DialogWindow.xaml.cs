using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.App.Views;

/// <summary>Janela única para todos os diálogos: o conteúdo vem do DataTemplate do ViewModel.</summary>
public partial class DialogWindow : Window
{
    public DialogWindow(DialogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Width = vm.Width;
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        // Confirma o texto que ainda está sendo digitado (UpdateSourceTrigger já é PropertyChanged; por garantia).
        if (Keyboard.FocusedElement is TextBox t) t.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (((DialogViewModel)DataContext).TryConfirm()) DialogResult = true;
    }
}
