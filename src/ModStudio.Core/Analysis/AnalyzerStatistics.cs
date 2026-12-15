using ModStudio.Core.Protocol;

namespace ModStudio.Core.Analysis;

/// <summary>Contadores por escravo (como a janela de estatísticas do Modbus Poll, mas do barramento todo).</summary>
public sealed class UnitStatistics
{
    public byte UnitId { get; init; }
    public long Transactions  { get; internal set; }
    public long Ok            { get; internal set; }
    public long Exceptions    { get; internal set; }
    public long Timeouts      { get; internal set; }
    public long CrcErrors     { get; internal set; }
    public long Invalid       { get; internal set; }
    public long Unsolicited   { get; internal set; }
    public long Broadcasts    { get; internal set; }

    public TimeSpan? MinResponse { get; internal set; }
    public TimeSpan? MaxResponse { get; internal set; }
    private TimeSpan _sumResponse;
    private long     _countResponse;
    public TimeSpan? AvgResponse => _countResponse == 0 ? null : _sumResponse / _countResponse;

    public Dictionary<ExceptionCode, long> ExceptionsByCode { get; } = [];
    public Dictionary<FunctionCode, long>  ByFunction       { get; } = [];

    /// <summary>Fração de transações com resposta boa (0 a 1), sem contar broadcasts e órfãs.</summary>
    public double SuccessRate
    {
        get
        {
            long n = Transactions - Broadcasts - Unsolicited;
            return n <= 0 ? 0 : (double)Ok / n;
        }
    }

    internal void Add(Transaction tr)
    {
        Transactions++;
        switch (tr.Status)
        {
            case TransactionStatus.Ok:          Ok++; break;
            case TransactionStatus.Exception:   Exceptions++; break;
            case TransactionStatus.Timeout:     Timeouts++; break;
            case TransactionStatus.CrcError:    CrcErrors++; break;
            case TransactionStatus.Invalid:     Invalid++; break;
            case TransactionStatus.Unsolicited: Unsolicited++; break;
            case TransactionStatus.Broadcast:   Broadcasts++; break;
        }
        if (tr.Function is FunctionCode fc) ByFunction[fc] = ByFunction.GetValueOrDefault(fc) + 1;
        if (tr.ResponseInfo?.Exception is ExceptionCode ec) ExceptionsByCode[ec] = ExceptionsByCode.GetValueOrDefault(ec) + 1;

        if (tr.Status is TransactionStatus.Ok or TransactionStatus.Exception && tr.ResponseTime is TimeSpan rt)
        {
            _sumResponse += rt; _countResponse++;
            if (MinResponse is null || rt < MinResponse) MinResponse = rt;
            if (MaxResponse is null || rt > MaxResponse) MaxResponse = rt;
        }
    }
}

public sealed class AnalyzerStatistics
{
    private readonly Dictionary<byte, UnitStatistics> _units = [];

    public long Telegrams       { get; private set; }
    public long FrameErrors     { get; private set; }
    public long Bytes           { get; private set; }
    public DateTime? First      { get; private set; }
    public DateTime? Last       { get; private set; }

    public IReadOnlyCollection<UnitStatistics> Units => _units.Values;
    public UnitStatistics? Unit(byte id) => _units.GetValueOrDefault(id);

    /// <summary>Total de todas as unidades.</summary>
    public UnitStatistics Total { get; private set; } = new() { UnitId = 0 };

    internal void AddTelegram(AnalyzedTelegram a)
    {
        Telegrams++;
        Bytes += a.Telegram.Raw.Length;
        if (a.Telegram.HasFrameErrors) FrameErrors++;
        First ??= a.Telegram.Timestamp;
        Last = a.Telegram.Timestamp;
    }

    internal void AddTransaction(Transaction tr)
    {
        Total.Add(tr);
        if (tr.UnitId is not byte id) return;
        if (!_units.TryGetValue(id, out var u)) _units[id] = u = new UnitStatistics { UnitId = id };
        u.Add(tr);
    }

    internal void Reset()
    {
        _units.Clear();
        Total = new() { UnitId = 0 };
        Telegrams = FrameErrors = Bytes = 0;
        First = Last = null;
    }
}
