using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using ModStudio.App.Views;
using ModStudio.Presentation.Services;
using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.App.Services;

/// <summary>Caixas de diálogo do Windows e a janela de diálogo da marca.</summary>
public sealed class DialogService : IDialogService
{
    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public string? OpenFile(string title, string filter)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultName)
    {
        var d = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultName, OverwritePrompt = true, AddExtension = true };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public bool Confirm(string title, string message) =>
        Box(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public bool? AskYesNoCancel(string title, string message) =>
        Box(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };

    public void ShowError(string title, string message) => Box(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void ShowInfo(string title, string message) => Box(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public bool Show(DialogViewModel dialog)
    {
        var w = new DialogWindow(dialog);
        var owner = Owner;
        if (owner is not null && owner != w) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return w.ShowDialog() == true;
    }

    public void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowError(Strings.Dlg_OpenAddress, UiLanguage.F(Strings.Dlg_OpenAddressFailed, url, e.Message));
        }
    }

    private static MessageBoxResult Box(string message, string title, MessageBoxButton buttons, MessageBoxImage image) =>
        MessageWindow.Show(Owner, message, title, buttons, image);
}
