using System.Globalization;
using System.Resources;
using ModStudio.Core.Localization;

namespace ModStudio.Core.Tests;

public class LocalizationTests
{
    [Theory]
    [InlineData(AppLanguage.Portuguese, "en-US", "pt-BR")]
    [InlineData(AppLanguage.English, "pt-BR", "en-US")]
    [InlineData(AppLanguage.Spanish, "pt-BR", "es-ES")]
    [InlineData(AppLanguage.Auto, "pt-PT", "pt-BR")]
    [InlineData(AppLanguage.Auto, "es-MX", "es-ES")]
    [InlineData(AppLanguage.Auto, "de-DE", "en-US")]
    public void Resolves_language(AppLanguage lang, string system, string expected) =>
        Assert.Equal(expected, UiLanguage.Resolve(lang, CultureInfo.GetCultureInfo(system)).Name);

    /// <summary>Toda chave existe nos três idiomas, com os mesmos {0}, {1}…</summary>
    [Fact]
    public void Every_text_is_translated_with_the_same_placeholders()
    {
        var rm = Strings.ResourceManager;
        var pt = rm.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var keys = pt.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToList();
        Assert.NotEmpty(keys);
        foreach (var lang in new[] { "en", "es" })
        {
            var set = rm.GetResourceSet(CultureInfo.GetCultureInfo(lang), true, false);
            Assert.NotNull(set);
            foreach (var k in keys)
            {
                var t = set!.GetString(k);
                Assert.False(string.IsNullOrWhiteSpace(t), $"{lang}: falta {k}");
                Assert.Equal(Holes(pt.GetString(k)!), Holes(t!));
            }
        }
    }

    private static string Holes(string s) =>
        string.Join(",", System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+[^}]*\}").Select(m => m.Value).Order());
}
