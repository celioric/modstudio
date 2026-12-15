using System.Threading.Channels;
using ModStudio.Core.Analysis;

namespace ModStudio.Storage;

/// <summary>
/// Liga o analisador ao banco: recebe telegramas e transações pelos eventos e grava em
/// lote numa tarefa à parte, para que a captura nunca espere o disco.
/// </summary>
public sealed class CaptureRecorder : IAsyncDisposable
{
    private readonly CaptureStore _store;
    private readonly TelegramAnalyzer _analyzer;
    private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly Task _writer;

    public CaptureRecorder(CaptureStore store, TelegramAnalyzer analyzer, TimeSpan? flushInterval = null)
    {
        _store = store;
        _analyzer = analyzer;
        FlushInterval = flushInterval ?? TimeSpan.FromMilliseconds(200);
        analyzer.TelegramAnalyzed += OnTelegram;
        analyzer.TransactionCompleted += OnTransaction;
        _writer = Task.Run(WriteLoopAsync);
    }

    public TimeSpan FlushInterval { get; }
    /// <summary>Falha de gravação (disco cheio, por exemplo). A captura continua.</summary>
    public event Action<Exception>? WriteFailed;

    private void OnTelegram(AnalyzedTelegram a) => _queue.Writer.TryWrite(a);
    private void OnTransaction(Transaction t) => _queue.Writer.TryWrite(t);

    private async Task WriteLoopAsync()
    {
        var telegrams = new List<AnalyzedTelegram>();
        var samples = new List<ValueSample>();
        var late = new List<Transaction>();
        var reader = _queue.Reader;

        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            await Task.Delay(FlushInterval).ConfigureAwait(false);   // junta um lote
            while (reader.TryRead(out var item))
            {
                switch (item)
                {
                    case AnalyzedTelegram a: telegrams.Add(a); break;
                    case Transaction t:
                        samples.AddRange(ValueExtractor.Extract(t));
                        // Timeout decidido depois de o pedido ter sido gravado.
                        if (t.Status == TransactionStatus.Timeout) late.Add(t);
                        break;
                }
            }
            try
            {
                if (telegrams.Count > 0) _store.AddTelegrams(telegrams);
                if (samples.Count > 0) _store.AddSamples(samples);
                foreach (var t in late) _store.UpdateTransactionStatus(t);
            }
            catch (Exception ex)
            {
                WriteFailed?.Invoke(ex);
            }
            telegrams.Clear(); samples.Clear(); late.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _analyzer.TelegramAnalyzed -= OnTelegram;
        _analyzer.TransactionCompleted -= OnTransaction;
        _queue.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }
}
