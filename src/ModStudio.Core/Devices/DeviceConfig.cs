using System.Text.Json.Serialization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Master;
using ModStudio.Core.Rtu;

namespace ModStudio.Core.Devices;

public enum DeviceRole
{
    /// <summary>A ferramenta é o mestre (cliente) e consulta o equipamento.</summary>
    Master,
    /// <summary>A ferramenta simula um escravo (servidor).</summary>
    Slave,
}

/// <summary>Configuração persistida de um device da barra lateral.</summary>
public sealed class DeviceConfig
{
    public Guid          Id        { get; set; } = Guid.NewGuid();
    public string        Name      { get; set; } = "Novo device";
    public DeviceRole    Role      { get; set; } = DeviceRole.Master;
    public TransportKind Transport { get; set; } = TransportKind.Tcp;

    // TCP: no mestre, o endereço do escravo; no escravo, a interface onde escutar.
    public string Host { get; set; } = "127.0.0.1";
    public int    Port { get; set; } = 502;

    // RTU
    public string PortName { get; set; } = "COM1";
    public int    BaudRate { get; set; } = 9600;
    /// <summary>"8N1", "8E1"…, o mesmo formato do GRTD2000.</summary>
    public string SerialFormat { get; set; } = "8N1";

    /// <summary>Escravo: endereços atendidos. Mestre: endereço padrão para escritas avulsas.</summary>
    public List<byte> UnitIds { get; set; } = [1];

    public TimeSpan ResponseTimeout   { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>Falhas seguidas no polling até o device ser marcado em falha.</summary>
    public int      FaultAfterFailures { get; set; } = 3;
    public bool     AutoReconnect      { get; set; } = true;
    public TimeSpan ReconnectInterval  { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Mestre: leituras cíclicas.</summary>
    public List<PollDefinition> Polls { get; set; } = [];

    /// <summary>Escravo: valores iniciais do mapa (tabela, endereço, valor).</summary>
    public List<InitialValue> InitialValues { get; set; } = [];

    /// <summary>Escravo: atraso de resposta simulado.</summary>
    public TimeSpan SlaveResponseDelay { get; set; }

    [JsonIgnore]
    public SerialSettings Serial => SerialSettings.Parse(SerialFormat, PortName, BaudRate);

    [JsonIgnore]
    public string Summary => Transport == TransportKind.Tcp
        ? $"{(Role == DeviceRole.Master ? "Mestre" : "Escravo")} TCP {Host}:{Port}"
        : $"{(Role == DeviceRole.Master ? "Mestre" : "Escravo")} RTU {PortName} {BaudRate} {SerialFormat}";
}

public sealed record InitialValue(DataTable Table, ushort Address, ushort Value);
