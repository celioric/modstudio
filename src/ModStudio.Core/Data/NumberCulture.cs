using System.Globalization;

namespace ModStudio.Core.Data;

/// <summary>
/// Formato dos números na interface: ponto decimal (pedido do usuário) e o resto do pt-BR
/// (datas, nomes). O milhar fica sem separador, para não confundir com o ponto decimal.
/// Exportações CSV continuam em pt-BR (vírgula), que é o que o Excel brasileiro abre.
/// </summary>
public static class NumberCulture
{
    public static CultureInfo Value { get; } = Build();

    private static CultureInfo Build()
    {
        var c = (CultureInfo)CultureInfo.GetCultureInfo("pt-BR").Clone();
        var n = c.NumberFormat;
        n.NumberDecimalSeparator = n.PercentDecimalSeparator = n.CurrencyDecimalSeparator = ".";
        n.NumberGroupSeparator = n.PercentGroupSeparator = n.CurrencyGroupSeparator = "";
        return CultureInfo.ReadOnly(c);
    }

    /// <summary>Lê um número digitado: aceita ponto ou vírgula como decimal.</summary>
    public static bool TryParse(string text, out double value)
    {
        text = text.Trim();
        return double.TryParse(text, NumberStyles.Float, Value, out value)
            || double.TryParse(text.Replace(',', '.'), NumberStyles.Float, Value, out value);
    }
}
