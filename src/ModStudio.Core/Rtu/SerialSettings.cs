using System.Globalization;

namespace ModStudio.Core.Rtu;

public enum SerialParity { None, Odd, Even, Mark, Space }
public enum SerialStopBits { One, OnePointFive, Two }

/// <summary>
/// Parâmetros da porta serial. O formato compacto "8N1"/"8E1"/"8N2" é o mesmo que o
/// GRTD2000 grava em CommSettings, para reaproveitar telas e configurações.
/// </summary>
public sealed record SerialSettings
{
    public string         PortName { get; init; } = "COM1";
    public int            BaudRate { get; init; } = 9600;
    public int            DataBits { get; init; } = 8;
    public SerialParity   Parity   { get; init; } = SerialParity.None;
    public SerialStopBits StopBits { get; init; } = SerialStopBits.One;

    /// <summary>Bits por caractere na linha: start + dados + paridade + stop.</summary>
    public double BitsPerCharacter =>
        1 + DataBits + (Parity == SerialParity.None ? 0 : 1) +
        StopBits switch { SerialStopBits.One => 1, SerialStopBits.OnePointFive => 1.5, _ => 2 };

    public string Format =>
        $"{DataBits}{Parity switch { SerialParity.None => 'N', SerialParity.Odd => 'O', SerialParity.Even => 'E', SerialParity.Mark => 'M', _ => 'S' }}" +
        StopBits switch { SerialStopBits.One => "1", SerialStopBits.OnePointFive => "1.5", _ => "2" };

    /// <summary>Lê "8N1", "8E1", "7E2", "8N1.5"… (maiúsculas ou minúsculas).</summary>
    public static SerialSettings Parse(string format, string portName = "COM1", int baudRate = 9600)
    {
        string f = format.Trim().ToUpperInvariant();
        if (f.Length < 3 || !char.IsDigit(f[0]))
            throw new FormatException($"Formato serial inválido: '{format}'. Use por exemplo 8N1.");
        int dataBits = f[0] - '0';
        if (dataBits is < 5 or > 8) throw new FormatException($"Bits de dados inválidos em '{format}'.");
        var parity = f[1] switch
        {
            'N' => SerialParity.None, 'O' => SerialParity.Odd, 'E' => SerialParity.Even,
            'M' => SerialParity.Mark, 'S' => SerialParity.Space,
            _   => throw new FormatException($"Paridade inválida em '{format}'."),
        };
        var stop = f[2..] switch
        {
            "1" => SerialStopBits.One, "1.5" or "15" => SerialStopBits.OnePointFive, "2" => SerialStopBits.Two,
            _   => throw new FormatException($"Stop bits inválidos em '{format}'."),
        };
        return new SerialSettings { PortName = portName, BaudRate = baudRate, DataBits = dataBits, Parity = parity, StopBits = stop };
    }

    /// <summary>Porta do System.IO.Ports com estes parâmetros (ainda fechada).</summary>
    public System.IO.Ports.SerialPort CreatePort() => new(PortName, BaudRate,
        Parity switch
        {
            SerialParity.Odd => System.IO.Ports.Parity.Odd, SerialParity.Even => System.IO.Ports.Parity.Even,
            SerialParity.Mark => System.IO.Ports.Parity.Mark, SerialParity.Space => System.IO.Ports.Parity.Space,
            _ => System.IO.Ports.Parity.None,
        },
        DataBits,
        StopBits switch
        {
            SerialStopBits.OnePointFive => System.IO.Ports.StopBits.OnePointFive, SerialStopBits.Two => System.IO.Ports.StopBits.Two,
            _ => System.IO.Ports.StopBits.One,
        });

    public override string ToString() => $"{PortName} {BaudRate.ToString(CultureInfo.InvariantCulture)} {Format}";
}
