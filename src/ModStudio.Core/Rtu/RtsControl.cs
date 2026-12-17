using System.Diagnostics;
using System.IO.Ports;

namespace ModStudio.Core.Rtu;

/// <summary>Aplica RTS/DTR na porta e, no modo "ao transmitir", liga o RTS só durante o envio.</summary>
internal sealed class RtsControl
{
    private readonly SerialPort? _port;
    private readonly RtuLinkOptions _options;
    private readonly RtuTiming _timing;

    public RtsControl(SerialPort? port, RtuLinkOptions options, RtuTiming timing)
    {
        _port = port;
        _options = options;
        _timing = timing;
        if (port is null) return;
        port.DtrEnable = options.Dtr;
        port.RtsEnable = options.Rts == RtsMode.On;
    }

    /// <summary>Escreve o frame; no modo Transmit segura o RTS até o último caractere sair da linha.</summary>
    public async Task WriteAsync(Stream stream, byte[] frame, CancellationToken ct)
    {
        if (_port is null || _options.Rts != RtsMode.Transmit)
        {
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return;
        }
        _port.RtsEnable = true;
        try
        {
            var sw = Stopwatch.StartNew();
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            // A serial do Windows devolve antes de os bytes saírem: espera o tempo de linha + 1 caractere.
            var onLine = _timing.TransmissionTime(frame.Length + 1);
            var rest = onLine - sw.Elapsed;
            if (rest > TimeSpan.FromMilliseconds(20)) await Task.Delay(rest - TimeSpan.FromMilliseconds(15), ct).ConfigureAwait(false);
            while (sw.Elapsed < onLine) Thread.SpinWait(50);   // o resto com precisão (Task.Delay tem ~15 ms de granularidade)
        }
        finally { _port.RtsEnable = false; }
    }
}
