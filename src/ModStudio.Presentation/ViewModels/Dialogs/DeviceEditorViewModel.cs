using System.Globalization;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using ModStudio.Core.Capture;
using ModStudio.Core.Data;
using ModStudio.Core.Devices;
using ModStudio.Core.Rtu;

namespace ModStudio.Presentation.ViewModels.Dialogs;

/// <summary>Adicionar ou editar um device (diálogo "Adicionar device" do layout).</summary>
public sealed partial class DeviceEditorViewModel : DialogViewModel
{
    private readonly bool _isNew;

    public DeviceEditorViewModel(DeviceConfig? existing = null)
    {
        _isNew = existing is null;
        var c = existing ?? new DeviceConfig { Name = "Novo device" };
        _name = c.Name;
        _isMaster = c.Role == DeviceRole.Master;
        _isRtu = c.Transport == TransportKind.Rtu;
        _host = c.Role == DeviceRole.Slave && existing is null ? "0.0.0.0" : c.Host;
        _port = c.Port.ToString(CultureInfo.InvariantCulture);
        _portName = c.PortName;
        _baudRate = c.BaudRate;
        _serialFormat = c.SerialFormat;
        _unitIds = string.Join(", ", c.UnitIds);
        _timeoutMs = ((int)c.ResponseTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        _faultAfter = c.FaultAfterFailures.ToString(CultureInfo.InvariantCulture);
        _autoReconnect = c.AutoReconnect;
        _ignoreEcho = c.IgnoreEcho;
        _reconnectSeconds = ((int)Math.Max(1, c.ReconnectInterval.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        _silenceAuto = c.RtuSilenceMs is null;
        _silenceMs = c.RtuSilenceMs is { } sm ? Ms(sm) : "";
        _usbToleranceMs = Ms(c.RtuUsbToleranceMs);
        _interRequestDelayMs = c.RtuInterRequestDelayMs.ToString(CultureInfo.InvariantCulture);
        _retries = c.RtuRetries.ToString(CultureInfo.InvariantCulture);
        _rts = RtsChoices.First(r => r.Mode == c.RtuRts);
        _dtr = c.RtuDtr;
        if (_silenceAuto) _silenceMs = Ms(AutoSilence.TotalMilliseconds);
        RefreshPorts();
    }

    public override string Title => _isNew ? "Adicionar device" : "Editar device";
    public override string ConfirmText => _isNew ? "Adicionar e colocar online" : "Salvar";
    public override double Width => 640;
    public bool IsNew => _isNew;

    [ObservableProperty] private string _name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSlave), nameof(HostLabel), nameof(UnitIdsLabel), nameof(AutoSilenceText))]
    private bool _isMaster;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTcp))]
    private bool _isRtu;
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _portName;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AutoSilenceText))] private int _baudRate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AutoSilenceText))] private string _serialFormat;
    [ObservableProperty] private string _unitIds;
    [ObservableProperty] private string _timeoutMs;
    [ObservableProperty] private string _faultAfter;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private bool _ignoreEcho;
    [ObservableProperty] private string _reconnectSeconds;
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool _testOk;

    // ── RTU avançado (recolhido por padrão; os padrões são o comportamento de sempre) ──
    [ObservableProperty] private bool _showAdvanced;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSilenceManual))] private bool _silenceAuto;
    [ObservableProperty] private string _silenceMs;
    [ObservableProperty] private string _usbToleranceMs;
    [ObservableProperty] private string _interRequestDelayMs;
    [ObservableProperty] private string _retries;
    [ObservableProperty] private RtsChoice _rts;
    [ObservableProperty] private bool _dtr;

    public bool IsSilenceManual => !SilenceAuto;

    public sealed record RtsChoice(RtsMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<RtsChoice> RtsChoices { get; } =
    [
        new(RtsMode.Off, "Desligado"),
        new(RtsMode.On, "Ligado sempre"),
        new(RtsMode.Transmit, "Ligado só ao transmitir"),
    ];

    /// <summary>Silêncio automático para a velocidade e o formato escolhidos.</summary>
    private TimeSpan AutoSilence
    {
        get
        {
            RtuTiming t;
            try { t = RtuTiming.From(SerialSettings.Parse(SerialFormat, string.IsNullOrWhiteSpace(PortName) ? "COM1" : PortName, BaudRate)); }
            catch (Exception e) when (e is FormatException or ArgumentException) { t = RtuTiming.From(BaudRate); }
            return IsMaster ? RtuLinkOptions.AutoMasterSilence(t) : RtuLinkOptions.AutoSlaveSilence(t);
        }
    }

    public string AutoSilenceText
    {
        get
        {
            RtuTiming t;
            try { t = RtuTiming.From(SerialSettings.Parse(SerialFormat, string.IsNullOrWhiteSpace(PortName) ? "COM1" : PortName, BaudRate)); }
            catch (Exception e) when (e is FormatException or ArgumentException) { return ""; }
            var floor = IsMaster ? 5 : 3;
            return $"Automático: {Ms(AutoSilence.TotalMilliseconds)} ms (t3.5 = {Ms(t.T35.TotalMilliseconds)} ms a {BaudRate} {SerialFormat}, mínimo {floor} ms)";
        }
    }

    partial void OnSilenceAutoChanged(bool value)
    {
        if (value) SilenceMs = Ms(AutoSilence.TotalMilliseconds);
    }

    // No automático, a caixa acompanha a velocidade, o formato e o modo.
    partial void OnBaudRateChanged(int value) => SyncAutoSilence();
    partial void OnSerialFormatChanged(string value) => SyncAutoSilence();
    partial void OnIsMasterChanged(bool value) => SyncAutoSilence();
    private void SyncAutoSilence()
    {
        if (SilenceAuto) SilenceMs = Ms(AutoSilence.TotalMilliseconds);
    }

    /// <summary>Volta a seção Avançado aos valores de fábrica.</summary>
    [RelayCommand]
    private void RestoreAdvancedDefaults()
    {
        var d = new DeviceConfig();
        SilenceAuto = true;
        SilenceMs = Ms(AutoSilence.TotalMilliseconds);
        UsbToleranceMs = Ms(d.RtuUsbToleranceMs);
        InterRequestDelayMs = d.RtuInterRequestDelayMs.ToString(CultureInfo.InvariantCulture);
        Retries = d.RtuRetries.ToString(CultureInfo.InvariantCulture);
        Rts = RtsChoices.First(r => r.Mode == d.RtuRts);
        Dtr = d.RtuDtr;
    }

    private static string Ms(double v) => Math.Round(v, 1).ToString("0.0", NumberCulture.Value);

    public bool IsSlave { get => !IsMaster; set => IsMaster = !value; }
    public bool IsTcp   { get => !IsRtu;    set => IsRtu = !value; }

    public string HostLabel    => IsMaster ? "Endereço IP do Slave (Data Server)" : "Escutar em (IP local; 0.0.0.0 = todas as placas)";
    public string UnitIdsLabel => IsMaster ? "Unit ID padrão" : "Unit IDs atendidos";

    public ObservableCollection<string> Ports { get; } = [];
    public IReadOnlyList<int> BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    public IReadOnlyList<string> SerialFormats { get; } = ["8N1", "8E1", "8O1", "8N2", "7E1", "7O1"];

    [RelayCommand]
    private void RefreshPorts()
    {
        Ports.Clear();
        string[] names;
        try { names = SerialPort.GetPortNames(); }
        catch (Exception e) when (e is PlatformNotSupportedException or IOException or UnauthorizedAccessException) { names = []; }
        foreach (var p in names.Order(StringComparer.OrdinalIgnoreCase)) Ports.Add(p);
        if (!Ports.Contains(PortName)) Ports.Add(PortName);
    }

    /// <summary>Mestre TCP: tenta conectar. Mestre/escravo RTU: tenta abrir a porta. Escravo TCP: tenta escutar.</summary>
    [RelayCommand]
    private async Task TestAsync()
    {
        var err = Validate();
        if (err is not null) { TestOk = false; TestResult = err; return; }
        TestResult = "Testando…";
        try
        {
            if (IsRtu)
            {
                var s = SerialSettings.Parse(SerialFormat, PortName, BaudRate);
                await Task.Run(() =>
                {
                    using var sp = s.CreatePort();
                    sp.Open();
                });
                TestResult = $"{PortName} abriu normalmente.";
            }
            else if (IsMaster)
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await tcp.ConnectAsync(Host.Trim(), int.Parse(Port, CultureInfo.InvariantCulture), cts.Token);
                TestResult = $"Conectou em {Host}:{Port}.";
            }
            else
            {
                var l = new TcpListener(IPAddress.Parse(Host.Trim()), int.Parse(Port, CultureInfo.InvariantCulture));
                l.Start();
                l.Stop();
                TestResult = $"Porta {Port} livre para escutar.";
            }
            TestOk = true;
        }
        catch (OperationCanceledException) { TestOk = false; TestResult = $"Sem resposta de {Host}:{Port} em 3 s."; }
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException)
        {
            TestOk = false;
            TestResult = e is UnauthorizedAccessException ? $"{PortName} está em uso por outro programa." : e.Message;
        }
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Dê um nome ao device.";
        if (!TryParseIds(UnitIds, out var ids) || ids.Count == 0) return "IDs de Slave (Data Server): números de 0 a 247 separados por vírgula.";
        if (IsMaster && ids.Count > 1) return "No Master (Data Client), informe um ID só (o padrão das leituras).";
        if (!int.TryParse(TimeoutMs, out int to) || to is < 10 or > 60000) return "Timeout entre 10 e 60000 ms.";
        if (!int.TryParse(FaultAfter, out int fa) || fa is < 1 or > 100) return "\"Falha após\" entre 1 e 100 erros seguidos.";
        if (!int.TryParse(ReconnectSeconds, out int rs) || rs is < 1 or > 3600) return "Intervalo de reconexão entre 1 e 3600 s.";
        if (IsRtu)
        {
            if (string.IsNullOrWhiteSpace(PortName)) return "Escolha a porta serial.";
            try { SerialSettings.Parse(SerialFormat, PortName, BaudRate); }
            catch (Exception e) when (e is FormatException or ArgumentException) { return $"Formato serial inválido: {e.Message}"; }
            if (!SilenceAuto && (!NumberCulture.TryParse(SilenceMs, out var sil) || sil is < 0.5 or > 1000))
                return "Avançado: silêncio entre frames de 0.5 a 1000 ms (ou marque Automático).";
            if (!NumberCulture.TryParse(UsbToleranceMs, out var usb) || usb is < 0 or > 500)
                return "Avançado: tolerância do conversor USB de 0 a 500 ms.";
            if (IsMaster && (!int.TryParse(InterRequestDelayMs, out int dl) || dl is < 0 or > 10000))
                return "Avançado: atraso entre pedidos de 0 a 10000 ms.";
            if (IsMaster && (!int.TryParse(Retries, out int rt) || rt is < 0 or > 10))
                return "Avançado: tentativas de 0 a 10.";
        }
        else
        {
            if (!int.TryParse(Port, out int p) || p is < 1 or > 65535) return "Porta TCP entre 1 e 65535.";
            if (IsMaster && string.IsNullOrWhiteSpace(Host)) return "Informe o IP ou nome do Slave (Data Server).";
            if (!IsMaster && !IPAddress.TryParse(Host.Trim(), out _)) return "Escutar em: informe um IP local (0.0.0.0 para todas as placas).";
        }
        return null;
    }

    public void ApplyTo(DeviceConfig c)
    {
        c.Name = Name.Trim();
        c.Role = IsMaster ? DeviceRole.Master : DeviceRole.Slave;
        c.Transport = IsRtu ? TransportKind.Rtu : TransportKind.Tcp;
        c.Host = Host.Trim();
        if (int.TryParse(Port, out int p)) c.Port = p;
        c.PortName = PortName.Trim();
        c.BaudRate = BaudRate;
        c.SerialFormat = SerialFormat;
        if (TryParseIds(UnitIds, out var ids)) c.UnitIds = ids;
        c.ResponseTimeout = TimeSpan.FromMilliseconds(int.Parse(TimeoutMs, CultureInfo.InvariantCulture));
        c.FaultAfterFailures = int.Parse(FaultAfter, CultureInfo.InvariantCulture);
        c.AutoReconnect = AutoReconnect;
        c.IgnoreEcho = IgnoreEcho;
        c.ReconnectInterval = TimeSpan.FromSeconds(int.Parse(ReconnectSeconds, CultureInfo.InvariantCulture));
        if (IsRtu)
        {
            c.RtuSilenceMs = !SilenceAuto && NumberCulture.TryParse(SilenceMs, out var sil) ? sil : null;
            if (NumberCulture.TryParse(UsbToleranceMs, out var usb)) c.RtuUsbToleranceMs = usb;
            if (int.TryParse(InterRequestDelayMs, out int dl)) c.RtuInterRequestDelayMs = dl;
            if (int.TryParse(Retries, out int rt)) c.RtuRetries = rt;
            c.RtuRts = Rts.Mode;
            c.RtuDtr = Dtr;
        }
    }

    public DeviceConfig ToConfig()
    {
        var c = new DeviceConfig();
        ApplyTo(c);
        return c;
    }

    internal static bool TryParseIds(string text, out List<byte> ids)
    {
        ids = [];
        foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Contains('-'))
            {
                var ab = part.Split('-');
                if (ab.Length != 2 || !byte.TryParse(ab[0], out var a) || !byte.TryParse(ab[1], out var b) || a > b || b > 247) return false;
                for (int i = a; i <= b; i++) ids.Add((byte)i);
            }
            else if (byte.TryParse(part, out var v) && v <= 247) ids.Add(v);
            else return false;
        }
        ids = ids.Distinct().ToList();
        return true;
    }
}
