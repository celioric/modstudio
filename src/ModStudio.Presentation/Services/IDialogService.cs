using ModStudio.Presentation.ViewModels.Dialogs;

namespace ModStudio.Presentation.Services;

/// <summary>Janelas e caixas de diálogo. A implementação WPF fica no app.</summary>
public interface IDialogService
{
    string? OpenFile(string title, string filter);
    string? SaveFile(string title, string filter, string defaultName);
    bool Confirm(string title, string message);
    /// <summary>Sim / Não / Cancelar. Nulo = cancelou (inclusive pelo X ou Esc).</summary>
    bool? AskYesNoCancel(string title, string message);
    void ShowError(string title, string message);
    void ShowInfo(string title, string message);
    /// <summary>Mostra o diálogo modal do ViewModel. Verdadeiro se o técnico confirmou (e a validação passou).</summary>
    bool Show(DialogViewModel dialog);
    void OpenUrl(string url);
}
