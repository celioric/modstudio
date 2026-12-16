using Microsoft.Data.Sqlite;
using ModStudio.Core.Analysis;
using ModStudio.Core.Capture;
using ModStudio.Core.Protocol;

namespace ModStudio.Storage;

/// <summary>Telegrama como foi gravado no banco.</summary>
public sealed record StoredTelegram(
    long Id, DateTime Timestamp, string? Channel, TransportKind Transport, TelegramSource Source,
    PduDirection? Direction, byte? UnitId, ushort? TransactionId, byte? Function, byte[] Raw,
    string? Summary, TransactionStatus? Status, double? ResponseTimeMs, string? Errors);

/// <summary>Série disponível para gráfico: um endereço de um escravo num canal.</summary>
public sealed record SeriesInfo(string Channel, byte UnitId, DataTable Table, ushort Address, long Count, DateTime First, DateTime Last);

/// <summary>
/// Banco SQLite de uma sessão. Horários em ticks UTC (inteiro), para ordenar e filtrar
/// por índice sem conversão. Gravação em lote dentro de transação: milhares de
/// telegramas por segundo sem travar a captura.
/// </summary>
public sealed class CaptureStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly bool _deleteOnDispose;
    /// <summary>Uma conexão só: a gravação (outra thread) e as consultas da tela se revezam.</summary>
    private readonly Lock _gate = new();

    public string Path { get; }

    public CaptureStore(string path, bool deleteOnDispose = false)
    {
        Path = path;
        _deleteOnDispose = deleteOnDispose;
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        CreateSchema();
    }

    /// <summary>Banco temporário em %TEMP%\ModStudio, apagado ao fechar (gráficos da sessão).</summary>
    public static CaptureStore CreateTemporary(string? directory = null)
    {
        string dir = directory ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ModStudio");
        Directory.CreateDirectory(dir);
        DeleteOrphans(dir);
        return new CaptureStore(System.IO.Path.Combine(dir, $"sessao-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.db"), deleteOnDispose: true);
    }

    /// <summary>
    /// Apaga bases de sessões que não fecharam direito (programa encerrado à força, queda de
    /// energia). Só as de processos que não existem mais: outra janela do ModStudio aberta
    /// continua com a dela. No Windows um arquivo em uso também não deixa apagar.
    /// </summary>
    internal static int DeleteOrphans(string dir)
    {
        int deleted = 0;
        foreach (var db in Directory.EnumerateFiles(dir, "sessao-*.db"))
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(db);
            if (!int.TryParse(name[(name.LastIndexOf('-') + 1)..], out int pid) || pid == Environment.ProcessId || ProcessAlive(pid)) continue;
            try
            {
                foreach (var f in new[] { db, db + "-wal", db + "-shm" })
                    if (File.Exists(f)) File.Delete(f);
                deleted++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* em uso: fica para a próxima */ }
        }
        return deleted;
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private void CreateSchema() => Exec("""
        CREATE TABLE IF NOT EXISTS telegram (
            id          INTEGER PRIMARY KEY,
            ts          INTEGER NOT NULL,
            channel     TEXT,
            transport   INTEGER NOT NULL,
            source      INTEGER NOT NULL,
            direction   INTEGER,
            unit        INTEGER,
            tid         INTEGER,
            fc          INTEGER,
            raw         BLOB NOT NULL,
            summary     TEXT,
            tx_id       INTEGER,
            status      INTEGER,
            rt_us       INTEGER,
            errors      TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_telegram_ts   ON telegram(ts);
        CREATE INDEX IF NOT EXISTS ix_telegram_unit ON telegram(unit, ts);

        CREATE TABLE IF NOT EXISTS sample (
            channel  TEXT    NOT NULL,
            unit     INTEGER NOT NULL,
            tbl      INTEGER NOT NULL,
            address  INTEGER NOT NULL,
            ts       INTEGER NOT NULL,
            value    INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_sample_series ON sample(channel, unit, tbl, address, ts);
        """);

    // ── Gravação ─────────────────────────────────────────────────────────────

    public void AddTelegrams(IEnumerable<AnalyzedTelegram> telegrams)
    {
        using var scope = _gate.EnterScope();
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO telegram (ts, channel, transport, source, direction, unit, tid, fc, raw, summary, tx_id, status, rt_us, errors)
            VALUES ($ts, $ch, $tr, $src, $dir, $unit, $tid, $fc, $raw, $sum, $txid, $st, $rt, $err)
            """;
        var p = new[] { "$ts", "$ch", "$tr", "$src", "$dir", "$unit", "$tid", "$fc", "$raw", "$sum", "$txid", "$st", "$rt", "$err" }
            .Select(n => cmd.Parameters.Add(new SqliteParameter { ParameterName = n })).ToArray();
        cmd.Prepare();

        foreach (var a in telegrams)
        {
            var t = a.Telegram;
            var tr = a.Transaction;
            bool isRsp = a.Direction == PduDirection.Response;
            p[0].Value  = t.Timestamp.Ticks;
            p[1].Value  = (object?)(t.Channel ?? t.Endpoint) ?? DBNull.Value;
            p[2].Value  = (int)t.Transport;
            p[3].Value  = (int)t.Source;
            p[4].Value  = a.Direction is null ? DBNull.Value : (int)a.Direction;
            p[5].Value  = t.UnitId is null ? DBNull.Value : (int)t.UnitId;
            p[6].Value  = t.TransactionId is null ? DBNull.Value : (int)t.TransactionId;
            p[7].Value  = t.Pdu is null ? DBNull.Value : (int)t.Pdu.RawFunction;
            p[8].Value  = t.Raw;
            p[9].Value  = (object?)a.Info?.Summary ?? DBNull.Value;
            p[10].Value = tr is null ? DBNull.Value : tr.Id;
            p[11].Value = tr is null || !tr.IsComplete ? DBNull.Value : (int)tr.Status;
            p[12].Value = isRsp && tr?.ResponseTime is TimeSpan rt ? (long)(rt.Ticks / 10) : DBNull.Value;
            string errors = string.Join(" | ", a.Errors);
            p[13].Value = errors.Length == 0 ? DBNull.Value : errors;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// Atualiza o status de um pedido que só foi decidido depois de gravado
    /// (timeout: o pedido foi gravado como pendente).
    /// </summary>
    public void UpdateTransactionStatus(Transaction tr)
    {
        using var scope = _gate.EnterScope();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "UPDATE telegram SET status = $st, errors = COALESCE(errors || ' | ', '') || $err WHERE tx_id = $id AND direction = 0";
        cmd.Parameters.AddWithValue("$st", (int)tr.Status);
        cmd.Parameters.AddWithValue("$err", string.Join(" | ", tr.Errors));
        cmd.Parameters.AddWithValue("$id", tr.Id);
        cmd.ExecuteNonQuery();
    }

    public void AddSamples(IEnumerable<ValueSample> samples)
    {
        using var scope = _gate.EnterScope();
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO sample (channel, unit, tbl, address, ts, value) VALUES ($ch, $u, $t, $a, $ts, $v)";
        var ch = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$ch" });
        var u  = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$u" });
        var tb = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$t" });
        var ad = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$a" });
        var ts = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$ts" });
        var v  = cmd.Parameters.Add(new SqliteParameter { ParameterName = "$v" });
        cmd.Prepare();
        foreach (var s in samples)
        {
            ch.Value = s.Channel; u.Value = (int)s.UnitId; tb.Value = (int)s.Table; ad.Value = (int)s.Address;
            ts.Value = s.Timestamp.Ticks; v.Value = (int)s.Value;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ── Consulta ─────────────────────────────────────────────────────────────

    public long CountTelegrams()
    {
        using var scope = _gate.EnterScope();
        return (long)Scalar("SELECT COUNT(*) FROM telegram")!;
    }

    public IReadOnlyList<StoredTelegram> QueryTelegrams(DateTime? from = null, DateTime? to = null, byte? unit = null,
                                                        bool onlyErrors = false, int limit = 1000, long afterId = 0)
    {
        using var scope = _gate.EnterScope();
        using var cmd = _db.CreateCommand();
        var where = new List<string> { "id > $after" };
        cmd.Parameters.AddWithValue("$after", afterId);
        if (from is DateTime f) { where.Add("ts >= $from"); cmd.Parameters.AddWithValue("$from", f.Ticks); }
        if (to is DateTime t)   { where.Add("ts <= $to");   cmd.Parameters.AddWithValue("$to", t.Ticks); }
        if (unit is byte u)     { where.Add("unit = $unit"); cmd.Parameters.AddWithValue("$unit", (int)u); }
        if (onlyErrors)         where.Add("errors IS NOT NULL");
        cmd.CommandText = $"SELECT id, ts, channel, transport, source, direction, unit, tid, fc, raw, summary, status, rt_us, errors FROM telegram WHERE {string.Join(" AND ", where)} ORDER BY id LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<StoredTelegram>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new StoredTelegram(
                r.GetInt64(0), new DateTime(r.GetInt64(1), DateTimeKind.Utc), r.IsDBNull(2) ? null : r.GetString(2),
                (TransportKind)r.GetInt32(3), (TelegramSource)r.GetInt32(4),
                r.IsDBNull(5) ? null : (PduDirection)r.GetInt32(5), r.IsDBNull(6) ? null : (byte)r.GetInt32(6),
                r.IsDBNull(7) ? null : (ushort)r.GetInt32(7), r.IsDBNull(8) ? null : (byte)r.GetInt32(8),
                (byte[])r.GetValue(9), r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : (TransactionStatus)r.GetInt32(11), r.IsDBNull(12) ? null : r.GetInt64(12) / 1000.0,
                r.IsDBNull(13) ? null : r.GetString(13)));
        }
        return list;
    }

    public IReadOnlyList<SeriesInfo> ListSeries()
    {
        using var scope = _gate.EnterScope();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT channel, unit, tbl, address, COUNT(*), MIN(ts), MAX(ts) FROM sample GROUP BY channel, unit, tbl, address ORDER BY channel, unit, tbl, address";
        var list = new List<SeriesInfo>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SeriesInfo(r.GetString(0), (byte)r.GetInt32(1), (DataTable)r.GetInt32(2), (ushort)r.GetInt32(3), r.GetInt64(4),
                                    new DateTime(r.GetInt64(5), DateTimeKind.Utc), new DateTime(r.GetInt64(6), DateTimeKind.Utc)));
        return list;
    }

    /// <summary>
    /// Pontos de uma série. Com <paramref name="maxPoints"/>, reduz por faixas de tempo
    /// guardando mínimo e máximo de cada faixa, para o gráfico não perder picos.
    /// </summary>
    public IReadOnlyList<(DateTime Timestamp, ushort Value)> GetSeries(string channel, byte unit, DataTable table, ushort address,
                                                                      DateTime? from = null, DateTime? to = null, int? maxPoints = null)
    {
        using var scope = _gate.EnterScope();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT ts, value FROM sample WHERE channel = $ch AND unit = $u AND tbl = $t AND address = $a AND ts >= $from AND ts <= $to ORDER BY ts";
        cmd.Parameters.AddWithValue("$ch", channel);
        cmd.Parameters.AddWithValue("$u", (int)unit);
        cmd.Parameters.AddWithValue("$t", (int)table);
        cmd.Parameters.AddWithValue("$a", (int)address);
        cmd.Parameters.AddWithValue("$from", (from ?? DateTime.MinValue).Ticks);
        cmd.Parameters.AddWithValue("$to", (to ?? DateTime.MaxValue).Ticks);

        var points = new List<(DateTime, ushort)>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) points.Add((new DateTime(r.GetInt64(0), DateTimeKind.Utc), (ushort)r.GetInt32(1)));

        return maxPoints is int max && points.Count > max ? Downsample(points, max) : points;
    }

    private static List<(DateTime, ushort)> Downsample(List<(DateTime T, ushort V)> pts, int maxPoints)
    {
        int buckets = Math.Max(1, maxPoints / 2);
        long t0 = pts[0].T.Ticks, span = Math.Max(1, pts[^1].T.Ticks - t0 + 1);
        var result = new List<(DateTime, ushort)>(maxPoints);
        int i = 0;
        for (int b = 0; b < buckets && i < pts.Count; b++)
        {
            long end = t0 + span * (b + 1) / buckets;
            (DateTime T, ushort V)? min = null, max = null;
            for (; i < pts.Count && pts[i].T.Ticks < end; i++)
            {
                if (min is null || pts[i].V < min.Value.V) min = pts[i];
                if (max is null || pts[i].V > max.Value.V) max = pts[i];
            }
            if (min is null) continue;
            if (min.Value.T <= max!.Value.T) { result.Add(min.Value); if (max != min) result.Add(max.Value); }
            else { result.Add(max.Value); result.Add(min.Value); }
        }
        return result;
    }

    /// <summary>Apaga dados mais antigos (janela deslizante em captura longa).</summary>
    public void PurgeOlderThan(DateTime limit)
    {
        using var scope = _gate.EnterScope();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "DELETE FROM telegram WHERE ts < $l; DELETE FROM sample WHERE ts < $l;";
        cmd.Parameters.AddWithValue("$l", limit.Ticks);
        cmd.ExecuteNonQuery();
    }

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose()
    {
        using var scope = _gate.EnterScope();
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        if (_deleteOnDispose)
            foreach (var f in new[] { Path, Path + "-wal", Path + "-shm" })
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
