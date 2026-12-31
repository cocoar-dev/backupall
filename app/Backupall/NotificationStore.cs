using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Backupall;

/// <summary>What a channel needs that is no secret. Home Assistant uses the first two, e-mail the others, a webhook only the host, for display.</summary>
/// <param name="Tls"><c>starttls</c>, <c>tls</c> or <c>none</c>.</param>
public sealed record ChannelSettings(string? Url = null, string? Service = null, string? Host = null, int Port = 587, string Tls = "starttls", string? User = null, string? From = null, string? To = null);

/// <param name="Kind"><c>homeassistant</c>, <c>mail</c> or <c>webhook</c>.</param>
/// <param name="Secret">Encrypted, see <see cref="Secrets"/>: the token, the password, or the whole address of a webhook.</param>
/// <param name="Events">Of <see cref="Notifier.Events"/>.</param>
/// <param name="Summary">Null when the channel gets none.</param>
/// <param name="Since">What happened before is not reported, unless it is still open.</param>
public sealed record Channel(long Id, string Kind, string Name, ChannelSettings Settings, string? Secret, string[] Events, Times? Summary, bool Paused,
    DateTimeOffset Since, DateTimeOffset SummaryCheckedAt, DateTimeOffset? LastOkAt = null, string? LastError = null, DateTimeOffset? LastErrorAt = null);

/// <param name="Kind"><c>problem</c>, <c>recovered</c>, <c>restored</c>, <c>summary</c> or <c>test</c>.</param>
public sealed record Message(string Kind, string Title, string Text, DateTimeOffset At);

/// <param name="State"><c>pending</c>, <c>sent</c> or <c>failed</c>.</param>
public sealed record StoredMessage(long Id, long ChannelId, Message Message, string State, int Attempts, DateTimeOffset NextAt, string? Error);

/// <summary>That a channel was told of a problem, and when. The same problem with another cause is a row of its own.</summary>
public sealed record Told(string Key, string Cause, DateTimeOffset At, long RunId);

public sealed record FinishedRun(long Id, string Kind, long ServerId, string ServerName, string Database, bool Ok, DateTimeOffset At, string? Message);

/// <summary>Since when a backup of a database is expected at these times.</summary>
public sealed record Watch(long ServerId, string Database, string Expects, DateTimeOffset Since);

public sealed class NotificationStore
{
    private readonly Database _db;

    public NotificationStore(Database db)
    {
        _db = db;
        db.Execute("""
            create table if not exists notify_channel (id integer primary key autoincrement, kind text not null, name text not null unique, settings text not null, secret text,
              events text not null, summary text, paused integer not null, since text not null, summary_checked_at text not null, last_ok_at text, last_error text, last_error_at text);
            create table if not exists notify_message (id integer primary key autoincrement, channel_id integer not null references notify_channel on delete cascade, kind text not null,
              title text not null, text text not null, created_at text not null, state text not null default 'pending', attempts integer not null default 0, next_at text not null, error text);
            create table if not exists notify_told (channel_id integer not null references notify_channel on delete cascade, key text not null, cause text not null, at text not null,
              run_id integer not null, primary key (channel_id, key, cause));
            create table if not exists notify_watch (server_id integer not null references server on delete cascade, database text not null, expects text not null, since text not null,
              primary key (server_id, database));
            create index if not exists run_finished on run (kind, server_id, database, id) where status in ('ok', 'failed');
            """);
    }

    // Channels

    public IReadOnlyList<Channel> Channels() => _db.Query("""
        select id, kind, name, settings, secret, events, summary, paused, since, summary_checked_at, last_ok_at, last_error, last_error_at from notify_channel order by name collate nocase
        """, r => new Channel(r.GetInt64(0), r.GetString(1), r.GetString(2), Parse<ChannelSettings>(r.GetString(3)), Database.Text(r, 4), Parse<string[]>(r.GetString(5)),
            Database.Text(r, 6) is { } times ? Parse<Times>(times) : null, r.GetBoolean(7), Database.Time(r, 8)!.Value, Database.Time(r, 9)!.Value, Database.Time(r, 10), Database.Text(r, 11), Database.Time(r, 12)));

    public Channel Channel(long id) => Channels().FirstOrDefault(c => c.Id == id) ?? throw new UserError("Diesen Kanal gibt es nicht mehr.");

    public long Add(Channel c) => _db.Insert("insert into notify_channel (kind, name, settings, secret, events, summary, paused, since, summary_checked_at) values ($0, $1, $2, $3, $4, $5, $6, $7, $8)",
        c.Kind, c.Name, Json_(c.Settings), c.Secret, Json_(c.Events), c.Summary is null ? null : Json_(c.Summary), c.Paused, c.Since, c.SummaryCheckedAt);

    /// <summary>A channel that is switched off forgets what it was told, so that it hears of what is open once it is on again.</summary>
    public void Update(Channel c) => _db.InTransaction(run =>
    {
        run("update notify_channel set name = $1, settings = $2, secret = $3, events = $4, summary = $5, paused = $6, since = $7, summary_checked_at = $8 where id = $0",
            [c.Id, c.Name, Json_(c.Settings), c.Secret, Json_(c.Events), c.Summary is null ? null : Json_(c.Summary), c.Paused, c.Since, c.SummaryCheckedAt]);
        if (c.Paused)
        {
            run("delete from notify_message where channel_id = $0 and state = 'pending'", [c.Id]);
            run("delete from notify_told where channel_id = $0", [c.Id]);
        }
        else run("update notify_message set next_at = $1 where channel_id = $0 and state = 'pending'", [c.Id, DateTimeOffset.UtcNow]);
    });

    public void Delete(long id) => _db.Execute("delete from notify_channel where id = $0", id);

    public void SetResult(long channelId, string? error, DateTimeOffset at)
    {
        if (error is null) _db.Execute("update notify_channel set last_ok_at = $1 where id = $0", channelId, at);
        else _db.Execute("update notify_channel set last_error = $1, last_error_at = $2 where id = $0", channelId, error, at);
    }

    public void SetSummaryChecked(long channelId, DateTimeOffset at) => _db.Execute("update notify_channel set summary_checked_at = $1 where id = $0", channelId, at);

    // What is to be sent

    /// <summary>Keeps the message together with what the channel then knows, so that a stop of the app loses neither.</summary>
    public void Report(long channelId, Message? message, IEnumerable<Told> told, IEnumerable<string> forget) => _db.InTransaction(run =>
    {
        if (message is not null)
            run("insert into notify_message (channel_id, kind, title, text, created_at, next_at) values ($0, $1, $2, $3, $4, $4)", [channelId, message.Kind, message.Title, message.Text, message.At]);
        foreach (var t in told)
            run("insert into notify_told values ($0, $1, $2, $3, $4) on conflict (channel_id, key, cause) do update set at = $3, run_id = $4", [channelId, t.Key, t.Cause, t.At, t.RunId]);
        foreach (var key in forget) run("delete from notify_told where channel_id = $0 and key = $1", [channelId, key]);
    });

    public IReadOnlyList<Told> Told(long channelId) => _db.Query("select key, cause, at, run_id from notify_told where channel_id = $0",
        r => new Told(r.GetString(0), r.GetString(1), Database.Time(r, 2)!.Value, r.GetInt64(3)), channelId);

    private const string MessageColumns = "select id, channel_id, kind, title, text, created_at, state, attempts, next_at, error from notify_message ";

    public IReadOnlyList<StoredMessage> Pending(long channelId) => _db.Query(MessageColumns + "where channel_id = $0 and state = 'pending' order by id", ReadMessage, channelId);
    public IReadOnlyList<StoredMessage> Recent(int limit) => _db.Query(MessageColumns + "order by id desc limit $0", ReadMessage, limit);
    public void EndMessage(long id, string state, string? error) => _db.Execute("update notify_message set state = $1, error = $2, attempts = attempts + 1 where id = $0", id, state, error);

    /// <summary>The messages behind it wait as long, so that they arrive in their order.</summary>
    public void Postpone(StoredMessage m, DateTimeOffset until, string error) => _db.InTransaction(run =>
    {
        run("update notify_message set attempts = attempts + 1, error = $1 where id = $0", [m.Id, error]);
        run("update notify_message set next_at = $1 where channel_id = $0 and state = 'pending'", [m.ChannelId, until]);
    });

    public void Trim(DateTimeOffset now)
    {
        _db.Execute("delete from notify_message where state <> 'pending' and created_at < $0", now.AddDays(-90));
        _db.Execute("delete from notify_told where key like 'restore%' and at < $0", now.AddDays(-7));
    }

    // What the runs came to

    private const string FinishedColumns = "select id, kind, server_id, server_name, database, status = 'ok', finished_at, message from run where status in ('ok', 'failed') and server_id is not null ";

    public IReadOnlyList<FinishedRun> LastFinished() => _db.Query(FinishedColumns +
        "and id in (select max(id) from run where kind in ('backup', 'probe') and status in ('ok', 'failed') group by kind, server_id, database)", ReadFinished);
    public IReadOnlyList<FinishedRun> Restores(DateTimeOffset after) => _db.Query(FinishedColumns + "and kind = 'restore' and finished_at > $0 order by id", ReadFinished, after);
    public IReadOnlyDictionary<(string Kind, string Status), long> Counts(DateTimeOffset after) => _db.Query(
        "select kind, status, count(*) from run where status in ('ok', 'failed') and finished_at > $0 group by kind, status", r => (Key: (r.GetString(0), r.GetString(1)), Count: r.GetInt64(2)), after).ToDictionary(p => p.Key, p => p.Count);

    public IReadOnlyDictionary<(long, string), Watch> Watches() => _db.Query("select server_id, database, expects, since from notify_watch",
        r => new Watch(r.GetInt64(0), r.GetString(1), r.GetString(2), Database.Time(r, 3)!.Value)).ToDictionary(w => (w.ServerId, w.Database));

    public void SetWatches(IReadOnlyCollection<Watch> changed, IReadOnlyCollection<Watch> gone)
    {
        if (changed.Count + gone.Count == 0) return;
        _db.InTransaction(run =>
        {
            foreach (var w in changed) run("insert into notify_watch values ($0, $1, $2, $3) on conflict (server_id, database) do update set expects = $2, since = $3", [w.ServerId, w.Database, w.Expects, w.Since]);
            foreach (var w in gone) run("delete from notify_watch where server_id = $0 and database = $1", [w.ServerId, w.Database]);
        });
    }

    private static StoredMessage ReadMessage(SqliteDataReader r) => new(r.GetInt64(0), r.GetInt64(1), new(r.GetString(2), r.GetString(3), r.GetString(4), Database.Time(r, 5)!.Value),
        r.GetString(6), r.GetInt32(7), Database.Time(r, 8)!.Value, Database.Text(r, 9));
    private static FinishedRun ReadFinished(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetBoolean(5), Database.Time(r, 6)!.Value, Database.Text(r, 7));
    private static string Json_<T>(T value) => JsonSerializer.Serialize(value, Json.Web);
    private static T Parse<T>(string text) => JsonSerializer.Deserialize<T>(text, Json.Web)!;
}
