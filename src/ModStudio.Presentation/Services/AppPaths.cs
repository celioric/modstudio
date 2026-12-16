namespace ModStudio.Presentation.Services;

/// <summary>
/// Onde o ModStudio grava configurações, base temporária e log de erros.
/// Instalado: %APPDATA%\Softenge\ModStudio (configurações), %TEMP%\ModStudio (base) e
/// %LOCALAPPDATA%\Softenge\ModStudio (erros). Portátil (o .exe único, ou um arquivo
/// <c>modstudio.portable</c> ao lado do executável): configurações, base e erros em
/// <c>ModStudio-dados\</c> ao lado do .exe, para levar num pendrive. No PC fica só a cópia das
/// bibliotecas nativas que o .NET extrai em %TEMP%\.net na primeira execução do arquivo único.
/// </summary>
public sealed record AppPaths(bool IsPortable, string SettingsFile, string TempDirectory, string LogDirectory)
{
    public const string PortableMarker = "modstudio.portable";
    public const string PortableFolder = "ModStudio-dados";

    public static AppPaths Installed { get; } = new(
        false,
        AppSettings.DefaultPath,
        Path.Combine(Path.GetTempPath(), "ModStudio"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Softenge", "ModStudio"));

    /// <summary>
    /// Decide o modo. <paramref name="singleFile"/> = o executável é um arquivo único (a versão
    /// portátil). Se a pasta ao lado do .exe não aceitar escrita (ex.: Arquivos de Programas,
    /// pendrive protegido), volta para as pastas do usuário.
    /// </summary>
    public static AppPaths Resolve(string exeDirectory, bool singleFile)
    {
        bool portable = singleFile || File.Exists(Path.Combine(exeDirectory, PortableMarker));
        if (!portable) return Installed;
        string data = Path.Combine(exeDirectory, PortableFolder);
        if (!CanWrite(data)) return Installed;
        return new AppPaths(true, Path.Combine(data, "settings.json"), Path.Combine(data, "temp"), data);
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".teste-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
