using System.Globalization;

namespace ModStudio.Core.Localization;

/// <summary>Idioma da interface escolhido em Configurações › Aparência.</summary>
public enum AppLanguage
{
    /// <summary>Segue o idioma do Windows: português, espanhol ou, nos demais, inglês.</summary>
    Auto,
    Portuguese,
    English,
    Spanish,
}

/// <summary>
/// Idioma dos textos (<see cref="Strings"/>). Só os textos mudam: números seguem com ponto decimal
/// e datas no formato dd/MM/aaaa (<see cref="Data.NumberCulture"/>). Vale a partir da abertura do
/// programa; trocar em Configurações pede para reabrir.
/// </summary>
public static class UiLanguage
{
    /// <summary>Idioma em uso nos textos.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("pt-BR");

    public static CultureInfo Resolve(AppLanguage language, CultureInfo system) => language switch
    {
        AppLanguage.Portuguese => CultureInfo.GetCultureInfo("pt-BR"),
        AppLanguage.English    => CultureInfo.GetCultureInfo("en-US"),
        AppLanguage.Spanish    => CultureInfo.GetCultureInfo("es-ES"),
        _ => system.TwoLetterISOLanguageName switch
        {
            "pt" => CultureInfo.GetCultureInfo("pt-BR"),
            "es" => CultureInfo.GetCultureInfo("es-ES"),
            _    => CultureInfo.GetCultureInfo("en-US"),
        },
    };

    /// <summary>Aplica o idioma aos textos. <paramref name="system"/> = idioma do Windows (para Automático).</summary>
    public static void Apply(AppLanguage language, CultureInfo system)
    {
        Culture = Resolve(language, system);
        Strings.Culture = Culture;
    }

    /// <summary>Formata um texto de <see cref="Strings"/> com argumentos (números no formato da interface).</summary>
    public static string F(string format, params object?[] args) => string.Format(Data.NumberCulture.Value, format, args);
}
