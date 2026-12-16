using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ModStudio.Presentation.Services;

namespace ModStudio.App.Services;

/// <summary>
/// Associação do <c>.modstudio</c> no Registro do usuário atual (HKCU\Software\Classes): não pede
/// administrador e vale para a versão portátil. Usa o mesmo ProgId do instalador antigo, então
/// sobrepõe uma associação feita por ele.
/// </summary>
public sealed class RegistryFileAssociation : IFileAssociation
{
    private const string Classes = @"Software\Classes";

    public string CurrentExe { get; } = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ModStudio.exe");

    public string? RegisteredExe()
    {
        // HKCR = visão do Windows juntando HKCU (usuário) e HKLM (instalação para todos).
        using var ext = Registry.ClassesRoot.OpenSubKey(FileAssociation.Extension);
        if (ext?.GetValue("") as string != FileAssociation.ProgId) return null;
        using var cmd = Registry.ClassesRoot.OpenSubKey($@"{FileAssociation.ProgId}\shell\open\command");
        return FileAssociation.ExeFromCommand(cmd?.GetValue("") as string);
    }

    public void Register()
    {
        string exe = CurrentExe;
        using (var ext = Registry.CurrentUser.CreateSubKey($@"{Classes}\{FileAssociation.Extension}"))
        {
            ext.SetValue("", FileAssociation.ProgId);
            using var openWith = ext.CreateSubKey("OpenWithProgids");
            openWith.SetValue(FileAssociation.ProgId, "");
        }
        using (var prog = Registry.CurrentUser.CreateSubKey($@"{Classes}\{FileAssociation.ProgId}"))
        {
            prog.SetValue("", FileAssociation.Description);
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
            using var cmd = prog.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", FileAssociation.CommandFor(exe));
        }
        NotifyShell();
    }

    public void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{FileAssociation.ProgId}", throwOnMissingSubKey: false);
        using (var ext = Registry.CurrentUser.OpenSubKey($@"{Classes}\{FileAssociation.Extension}", writable: true))
        {
            if (ext is not null)
            {
                if (ext.GetValue("") as string == FileAssociation.ProgId) ext.DeleteValue("", throwOnMissingValue: false);
                using (var openWith = ext.OpenSubKey("OpenWithProgids", writable: true))
                    openWith?.DeleteValue(FileAssociation.ProgId, throwOnMissingValue: false);
            }
        }
        NotifyShell();
    }

    /// <summary>Avisa o Explorer para atualizar ícones e o "Abrir com" sem reiniciar.</summary>
    private static void NotifyShell() => SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
