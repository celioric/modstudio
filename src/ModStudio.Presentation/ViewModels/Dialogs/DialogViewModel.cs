namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>
/// Base dos diálogos modais. A janela genérica do app mostra <see cref="Title"/>,
/// o conteúdo (DataTemplate pelo tipo do ViewModel) e os botões; ao confirmar chama
/// <see cref="Validate"/> e só fecha se voltar nulo.
/// </summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public abstract string Title { get; }
    public virtual string ConfirmText => "OK";
    public virtual double Width => 520;

    [ObservableProperty] private string? _error;

    /// <summary>Mensagem do primeiro problema, ou nulo se pode confirmar.</summary>
    protected abstract string? Validate();

    /// <summary>
    /// Depois que um erro apareceu, cada campo alterado revalida: a mensagem some (ou muda)
    /// assim que o problema é corrigido, sem esperar outro clique em confirmar.
    /// </summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (Error is not null && e.PropertyName != nameof(Error)) Error = Validate();
    }

    /// <summary>Chamado pela janela no botão de confirmar.</summary>
    public bool TryConfirm()
    {
        Error = Validate();
        return Error is null;
    }
}
