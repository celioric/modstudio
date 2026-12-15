using ModStudio.Core.Capture;
using ModStudio.Core.Capture.Network;
using SharpPcap;
using SharpPcap.LibPcap;

namespace ModStudio.Capture.Npcap;

/// <summary>Placa de rede disponível para captura.</summary>
public sealed record CaptureInterface(string Name, string Description, IReadOnlyList<string> Addresses)
{
    public override string ToString() => string.IsNullOrEmpty(Description) ? Name : $"{Description} ({string.Join(", ", Addresses)})";
}

/// <summary>
/// Captura passiva de Modbus TCP numa placa de rede, via Npcap. Aplica um filtro BPF
/// no driver ("tcp port 502" por padrão) para não trazer o resto do tráfego, e
/// entrega telegramas já remontados por conexão.
/// <para>
/// Para ver tráfego entre outros equipamentos é preciso um switch com porta espelho
/// (SPAN) ou um TAP; num switch comum a placa só vê o que é dela.
/// </para>
/// </summary>
public sealed class NetworkCapture : IDisposable
{
    private readonly LibPcapLiveDevice _device;
    private readonly TcpFlowTracker    _tracker;
    private readonly object            _lock = new();
    private PcapFile.Writer?           _rawWriter;

    public NetworkCapture(string interfaceName, IEnumerable<int>? serverPorts = null)
    {
        _device = LibPcapLiveDeviceList.Instance.FirstOrDefault(d => d.Name == interfaceName)
                  ?? throw new ArgumentException($"Placa de rede '{interfaceName}' não encontrada.", nameof(interfaceName));
        _tracker = new TcpFlowTracker(serverPorts);
    }

    /// <summary>Placas que o Npcap enxerga. Lança <see cref="NpcapNotInstalledException"/> sem o Npcap.</summary>
    public static IReadOnlyList<CaptureInterface> ListInterfaces()
    {
        try
        {
            return LibPcapLiveDeviceList.Instance
                .Select(d => new CaptureInterface(d.Name, d.Description ?? d.Interface?.FriendlyName ?? "",
                    d.Addresses.Where(a => a.Addr?.ipAddress is not null).Select(a => a.Addr!.ipAddress!.ToString()).ToArray()))
                .ToArray();
        }
        catch (Exception ex) when (ex is DllNotFoundException or PcapException or TypeInitializationException)
        {
            throw new NpcapNotInstalledException(ex);
        }
    }

    public event Action<Telegram>? TelegramCaptured;
    public long PacketsReceived { get; private set; }
    public long PacketsDropped  => _device.Opened ? _device.Statistics?.DroppedPackets ?? 0 : 0;

    /// <summary>Filtro BPF aplicado no driver. Padrão: as portas de servidor do rastreador.</summary>
    public string? Filter { get; set; }

    /// <summary>Se definido, grava também os pacotes crus num pcap (para abrir no Wireshark).</summary>
    public Stream? RawPcapOutput { get; set; }

    public void Start(bool promiscuous = true)
    {
        _device.OnPacketArrival += OnPacket;
        _device.Open(new DeviceConfiguration
        {
            Mode = promiscuous ? DeviceModes.Promiscuous : DeviceModes.None,
            ReadTimeout = 50,
            Immediate = true,   // entrega cada pacote na hora, sem juntar em blocos
        });
        _device.Filter = Filter ?? string.Join(" or ", _tracker.ServerPorts.Select(p => $"tcp port {p}"));
        if (RawPcapOutput is not null) _rawWriter = new PcapFile.Writer(RawPcapOutput, (uint)_device.LinkType, leaveOpen: true);
        _device.StartCapture();
    }

    public void Stop()
    {
        if (!_device.Opened) return;
        _device.StopCapture();
        _device.OnPacketArrival -= OnPacket;
        _device.Close();
        IReadOnlyList<Telegram> rest;
        lock (_lock) { rest = _tracker.Flush(); _rawWriter?.Dispose(); _rawWriter = null; }
        foreach (var t in rest) TelegramCaptured?.Invoke(t);
    }

    private void OnPacket(object sender, PacketCapture e)
    {
        var raw = e.GetPacket();
        var ts = raw.Timeval.Date.ToUniversalTime();
        IReadOnlyList<Telegram> telegrams;
        lock (_lock)
        {
            PacketsReceived++;
            _rawWriter?.Write(ts, raw.Data);
            var seg = PacketDecoder.DecodeTcp(raw.Data, (uint)raw.LinkLayerType, ts);
            telegrams = seg is null ? [] : _tracker.Process(seg);
        }
        foreach (var t in telegrams) TelegramCaptured?.Invoke(t);
    }

    public void Dispose()
    {
        Stop();
        _device.Dispose();
    }
}

public sealed class NpcapNotInstalledException(Exception inner)
    : Exception("Npcap não encontrado. Instale o Npcap (https://npcap.com) marcando \"WinPcap API-compatible mode\".", inner);
