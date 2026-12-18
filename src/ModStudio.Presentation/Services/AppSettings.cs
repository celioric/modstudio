using System.Text.Json;
using System.Text.Json.Serialization;
using ModStudio.Core.Localization;

namespace ModStudio.Presentation.Services;

/// <summary>Como os endereços aparecem na tela.</summary>
public enum AddressNotation
{
    /// <summary>Como vai no protocolo, a partir de 0 (o que o Wireshark mostra).</summary>
    Protocol,
    /// <summary>Estilo Modicon: 40001 é o holding register 0, 30001 o input 0… (Modbus Poll / Modscan).</summary>
    Modicon,
}

/// <summary>Cores da interface.</summary>
public enum AppTheme
{
    /// <summary>Segue o modo de cor dos aplicativos do Windows (e muda junto com ele).</summary>
    Auto,
    Light,
    Dark,
}

/// <summary>Preferências do técnico, em %APPDATA%\Softenge\ModStudio\settings.json.</summary>
public sealed class AppSettings
{
    public AddressNotation AddressNotation { get; set; } = AddressNotation.Modicon;
    public AppTheme Theme { get; set; } = AppTheme.Auto;
    /// <summary>Idioma dos textos; vale ao abrir o programa.</summary>
    public AppLanguage Language { get; set; } = AppLanguage.Auto;
    /// <summary>Tempo sem resposta até a análise marcar timeout.</summary>
    public int AnalyzerTimeoutMs { get; set; } = 1000;
    /// <summary>Respostas acima disto aparecem como lentas (0 = desligado).</summary>
    public int SlowResponseMs { get; set; } = 200;
    /// <summary>Telegramas mantidos na lista da análise (os mais antigos continuam no banco temporário).</summary>
    public int MaxTelegramsInMemory { get; set; } = 100_000;
    /// <summary>Portas TCP tratadas como servidor Modbus na captura de rede.</summary>
    public string TcpServerPorts { get; set; } = "502";
    /// <summary>Minutos de histórico guardados no banco temporário (0 = tudo).</summary>
    public int RetentionMinutes { get; set; } = 240;
    public List<string> RecentProjects { get; set; } = [];

    [JsonIgnore] public string? FilePath { get; private set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Softenge", "ModStudio", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        AppSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { s = new(); }
        s.FilePath = path;
        return s;
    }

    public void Save()
    {
        if (FilePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* preferências não são críticas */ }
    }

    public IReadOnlyList<int> ParseServerPorts() =>
        TcpServerPorts.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out var n) && n is > 0 and < 65536 ? n : 0).Where(n => n > 0).Distinct().ToArray() is { Length: > 0 } a
            ? a : [502];

    public void AddRecent(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > 8) RecentProjects.RemoveRange(8, RecentProjects.Count - 8);
    }
}
