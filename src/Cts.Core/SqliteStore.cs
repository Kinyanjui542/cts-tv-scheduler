using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Cts.Core;

/// <summary>Local SQLite storage: media, schedule entries, execution records (dedupe), settings and logs.</summary>
public sealed class SqliteStore : IDisposable
{
    private readonly SqliteConnection _c;
    private readonly object _gate = new();

    /// <param name="dbPath">File path, or ":memory:" for tests.</param>
    public SqliteStore(string dbPath)
    {
        _c = new SqliteConnection($"Data Source={dbPath}");
        _c.Open();
        Exec("""
            CREATE TABLE IF NOT EXISTS media(
              id TEXT PRIMARY KEY, title TEXT NOT NULL, path TEXT NOT NULL,
              duration_seconds INTEGER NOT NULL, category TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS entries(
              id TEXT PRIMARY KEY, title TEXT NOT NULL, media_id TEXT, computer_id TEXT NOT NULL,
              start_time TEXT NOT NULL, duration_seconds INTEGER NOT NULL, recurrence TEXT NOT NULL,
              date TEXT, days TEXT NOT NULL, valid_from TEXT, valid_to TEXT, enabled INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS executions(
              event_id TEXT PRIMARY KEY, status TEXT NOT NULL, executed_utc TEXT NOT NULL, detail TEXT);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS log(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts_utc TEXT NOT NULL, level TEXT NOT NULL,
              event_type TEXT NOT NULL, computer_id TEXT, event_id TEXT, message TEXT NOT NULL);
            """);
    }

    // ---- media -----------------------------------------------------------------------------

    public void UpsertMedia(MediaItem m) => Exec(
        """
        INSERT INTO media(id,title,path,duration_seconds,category) VALUES($id,$t,$p,$d,$c)
        ON CONFLICT(id) DO UPDATE SET title=$t, path=$p, duration_seconds=$d, category=$c
        """,
        ("$id", m.Id), ("$t", m.Title), ("$p", m.Path), ("$d", m.DurationSeconds), ("$c", m.Category));

    public MediaItem? GetMedia(string id) =>
        Query("SELECT id,title,path,duration_seconds,category FROM media WHERE id=$id",
            r => new MediaItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4)),
            ("$id", id)).FirstOrDefault();

    public IReadOnlyList<MediaItem> GetAllMedia() =>
        Query("SELECT id,title,path,duration_seconds,category FROM media ORDER BY title",
            r => new MediaItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4)));

    // ---- schedule entries ------------------------------------------------------------------

    public void UpsertEntry(ScheduleEntry e) => Exec(
        """
        INSERT INTO entries(id,title,media_id,computer_id,start_time,duration_seconds,recurrence,date,days,valid_from,valid_to,enabled)
        VALUES($id,$t,$m,$cp,$st,$d,$rc,$dt,$days,$vf,$vt,$en)
        ON CONFLICT(id) DO UPDATE SET title=$t, media_id=$m, computer_id=$cp, start_time=$st, duration_seconds=$d,
          recurrence=$rc, date=$dt, days=$days, valid_from=$vf, valid_to=$vt, enabled=$en
        """,
        ("$id", e.Id), ("$t", e.Title), ("$m", e.MediaId), ("$cp", e.ComputerId),
        ("$st", e.StartTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
        ("$d", e.DurationSeconds), ("$rc", e.Recurrence.ToString()),
        ("$dt", FormatDate(e.Date)),
        ("$days", string.Join(",", e.Days.Select(d => (int)d))),
        ("$vf", FormatDate(e.ValidFrom)), ("$vt", FormatDate(e.ValidTo)),
        ("$en", e.Enabled ? 1 : 0));

    public void DeleteEntry(string id) => Exec("DELETE FROM entries WHERE id=$id", ("$id", id));

    public IReadOnlyList<ScheduleEntry> GetEntries() =>
        Query("SELECT id,title,media_id,computer_id,start_time,duration_seconds,recurrence,date,days,valid_from,valid_to,enabled FROM entries",
            r => new ScheduleEntry
            {
                Id = r.GetString(0),
                Title = r.GetString(1),
                MediaId = r.IsDBNull(2) ? null : r.GetString(2),
                ComputerId = r.GetString(3),
                StartTime = TimeOnly.ParseExact(r.GetString(4), "HH:mm:ss", CultureInfo.InvariantCulture),
                DurationSeconds = r.GetInt32(5),
                Recurrence = Enum.Parse<RecurrenceKind>(r.GetString(6)),
                Date = ParseDate(r.IsDBNull(7) ? null : r.GetString(7)),
                Days = r.GetString(8).Length == 0
                    ? Array.Empty<DayOfWeek>()
                    : r.GetString(8).Split(',').Select(s => (DayOfWeek)int.Parse(s, CultureInfo.InvariantCulture)).ToArray(),
                ValidFrom = ParseDate(r.IsDBNull(9) ? null : r.GetString(9)),
                ValidTo = ParseDate(r.IsDBNull(10) ? null : r.GetString(10)),
                Enabled = r.GetInt32(11) != 0
            });

    // ---- executions (duplicate protection) -------------------------------------------------

    /// <summary>Atomically claims an event. Returns false if it was already claimed (so it must not run again).</summary>
    public bool TryBeginExecution(string eventId, string status, DateTimeOffset nowUtc, string? detail = null) =>
        Exec("INSERT OR IGNORE INTO executions(event_id,status,executed_utc,detail) VALUES($e,$s,$t,$d)",
            ("$e", eventId), ("$s", status), ("$t", nowUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
            ("$d", detail)) == 1;

    public bool HasExecution(string eventId) =>
        Query("SELECT 1 FROM executions WHERE event_id=$e", r => 1, ("$e", eventId)).Any();

    public string? GetExecutionStatus(string eventId) =>
        Query("SELECT status FROM executions WHERE event_id=$e", r => r.GetString(0), ("$e", eventId)).FirstOrDefault();

    public void SetExecutionStatus(string eventId, string status, string? detail = null) =>
        Exec("UPDATE executions SET status=$s, detail=COALESCE($d, detail) WHERE event_id=$e",
            ("$e", eventId), ("$s", status), ("$d", detail));

    // ---- settings --------------------------------------------------------------------------

    public string? GetSetting(string key) =>
        Query("SELECT value FROM settings WHERE key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();

    public void SetSetting(string key, string value) => Exec(
        "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v",
        ("$k", key), ("$v", value));

    // ---- log -------------------------------------------------------------------------------

    public void AddLog(DateTimeOffset nowUtc, string level, string eventType, string message,
        string? computerId = null, string? eventId = null) => Exec(
        "INSERT INTO log(ts_utc,level,event_type,computer_id,event_id,message) VALUES($t,$l,$et,$c,$e,$m)",
        ("$t", nowUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)), ("$l", level), ("$et", eventType),
        ("$c", computerId), ("$e", eventId), ("$m", message));

    public IReadOnlyList<LogRecord> GetLogs(int limit = 200, string? eventType = null) =>
        Query(
            "SELECT id,ts_utc,level,event_type,computer_id,event_id,message FROM log " +
            "WHERE ($et IS NULL OR event_type=$et) ORDER BY id DESC LIMIT $lim",
            r => new LogRecord(
                r.GetInt64(0),
                DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.GetString(6)),
            ("$et", eventType), ("$lim", limit));

    // ---- helpers ---------------------------------------------------------------------------

    private static string? FormatDate(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? ParseDate(string? s) =>
        s is null ? null : DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private int Exec(string sql, params (string Name, object? Value)[] ps)
    {
        lock (_gate)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            return cmd.ExecuteNonQuery();
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] ps)
    {
        lock (_gate)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    public void Dispose() => _c.Dispose();
}
