using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Backupall;

/// <summary>What the app itself keeps: servers, rules, schedules and the history of runs. Backups are not in it, see <see cref="Catalog"/>.</summary>
public sealed partial class Database
{
    private readonly string _connection;

    public Database(Options options)
    {
        Directory.CreateDirectory(options.DataFolder);
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(options.DataFolder, "backupall.db"), ForeignKeys = true }.ToString();
        Execute("""
            pragma journal_mode = wal;
            create table if not exists setting (key text primary key, value text not null);
            create table if not exists server (id integer primary key autoincrement, key text not null unique, name text not null unique,
              host text not null, port integer not null, username text not null, password text not null, parallel integer not null,
              error text, checked_at text);
            create table if not exists schedule (id integer primary key autoincrement, name text not null unique, times text not null, retention text not null,
              paused integer not null, checked_at text not null);
            create table if not exists rule (id integer primary key autoincrement, server_id integer not null references server on delete cascade,
              position integer not null, pattern text not null, schedule_id integer not null references schedule, paused integer not null);
            create table if not exists known_database (server_id integer not null references server on delete cascade, name text not null,
              size integer not null, gone_at text, primary key (server_id, name));
            create table if not exists choice (server_id integer not null references server on delete cascade, database text not null, mode text not null,
              schedule_id integer references schedule, paused integer not null, primary key (server_id, database));
            create table if not exists run (id integer primary key autoincrement, kind text not null, server_id integer references server on delete set null,
              server_name text not null, database text not null, status text not null, trigger text not null, created_at text not null, started_at text,
              finished_at text, bytes integer not null default 0, message text, backup_id text, detail text);
            create index if not exists run_status on run (status);
            create index if not exists run_created on run (created_at);
            create table if not exists snapshot (day text not null, server_key text not null, database text not null, kind text not null,
              count integer not null, bytes integer not null, primary key (day, server_key, database)) without rowid;
            """);
        AddColumn("server", "kind", "text not null default 'postgres'");
        AddColumn("server", "region", "text");
    }

    /// <summary>For what a table gained after the first version. It is not in the statement that creates the table.</summary>
    private void AddColumn(string table, string name, string type)
    {
        if (Query("select 1 from pragma_table_info($0) where name = $1", _ => 1, table, name).Count == 0) Execute($"alter table {table} add column {name} {type}");
    }

    public string? Setting(string key) => Query("select value from setting where key = $0", r => r.GetString(0), key).FirstOrDefault();
    public void SetSetting(string key, string value) => Execute("insert into setting values ($0, $1) on conflict (key) do update set value = $1", key, value);

    public void RemoveSetting(string key) => Execute("delete from setting where key = $0", key);

    public TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(Setting("timeZone") ?? "Europe/Vienna");

    // Servers

    public IReadOnlyList<Server> Servers() => Query("select id, key, name, host, port, username, password, parallel, error, checked_at, kind, region from server order by name collate nocase",
        r => new Server(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.GetInt32(7), Text(r, 8), Time(r, 9), r.GetString(10), Text(r, 11)));
    public Server Server(long id) => Servers().FirstOrDefault(s => s.Id == id) ?? throw new UserError("Diesen Server gibt es nicht mehr.");

    public long AddServer(Server s) => Insert("insert into server (key, name, host, port, username, password, parallel, kind, region) values ($0, $1, $2, $3, $4, $5, $6, $7, $8)",
        s.Key, s.Name, s.Host, s.Port, s.Username, s.Password, s.Parallel, s.Kind, s.Region);
    public void UpdateServer(Server s) => Execute("update server set name = $1, host = $2, port = $3, username = $4, password = $5, parallel = $6, region = $7 where id = $0",
        s.Id, s.Name, s.Host, s.Port, s.Username, s.Password, s.Parallel, s.Region);
    public void SetServerState(long id, string? error) => Execute("update server set error = $1, checked_at = $2 where id = $0", id, error, DateTimeOffset.UtcNow);
    public void DeleteServer(long id) => Execute("delete from server where id = $0", id);

    // Databases of the servers

    public IReadOnlyList<KnownDatabase> Databases(long serverId) => Query("select server_id, name, size, gone_at from known_database where server_id = $0 order by name",
        r => new KnownDatabase(r.GetInt64(0), r.GetString(1), r.GetInt64(2), Time(r, 3)), serverId);

    public void SetDatabases(long serverId, IReadOnlyList<(string Name, long Size)> found) => InTransaction(run =>
    {
        run("update known_database set gone_at = $1 where server_id = $0 and gone_at is null", [serverId, DateTimeOffset.UtcNow]);
        foreach (var (name, size) in found)
            run("insert into known_database (server_id, name, size) values ($0, $1, $2) on conflict (server_id, name) do update set size = $2, gone_at = null", [serverId, name, size]);
    });

    public void SetDatabaseSize(long serverId, string name, long size) => Execute("update known_database set size = $2 where server_id = $0 and name = $1", serverId, name, size);

    public void ForgetDatabase(long serverId, string name) => InTransaction(run =>
    {
        run("delete from known_database where server_id = $0 and name = $1 and gone_at is not null", [serverId, name]);
        run("delete from choice where server_id = $0 and database = $1 and not exists (select 1 from known_database where server_id = $0 and name = $1)", [serverId, name]);
    });

    // Rules and choices

    public IReadOnlyList<Rule> Rules(long serverId) => Query("select id, server_id, position, pattern, schedule_id, paused from rule where server_id = $0 order by position",
        r => new Rule(r.GetInt64(0), r.GetInt64(1), r.GetInt32(2), r.GetString(3), r.GetInt64(4), r.GetBoolean(5)), serverId);

    public void SetRules(long serverId, IReadOnlyList<(string Pattern, long ScheduleId, bool Paused)> rules) => InTransaction(run =>
    {
        run("delete from rule where server_id = $0", [serverId]);
        for (var i = 0; i < rules.Count; i++)
            run("insert into rule (server_id, position, pattern, schedule_id, paused) values ($0, $1, $2, $3, $4)", [serverId, i, rules[i].Pattern, rules[i].ScheduleId, rules[i].Paused]);
    });

    public IReadOnlyDictionary<string, Choice> Choices(long serverId) => Query("select server_id, database, mode, schedule_id, paused from choice where server_id = $0",
        r => new Choice(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3), r.GetBoolean(4)), serverId).ToDictionary(c => c.Database);

    public void SetChoices(IReadOnlyList<Choice> choices) => InTransaction(run =>
    {
        foreach (var c in choices)
            run("insert into choice values ($0, $1, $2, $3, $4) on conflict (server_id, database) do update set mode = $2, schedule_id = $3, paused = $4",
                [c.ServerId, c.Database, c.Mode, c.ScheduleId, c.Paused]);
    });

    // Schedules

    public IReadOnlyList<Schedule> Schedules() => Query("select id, name, times, retention, paused, checked_at from schedule order by name collate nocase",
        r => new Schedule(r.GetInt64(0), r.GetString(1), JsonSerializer.Deserialize<Times>(r.GetString(2), Json.Web)!, JsonSerializer.Deserialize<Retention>(r.GetString(3), Json.Web)!,
            r.GetBoolean(4), Time(r, 5)!.Value));

    public long AddSchedule(Schedule s) => Insert("insert into schedule (name, times, retention, paused, checked_at) values ($0, $1, $2, $3, $4)",
        s.Name, JsonSerializer.Serialize(s.Times, Json.Web), JsonSerializer.Serialize(s.Retention, Json.Web), s.Paused, s.CheckedAt);
    public void UpdateSchedule(Schedule s) => Execute("update schedule set name = $1, times = $2, retention = $3, paused = $4, checked_at = $5 where id = $0",
        s.Id, s.Name, JsonSerializer.Serialize(s.Times, Json.Web), JsonSerializer.Serialize(s.Retention, Json.Web), s.Paused, s.CheckedAt);
    public void SetScheduleChecked(long id, DateTimeOffset at) => Execute("update schedule set checked_at = $1 where id = $0", id, at);
    public void DeleteSchedule(long id)
    {
        if (Query("select 1 from rule where schedule_id = $0 union all select 1 from choice where schedule_id = $0 and mode = 'include'", _ => 1, id).Count > 0)
            throw new UserError("Der Zeitplan wird noch verwendet. Bitte zuerst den Regeln und Datenbanken einen anderen geben.");
        InTransaction(run =>
        {
            run("update choice set schedule_id = null where schedule_id = $0", [id]);
            run("delete from schedule where id = $0", [id]);
        });
    }

    // Runs

    private const string RunColumns = "select id, kind, server_id, server_name, database, status, trigger, created_at, started_at, finished_at, bytes, message, backup_id, detail from run ";

    public IReadOnlyList<Run> RecentRuns(int limit) => Query(RunColumns + "order by id desc limit $0", ReadRun, limit);
    public Run? Run(long id) => Query(RunColumns + "where id = $0", ReadRun, id).FirstOrDefault();
    public IReadOnlyList<Run> OpenRuns() => Query(RunColumns + "where status in ('queued', 'running') order by id", ReadRun);
    public IReadOnlyList<Run> LastBackupRuns() => Query(RunColumns + "where id in (select max(id) from run where kind = 'backup' and status in ('ok', 'failed') group by server_id, database)", ReadRun);

    public long AddRun(string kind, Server server, string database, string trigger, string? backupId, string? detail) =>
        Insert("insert into run (kind, server_id, server_name, database, status, trigger, created_at, backup_id, detail) values ($0, $1, $2, $3, 'queued', $4, $5, $6, $7)",
            kind, server.Id, server.Name, database, trigger, DateTimeOffset.UtcNow, backupId, detail);
    public void StartRun(long id) => Execute("update run set status = 'running', started_at = $1 where id = $0", id, DateTimeOffset.UtcNow);
    public void RequeueRun(long id) => Execute("update run set status = 'queued', started_at = null where id = $0", id);
    public void EndRun(long id, string status, string? message, long bytes, string? backupId) =>
        Execute("update run set status = $1, message = $2, bytes = $3, backup_id = coalesce($4, backup_id), finished_at = $5 where id = $0", id, status, message, bytes, backupId, DateTimeOffset.UtcNow);
    public void TrimRuns() => Execute("delete from run where status not in ('queued', 'running') and created_at < $0", DateTimeOffset.UtcNow.AddYears(-1));

    private static Run ReadRun(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        Time(r, 7)!.Value, Time(r, 8), Time(r, 9), r.GetInt64(10), Text(r, 11), Text(r, 12), Text(r, 13));

    // Access

    internal static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    internal static DateTimeOffset? Time(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, object?[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        for (var i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue($"${i}", values[i] is DateTimeOffset t ? t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : values[i] ?? DBNull.Value);
        return command;
    }

    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values)
    {
        using var connection = Open();
        using var command = Command(connection, null, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    internal void Execute(string sql, params object?[] values)
    {
        using var connection = Open();
        using var command = Command(connection, null, sql, values);
        command.ExecuteNonQuery();
    }

    internal long Insert(string sql, params object?[] values)
    {
        using var connection = Open();
        using var command = Command(connection, null, sql + " returning id", values);
        return (long)command.ExecuteScalar()!;
    }

    internal void InTransaction(Action<Action<string, object?[]>> work)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        work((sql, values) => { using var command = Command(connection, transaction, sql, values); command.ExecuteNonQuery(); });
        transaction.Commit();
    }
}
