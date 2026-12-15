namespace ModStudio.Presentation.ViewModels;

/// <summary>Base das telas do menu lateral.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>Linha acima do título (device, porta…).</summary>
    [ObservableProperty] private string _subtitle = "";

    public bool IsVisible { get; private set; }

    /// <summary>A tela ficou visível (começa a atualizar).</summary>
    public void Show() { IsVisible = true; OnShown(); }
    /// <summary>A tela saiu de vista (para de atualizar o que for caro).</summary>
    public void Hide() { IsVisible = false; OnHidden(); }

    protected virtual void OnShown() { }
    protected virtual void OnHidden() { }
}
