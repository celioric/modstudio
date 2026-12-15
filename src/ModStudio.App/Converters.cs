using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ModStudio.Core.Devices;
using ModStudio.Presentation.ViewModels;

namespace ModStudio.App;

/// <summary>Busca o pincel pela chave em Brand.xaml (nenhuma cor fica no código).</summary>
internal static class Brushes2
{
    public static Brush Get(string key) => (Brush)Application.Current.FindResource(key);
}

/// <summary>Estado do device → cor do LED.</summary>
public sealed class StateToLedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ConnectionState.Online     => Brushes2.Get("LedOnlineBrush"),
        ConnectionState.Connecting => Brushes2.Get("LedConnectingBrush"),
        ConnectionState.Fault      => Brushes2.Get("LedFaultBrush"),
        _                          => Brushes2.Get("LedOfflineBrush"),
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Estado do device → cor do texto de estado (na barra grafite).</summary>
public sealed class StateToTextBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ConnectionState.Online     => Brushes2.Get("StateOnlineTextBrush"),
        ConnectionState.Connecting => Brushes2.Get("StateConnectingTextBrush"),
        ConnectionState.Fault      => Brushes2.Get("StateFaultTextBrush"),
        _                          => Brushes2.Get("SidebarMutedBrush"),
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Estado do telegrama → cor.</summary>
public sealed class StatusKindToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        StatusKind.Ok      => Brushes2.Get("OkBrush"),
        StatusKind.Warning => Brushes2.Get("WarnBrush"),
        StatusKind.Error   => Brushes2.Get("ErrorBrush"),
        _                  => Brushes2.Get("NeutralBrush"),
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Papel do byte → fundo no hex anotado.</summary>
public sealed class ByteRoleToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ByteRole.Unit     => Brushes2.Get("ByteUnitBg"),
        ByteRole.Function => Brushes2.Get("ByteFunctionBg"),
        ByteRole.Data     => Brushes2.Get("ByteDataBg"),
        ByteRole.Crc      => Brushes2.Get("ByteCrcBg"),
        ByteRole.Error    => Brushes2.Get("ByteErrorBg"),
        _                 => Brushes2.Get("ByteHeaderBg"),
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"#RRGGBB" → pincel (cores das séries do gráfico).</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && s.Length > 0 ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(s)) : Brushes.Transparent;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>bool → Visibility; com parâmetro "inverso" troca.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool v = value is true;
        if (parameter is "inverso") v = !v;
        return v ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Nulo ou texto vazio → Collapsed; com "inverso", o contrário.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool has = value is not null && (value is not string s || s.Length > 0);
        if (parameter is "inverso") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Só o nome do arquivo, sem pasta nem extensão (lista de projetos recentes).</summary>
public sealed class FileNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s ? System.IO.Path.GetFileNameWithoutExtension(s) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Igualdade com o parâmetro (para destacar o item ativo de uma lista de opções).</summary>
public sealed class EqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && Equals(values[0], values[1]);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Mostra a dica "sem leituras" quando há device mestre mas nenhuma aba.</summary>
public sealed class NoTabHintVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is true && values[1] is false ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
