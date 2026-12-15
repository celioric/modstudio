using System.Globalization;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using ModStudio.Core.Capture;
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
        RefreshPorts();
    }

    public override string Title => _isNew ? "Adicionar device" : "Editar device";
    public override string ConfirmText => _isNew ? "Adicionar e colocar online" : "Salvar";
    public override double Width => 640;
    public bool IsNew => _isNew;

    [ObservableProperty] private string _name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSlave), nameof(HostLabel), nameof(UnitIdsLabel), nameof(Hint))]
    private bool _isMaster;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTcp), nameof(Hint))]
    private bool _isRtu;
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _portName;
    [ObservableProperty] private int _baudRate;
    [ObservableProperty] private string _serialFormat;
    [ObservableProperty] private string _unitIds;
    [ObservableProperty] private string _timeoutMs;
    [ObservableProperty] private string _faultAfter;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private bool _ignoreEcho;
    [ObservableProperty] private string _reconnectSeconds;
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool _testOk;

    public bool IsSlave { get => !IsMaster; set => IsMaster = !value; }
    public bool IsTcp   { get => !IsRtu;    set => IsRtu = !value; }

    public string HostLabel    => IsMaster ? "Endereço IP do escravo" : "Escutar em (IP local; 0.0.0.0 = todas as placas)";
    public string UnitIdsLabel => IsMaster ? "ID do escravo (padrão das leituras)" : "IDs que o escravo responde";
    public string Hint => IsMaster
        ? "Depois de adicionado, o device aparece na barra lateral. As leituras são criadas na Tabela de dados."
        : "O mapa de registradores começa zerado. Monte as faixas e simulações na tela Simulador de escravo.";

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
        if (!TryParseIds(UnitIds, out var ids) || ids.Count == 0) return "IDs de escravo: números de 0 a 247 separados por vírgula.";
        if (IsMaster && ids.Count > 1) return "No mestre, informe um ID só (o padrão das leituras).";
        if (!int.TryParse(TimeoutMs, out int to) || to is < 10 or > 60000) return "Timeout entre 10 e 60000 ms.";
        if (!int.TryParse(FaultAfter, out int fa) || fa is < 1 or > 100) return "\"Falha após\" entre 1 e 100 erros seguidos.";
        if (!int.TryParse(ReconnectSeconds, out int rs) || rs is < 1 or > 3600) return "Intervalo de reconexão entre 1 e 3600 s.";
        if (IsRtu)
        {
            if (string.IsNullOrWhiteSpace(PortName)) return "Escolha a porta serial.";
            try { SerialSettings.Parse(SerialFormat, PortName, BaudRate); }
            catch (Exception e) when (e is FormatException or ArgumentException) { return $"Formato serial inválido: {e.Message}"; }
        }
        else
        {
            if (!int.TryParse(Port, out int p) || p is < 1 or > 65535) return "Porta TCP entre 1 e 65535.";
            if (IsMaster && string.IsNullOrWhiteSpace(Host)) return "Informe o IP ou nome do escravo.";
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
