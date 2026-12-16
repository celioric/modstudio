using System.Reflection;
using ModStudio.Capture.Npcap;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Tela "Sobre": versão e componentes.</summary>
public sealed partial class AboutViewModel(IDialogService dialogs) : PageViewModel
{
    public override string Title => "Sobre";

    public string Version { get; } =
        (Assembly.GetEntryAssembly() ?? typeof(AboutViewModel).Assembly).GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";

    [ObservableProperty] private string _npcapStatus = "";
    [ObservableProperty] private bool _npcapMissing;

    protected override void OnShown()
    {
        try
        {
            int n = NetworkCapture.ListInterfaces().Count;
            NpcapStatus = $"Npcap instalado ({n} placas de rede).";
            NpcapMissing = false;
        }
        catch (Exception e) when (e is NpcapNotInstalledException or DllNotFoundException or TypeInitializationException or PlatformNotSupportedException)
        {
            NpcapStatus = "Npcap não instalado: a captura de Modbus TCP fica desabilitada. O resto funciona normalmente.";
            NpcapMissing = true;
        }
    }

    /// <summary>Onde ficam os dados (instalado ou portátil); preenchido pelo app.</summary>
    [ObservableProperty] private string _dataLocation = "";

    [RelayCommand] private void DownloadNpcap() => dialogs.OpenUrl(CaptureViewModel.NpcapUrl);
}
