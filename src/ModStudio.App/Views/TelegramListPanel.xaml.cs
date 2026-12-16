using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App.Views;

/// <summary>Filtro, lista e detalhe de telegramas (Análise e Captura).</summary>
public partial class TelegramListPanel : UserControl
{
    private AnalysisViewModel? _vm;

    public TelegramListPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as AnalysisViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as AnalysisViewModel);
    }

    private void Attach(AnalysisViewModel? vm)
    {
        if (_vm is not null) { _vm.ScrollToEndRequested -= ScrollToEnd; _vm.PropertyChanged -= OnVmChanged; }
        _vm = vm;
        if (_vm is not null) { _vm.ScrollToEndRequested += ScrollToEnd; _vm.PropertyChanged += OnVmChanged; }
    }

    /// <summary>Mantém o detalhe dentro do espaço: lista com pelo menos 360 px + divisor de 16.</summary>
    private void ListArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double room = ListArea.ActualWidth - 360 - 16;
        DetailColumn.MaxWidth = Math.Max(DetailColumn.MinWidth, Math.Min(460, room));
        if (DetailColumn.ActualWidth > DetailColumn.MaxWidth)
            DetailColumn.Width = new GridLength(DetailColumn.MaxWidth);
    }

    private void ScrollToEnd()
    {
        if (List.Items.Count > 0) List.ScrollIntoView(List.Items[^1]);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnalysisViewModel.ClipboardText) && _vm?.ClipboardText is { } text)
        {
            try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { }
        }
    }
}
