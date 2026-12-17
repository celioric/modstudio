using System.Text.Json.Serialization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Data;
using ModStudio.Core.Protocol;
using ModStudio.Core.Master;
using ModStudio.Core.Rtu;
using ModStudio.Core.Slave;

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

    /// <summary>Mestre RTU: descarta o eco do próprio pedido (RS-485 a 2 fios sem supressão de eco).</summary>
    public bool IgnoreEcho { get; set; }

    // RTU avançado. Os padrões repetem o comportamento de sempre (ver RtuLinkOptions).
    /// <summary>Silêncio entre frames em ms. Nulo = automático (t3.5, mínimo 5 ms no Master e 3 ms no Slave).</summary>
    public double? RtuSilenceMs { get; set; }
    /// <summary>Espera extra por frame incompleto (conversor USB), em ms.</summary>
    public double  RtuUsbToleranceMs { get; set; } = 20;
    /// <summary>Master: pausa mínima entre pedidos, em ms (0 = só o t3.5).</summary>
    public int     RtuInterRequestDelayMs { get; set; }
    /// <summary>Master: novas tentativas antes de contar uma leitura como falha.</summary>
    public int     RtuRetries { get; set; }
    public RtsMode RtuRts { get; set; } = RtsMode.Off;
    public bool    RtuDtr { get; set; }

    [JsonIgnore]
    public RtuLinkOptions LinkOptions => new()
    {
        Silence           = RtuSilenceMs is { } s ? TimeSpan.FromMilliseconds(s) : null,
        UsbTolerance      = TimeSpan.FromMilliseconds(RtuUsbToleranceMs),
        InterRequestDelay = TimeSpan.FromMilliseconds(RtuInterRequestDelayMs),
        Rts               = RtuRts,
        Dtr               = RtuDtr,
    };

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
    /// <summary>Escravo: fração (0–1) de pedidos ignorados, para simular timeout.</summary>
    public double SlaveNoResponseRate { get; set; }
    /// <summary>Escravo: fração (0–1) de respostas com CRC errado (RTU).</summary>
    public double SlaveCorruptCrcRate { get; set; }
    /// <summary>Escravo: responder sempre com esta exceção (nulo = normal).</summary>
    public ExceptionCode? SlaveForcedException { get; set; }
    /// <summary>Escravo: fora destas faixas responde exceção 02. Vazio = mapa inteiro válido.</summary>
    public List<AddressRange> SlaveRanges { get; set; } = [];
    /// <summary>Escravo: endereços que variam sozinhos.</summary>
    public List<RegisterSimulation> Simulations { get; set; } = [];

    /// <summary>Nomes, formatos e unidades dos endereços (tabela de dados, escravo e gráficos).</summary>
    public List<RegisterTag> Tags { get; set; } = [];

    public RegisterTag? FindTag(DataTable table, ushort address) =>
        Tags.FirstOrDefault(t => t.Table == table && t.Address == address);

    [JsonIgnore]
    public SerialSettings Serial => SerialSettings.Parse(SerialFormat, PortName, BaudRate);

    [JsonIgnore]
    public string Summary => Transport == TransportKind.Tcp
        ? $"{(Role == DeviceRole.Master ? "Master (Data Client)" : "Slave (Data Server)")} TCP {Host}:{Port}"
        : $"{(Role == DeviceRole.Master ? "Master (Data Client)" : "Slave (Data Server)")} RTU {PortName} {BaudRate} {SerialFormat}";
}

public sealed record InitialValue(DataTable Table, ushort Address, ushort Value);

/// <summary>Faixa de endereços de uma tabela (0-based, como no protocolo).</summary>
public sealed record AddressRange(DataTable Table, ushort Start, int Count)
{
    public bool Contains(ushort address) => address >= Start && address < Start + Count;
}
