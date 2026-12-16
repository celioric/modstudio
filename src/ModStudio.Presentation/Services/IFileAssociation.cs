namespace ModStudio.Presentation.Services;

/// <summary>
/// Associação dos arquivos <c>.modstudio</c> ao executável (duplo clique no Explorer abre o projeto).
/// A versão portátil não tem instalador, então o próprio programa grava a associação, só para o
/// usuário atual (HKCU, sem administrador). A implementação com o Registro fica no app.
/// </summary>
public interface IFileAssociation
{
    /// <summary>Caminho completo deste executável.</summary>
    string CurrentExe { get; }

    /// <summary>Executável que hoje abre os <c>.modstudio</c>, ou nulo se nenhum ModStudio estiver associado.</summary>
    string? RegisteredExe();

    /// <summary>Passa a abrir os <c>.modstudio</c> com <see cref="CurrentExe"/>.</summary>
    void Register();

    /// <summary>Remove a associação gravada para o usuário atual.</summary>
    void Unregister();
}

public static class FileAssociation
{
    public const string Extension = ".modstudio";
    public const string ProgId = "Softenge.ModStudio.Projeto";
    public const string Description = "Projeto do ModStudio";

    /// <summary>Linha de comando gravada em <c>shell\open\command</c>.</summary>
    public static string CommandFor(string exe) => $"\"{exe}\" \"%1\"";

    /// <summary>Executável de uma linha de comando (entre aspas ou até o primeiro espaço).</summary>
    public static string? ExeFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string c = command.Trim();
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        int space = c.IndexOf(' ');
        return space < 0 ? c : c[..space];
    }

    public static bool SamePath(string? a, string? b) =>
        a is not null && b is not null &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
