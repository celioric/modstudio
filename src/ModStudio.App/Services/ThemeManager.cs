using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using ModStudio.Presentation.Services;

namespace ModStudio.App.Services;

/// <summary>
/// Tema claro/escuro. O claro é Brand.xaml; o escuro mescla Themes/Dark.xaml por cima (mesmas
/// chaves). As telas usam DynamicResource, então a troca vale na hora. Em "Automático" segue o
/// modo de cor dos aplicativos do Windows e acompanha a mudança enquanto o programa está aberto.
/// </summary>
public static class ThemeManager
{
    private static readonly Uri DarkUri = new("pack://application:,,,/ModStudio;component/Themes/Dark.xaml");
    private static ResourceDictionary? _dark;
    private static AppTheme _choice;
    private static bool _started;

    public static bool IsDark { get; private set; }

    /// <summary>O tema mudou (depois de trocar os recursos).</summary>
    public static event Action? Changed;

    public static void Initialize(AppTheme choice)
    {
        _choice = choice;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        // Barra de título escura/clara em toda janela que abrir (principal e diálogos).
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => { if (s is Window w) ApplyTitleBar(w); }));
        Apply(force: true);
        _started = true;
    }

    public static void Set(AppTheme choice)
    {
        _choice = choice;
        Apply(force: false);
    }

    public static void Shutdown() => SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;

    private static void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!_started || _choice != AppTheme.Auto) return;
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(force: false));
    }

    /// <summary>Windows em modo escuro para aplicativos (Personalização › Cores).</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    private static void Apply(bool force)
    {
        bool dark = _choice == AppTheme.Dark || (_choice == AppTheme.Auto && SystemPrefersDark());
        if (!force && dark == IsDark) return;
        IsDark = dark;

        var merged = Application.Current.Resources.MergedDictionaries;
        if (_dark is not null) { merged.Remove(_dark); _dark = null; }
        if (dark) { _dark = new ResourceDictionary { Source = DarkUri }; merged.Add(_dark); }

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
        if (!force) Changed?.Invoke();
    }

    private static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = IsDark ? 1 : 0;
        // DWMWA_USE_IMMERSIVE_DARK_MODE: 20 no Windows 11 e 10 (20H1+); 19 em builds antigas do 10.
        if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
