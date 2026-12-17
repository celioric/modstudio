using System.Globalization;
using System.IO.Ports;
using ModStudio.Capture.Npcap;
using ModStudio.Core.Capture;
using ModStudio.Core.Rtu;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>
/// Tela "Captura (sniffer)": escuta passiva de uma porta serial (RTU) ou de uma placa
/// de rede (TCP, via Npcap). Os telegramas capturados ficam na lista desta tela
/// (<see cref="Telegrams"/>), não na Análise; os valores lidos vão para os gráficos.
/// </summary>
public sealed partial class CaptureViewModel : PageViewModel, IAsyncDisposable
{
    public const string NpcapUrl = "https://npcap.com/#download";

    private readonly Workspace _ws;
    private readonly IDialogService _dialogs;
    private readonly IDisposable _timer;
    private RtuBusCapture? _serial;
    private NetworkCapture? _network;
    private long _telegrams;
    private DateTime _startedAt;

    public CaptureViewModel(Workspace ws, IUiDispatcher ui, IDialogService dialogs)
    {
        _ws = ws;
        _dialogs = dialogs;
        _serverPorts = ws.Settings.TcpServerPorts;
        _timer = ui.StartTimer(TimeSpan.FromSeconds(1), UpdateCounters);
        Telegrams = new AnalysisViewModel(ws, ui, dialogs, AnalysisScope.Capture);
        RefreshPorts();
    }

    /// <summary>Lista dos telegramas capturados (e dos .pcap abertos), com filtro e detalhe.</summary>
    public AnalysisViewModel Telegrams { get; }

    public override string Title => "Captura (sniffer)";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNetwork))] private bool _isSerial = true;
    public bool IsNetwork { get => !IsSerial; set => IsSerial = !value; }

    // Serial
    public ObservableCollection<string> Ports { get; } = [];
    public IReadOnlyList<int> BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    public IReadOnlyList<string> SerialFormats { get; } = ["8N1", "8E1", "8O1", "8N2", "7E1", "7O1"];
    [ObservableProperty] private string? _portName;
    [ObservableProperty] private int _baudRate = 19200;
    [ObservableProperty] private string _serialFormat = "8E1";
    /// <summary>Silêncio que separa quadros, em ms. Vazio = t3.5 da norma (muitos conversores USB precisam de mais).</summary>
    [ObservableProperty] private string _silenceMs = "";

    // Rede
    public ObservableCollection<CaptureInterface> Interfaces { get; } = [];
    [ObservableProperty] private CaptureInterface? _selectedInterface;
    [ObservableProperty] private string _serverPorts;
    [ObservableProperty] private bool _promiscuous = true;
    [ObservableProperty] private bool _npcapMissing;
    [ObservableProperty] private string? _npcapMessage;

    // Estado
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))] private bool _isRunning;
    [ObservableProperty] private string _statusText = "Captura parada";
    [ObservableProperty] private string _countersText = "";

    public bool CanEdit => !IsRunning;

    /// <summary>Cartão de configuração aberto. Recolhe ao iniciar, para a lista ganhar espaço.</summary>
    [ObservableProperty] private bool _showSettings = true;

    protected override void OnShown()
    {
        Telegrams.Show();
        if (!IsRunning) { RefreshPorts(); RefreshInterfaces(); }
    }

    protected override void OnHidden() => Telegrams.Hide();

    [RelayCommand]
    private void RefreshPorts()
    {
        string? keep = PortName;
        Ports.Clear();
        try { foreach (var p in SerialPort.GetPortNames().Order(StringComparer.OrdinalIgnoreCase)) Ports.Add(p); }
        catch (Exception e) when (e is PlatformNotSupportedException or IOException or UnauthorizedAccessException) { }
        PortName = keep is not null && Ports.Contains(keep) ? keep : Ports.FirstOrDefault();
    }

    [RelayCommand]
    private void RefreshInterfaces()
    {
        var keep = SelectedInterface?.Name;
        Interfaces.Clear();
        try
        {
            foreach (var i in NetworkCapture.ListInterfaces()) Interfaces.Add(i);
            NpcapMissing = false;
            NpcapMessage = Interfaces.Count == 0 ? "O Npcap não encontrou placas de rede." : null;
        }
        catch (Exception e) when (e is NpcapNotInstalledException or DllNotFoundException or TypeInitializationException or PlatformNotSupportedException)
        {
            NpcapMissing = true;
            NpcapMessage = "Npcap não instalado. A captura de rede (Modbus TCP) precisa dele; o resto do programa funciona sem. " +
                           "Na instalação, marque \"WinPcap API-compatible mode\".";
        }
        SelectedInterface = Interfaces.FirstOrDefault(i => i.Name == keep) ?? Interfaces.FirstOrDefault(i => i.Addresses.Count > 0) ?? Interfaces.FirstOrDefault();
    }

    [RelayCommand] private void DownloadNpcap() => _dialogs.OpenUrl(NpcapUrl);

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsRunning) await StopAsync();
        else Start();
    }

    private void Start()
    {
        _telegrams = 0;
        try
        {
            if (IsSerial)
            {
                if (string.IsNullOrEmpty(PortName)) { _dialogs.ShowError("Captura", "Escolha a porta serial."); return; }
                TimeSpan? silence = null;
                if (SilenceMs.Trim().Length > 0)
                {
                    if (!double.TryParse(SilenceMs.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms is < 0.5 or > 1000)
                    { _dialogs.ShowError("Captura", "Silêncio entre quadros: de 0.5 a 1000 ms, ou vazio."); return; }
                    silence = TimeSpan.FromMilliseconds(ms);
                }
                var s = SerialSettings.Parse(SerialFormat, PortName, BaudRate);
                var cap = RtuBusCapture.OpenSerial(s, silenceThreshold: silence);
                cap.TelegramCaptured += OnTelegram;
                cap.Start();
                _serial = cap;
                StatusText = $"Captura ativa · {s}";
            }
            else
            {
                if (SelectedInterface is null) { _dialogs.ShowError("Captura", NpcapMissing ? NpcapMessage! : "Escolha a placa de rede."); return; }
                _ws.Settings.TcpServerPorts = ServerPorts;
                _ws.Settings.Save();
                var cap = new NetworkCapture(SelectedInterface.Name, _ws.Settings.ParseServerPorts());
                cap.TelegramCaptured += OnTelegram;
                cap.Start(Promiscuous);
                _network = cap;
                StatusText = $"Captura ativa · {SelectedInterface.Description} · portas {string.Join(", ", _ws.Settings.ParseServerPorts())}";
            }
            _startedAt = DateTime.Now;
            IsRunning = true;
            ShowSettings = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException
                                     or InvalidOperationException or NpcapNotInstalledException or SharpPcap.PcapException)
        {
            _dialogs.ShowError("Captura", e is UnauthorizedAccessException ? $"{PortName} está em uso por outro programa (um device desta lista também conta)." : e.Message);
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        if (_serial is { } s) { s.TelegramCaptured -= OnTelegram; await s.DisposeAsync(); _serial = null; }
        if (_network is { } n) { await Task.Run(n.Dispose); n.TelegramCaptured -= OnTelegram; _network = null; }
        IsRunning = false;
        StatusText = "Captura parada";
    }

    private void OnTelegram(Telegram t)
    {
        Interlocked.Increment(ref _telegrams);
        _ws.Feed(t);
    }

    private void UpdateCounters()
    {
        if (!IsRunning) return;
        var span = DateTime.Now - _startedAt;
        string extra = _serial is { } s ? $"{s.BytesReceived.ToString("N0", ModStudio.Core.Data.NumberCulture.Value)} bytes"
                     : _network is { } n ? $"{n.PacketsReceived.ToString("N0", ModStudio.Core.Data.NumberCulture.Value)} pacotes, {n.PacketsDropped} perdidos"
                     : "";
        CountersText = $"{Interlocked.Read(ref _telegrams).ToString("N0", ModStudio.Core.Data.NumberCulture.Value)} telegramas · {extra} · {span:hh\\:mm\\:ss}";
    }

    public async ValueTask DisposeAsync()
    {
        _timer.Dispose();
        await StopAsync();
        Telegrams.Dispose();
    }
}
