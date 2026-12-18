using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ModStudio.Core.Localization;

namespace ModStudio.App.Views;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        Credits.ItemsSource = ThirdParty;
    }

    public sealed record Credit(string Name, string License, string Url);

    /// <summary>O que vai dentro do programa (mesma lista do THIRD-PARTY-NOTICES.md).</summary>
    private static readonly Credit[] ThirdParty =
    [
        new(".NET, WPF, System.IO.Ports", "MIT", "https://github.com/dotnet/runtime"),
        new("CommunityToolkit.Mvvm", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new("Microsoft.Data.Sqlite", "MIT", "https://github.com/dotnet/efcore"),
        new("SQLitePCLRaw", "Apache-2.0", "https://github.com/ericsink/SQLitePCL.raw"),
        new("SQLite", Strings.About_PublicDomain, "https://www.sqlite.org/copyright.html"),
        new("SharpPcap", "MIT", "https://github.com/dotpcap/sharppcap"),
        new("PacketDotNet", "MPL-2.0", "https://github.com/dotpcap/packetnet"),
        new("ScottPlot", "MIT", "https://github.com/ScottPlot/ScottPlot"),
        new("SkiaSharp, HarfBuzzSharp", "MIT", "https://github.com/mono/SkiaSharp"),
        new("OpenTK, GLWpfControl", "MIT", "https://github.com/opentk/opentk"),
        new("GLFW", "zlib", "https://www.glfw.org/license.html"),
    ];

    /// <summary>Mostra o texto da licença MIT ou dos avisos de terceiros (um de cada vez).</summary>
    private void OnLegalToggle(object sender, RoutedEventArgs e)
    {
        if (sender == LicenseToggle && LicenseToggle.IsChecked == true) NoticesToggle.IsChecked = false;
        if (sender == NoticesToggle && NoticesToggle.IsChecked == true) LicenseToggle.IsChecked = false;
        string? name = LicenseToggle.IsChecked == true ? "ModStudio.LICENSE.txt"
                     : NoticesToggle.IsChecked == true ? "ModStudio.THIRD-PARTY-NOTICES.md" : null;
        LegalBox.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
        if (name is null) return;
        using var stream = typeof(AboutView).Assembly.GetManifestResourceStream(name);
        LegalText.Text = stream is null ? "" : new System.IO.StreamReader(stream).ReadToEnd();
        LegalText.ScrollToHome();
    }

    /// <summary>Cartões de contato: site e e-mail abrem no programa padrão; o telefone é copiado.</summary>
    private void OnContact(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target }) return;
        if (target.StartsWith("copy:", StringComparison.Ordinal))
        {
            try { Clipboard.SetText(target[5..]); } catch (System.Runtime.InteropServices.ExternalException) { return; }
            PhoneTile.Label = Strings.About_PhoneCopied;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); PhoneTile.Label = Strings.About_PhoneLabel; };
            t.Start();
            return;
        }
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
