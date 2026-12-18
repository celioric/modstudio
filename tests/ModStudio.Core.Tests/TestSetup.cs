using System.Globalization;
using System.Runtime.CompilerServices;
using ModStudio.Core.Localization;

namespace ModStudio.Core.Tests;

internal static class TestSetup
{
    /// <summary>Os testes conferem os textos em português, qualquer que seja o idioma da máquina.</summary>
    [ModuleInitializer]
    internal static void Init() => UiLanguage.Apply(AppLanguage.Portuguese, CultureInfo.InvariantCulture);
}
