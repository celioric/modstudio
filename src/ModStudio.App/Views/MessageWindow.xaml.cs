using System.Windows;
using System.Windows.Controls;

namespace ModStudio.App.Views;

/// <summary>
/// Caixa de mensagem com as cores do tema (o MessageBox do Windows fica sempre claro).
/// Mesmos botões e retorno do MessageBox, para o DialogService trocar um pelo outro.
/// </summary>
public partial class MessageWindow : Window
{
    private MessageBoxResult _result;

    private MessageWindow(string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        InitializeComponent();
        Title = title;
        Text.Text = message;

        (string glyph, string brush) = image switch
        {
            MessageBoxImage.Question => ("?", "LaranjaBrush"),
            MessageBoxImage.Error    => ("!", "ErrorBrush"),
            MessageBoxImage.Warning  => ("!", "WarnBrush"),
            _                        => ("i", "NeutralBrush"),
        };
        Glyph.Text = glyph;
        Badge.SetResourceReference(Border.BackgroundProperty, brush);

        _result = buttons is MessageBoxButton.YesNo ? MessageBoxResult.No
                : buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel ? MessageBoxResult.Cancel
                : MessageBoxResult.OK;
        switch (buttons)
        {
            case MessageBoxButton.YesNo:
                Add(Strings.Common_No, MessageBoxResult.No, isCancel: true);
                Add(Strings.Common_Yes, MessageBoxResult.Yes, isDefault: true);
                break;
            case MessageBoxButton.YesNoCancel:
                Add(Strings.Common_Cancel, MessageBoxResult.Cancel, isCancel: true);
                Add(Strings.Common_No, MessageBoxResult.No);
                Add(Strings.Common_Yes, MessageBoxResult.Yes, isDefault: true);
                break;
            case MessageBoxButton.OKCancel:
                Add(Strings.Common_Cancel, MessageBoxResult.Cancel, isCancel: true);
                Add("OK", MessageBoxResult.OK, isDefault: true);
                break;
            default:
                Add("OK", MessageBoxResult.OK, isDefault: true, isCancel: true);
                break;
        }
    }

    private void Add(string text, MessageBoxResult result, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button
        {
            Content = text, MinWidth = 96, IsDefault = isDefault, IsCancel = isCancel,
            Margin = new Thickness(Buttons.Children.Count == 0 ? 0 : 10, 0, 0, 0),
        };
        b.SetResourceReference(StyleProperty, isDefault ? "PrimaryButton" : "ToolButton");
        b.Click += (_, _) => { _result = result; DialogResult = true; };
        Buttons.Children.Add(b);
        if (isDefault) Loaded += (_, _) => b.Focus();
    }

    public static MessageBoxResult Show(Window? owner, string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        var w = new MessageWindow(message, title, buttons, image);
        if (owner is { IsLoaded: true } && owner != w) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w._result;
    }
}
