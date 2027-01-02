using System.Globalization;

namespace Backupall;

/// <summary>What the backups of a database took at the end of a day.</summary>
public sealed record Snapshot(DateOnly Day, string ServerKey, string Database, string Kind, int Count, long Bytes);

/// <summary>
/// Notes day by day what the backups take. Old ones are removed, so the folder alone does not tell what was there before.
/// The current day changes until it is over, a past one never.
/// </summary>
public sealed class Snapshots(Database db, Catalog catalog, StoreState store, ILogger<Snapshots> log) : BackgroundService
{
    private readonly Lock _taking = new();
    private (DateOnly Day, List<Snapshot> Snapshots) _written = (default, []);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        await Task.Yield();
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { Take(DateTimeOffset.UtcNow); }
            catch (Exception e) { log.LogError(e, "What the backups take could not be noted"); }
        } while (await timer.WaitForNextTickAsync(stopping));
    }

    public void Take(DateTimeOffset now)
    {
        // Without the folder the list of backups may be empty although there are some.
        if (store.Error is null) lock (_taking) Note(now);
    }

    private void Note(DateTimeOffset now)
    {
        var zone = db.Zone;
        var today = now.DayIn(zone);
        var backups = catalog.All.Select(b => (Day: b.Manifest.CreatedAt.DayIn(zone), b.Manifest)).ToList();
        var last = db.SnapshotsUntil;

        List<Snapshot> At(DateOnly day) => backups.Where(b => b.Day <= day).GroupBy(b => (b.Manifest.ServerKey, b.Manifest.Database))
            .Select(g => new Snapshot(day, g.Key.ServerKey, g.Key.Database, g.First().Manifest.Bucket is null ? Server.Postgres : Server.S3, g.Count(), Bytes(day, g.Select(b => b.Manifest))))
            .OrderBy(s => s.ServerKey, StringComparer.Ordinal).ThenBy(s => s.Database, StringComparer.Ordinal).ToList();

        // A state of a bucket that is gone may have brought files that others still need. How much there is now, only the folder says.
        long Bytes(DateOnly day, IEnumerable<Manifest> all) => day == today && all.First() is { Bucket: not null } state ? catalog.StoredSize(state.ServerKey, state.Database) : all.Sum(m => m.StoredBytes());

        var current = At(today);
        if (_written.Day == today && _written.Snapshots.SequenceEqual(current)) return;
        var oldest = today.AddYears(-1);
        if (last is null) db.SnapshotsSince = today;
        else if (db.SnapshotsSince < oldest) db.SnapshotsSince = oldest;
        // Days without the app, and at the first start all days before, are known by the backups that are left.
        var first = last?.AddDays(1) ?? backups.Select(b => b.Day).DefaultIfEmpty(today).Min();
        for (var day = first < oldest ? oldest : first; day < today; day = day.AddDays(1)) db.SetSnapshots(day, At(day));

        db.SetSnapshots(today, current);
        db.TrimSnapshots(oldest);
        db.SnapshotsUntil = today;
        _written = (today, current);
    }
}

public static class Days
{
    public static DateOnly DayIn(this DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
}

public sealed partial class Database
{
    /// <summary>The first and the last day of which is known what the backups took.</summary>
    public (DateOnly First, DateOnly Last)? NotedDays() => SnapshotsSince is { } since && SnapshotsUntil is { } until
        ? (Query("select min(day) from snapshot", r => Day(r, 0))[0] is { } first && first < since ? first : since, until) : null;
    /// <summary>The first day that was noted as it was. Those before were filled in later.</summary>
    public DateOnly? SnapshotsSince { get => DaySetting("snapshotsSince"); set => SetDaySetting("snapshotsSince", value); }
    /// <summary>The last day that was noted, also when there were no backups on it.</summary>
    public DateOnly? SnapshotsUntil { get => DaySetting("snapshotsUntil"); set => SetDaySetting("snapshotsUntil", value); }

    public IReadOnlyList<Snapshot> Snapshots(DateOnly from, DateOnly to) => Query("select day, server_key, database, kind, count, bytes from snapshot where day between $0 and $1 order by day",
        r => new Snapshot(Day(r, 0)!.Value, r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt64(5)), from, to);

    public void SetSnapshots(DateOnly day, IReadOnlyList<Snapshot> snapshots) => InTransaction(run =>
    {
        run("delete from snapshot where day = $0", [day]);
        foreach (var s in snapshots) run("insert into snapshot values ($0, $1, $2, $3, $4, $5)", [day, s.ServerKey, s.Database, s.Kind, s.Count, s.Bytes]);
    });

    public void TrimSnapshots(DateOnly before) => Execute("delete from snapshot where day < $0", before);

    public DateTimeOffset? FirstRunAt() => Query("select min(created_at) from run", r => Time(r, 0))[0];
    public IReadOnlyList<Run> RunsSince(DateTimeOffset from) => Query(RunColumns + "where created_at >= $0 order by id", ReadRun, from);

    private DateOnly? DaySetting(string key) => Setting(key) is { } day ? DateOnly.Parse(day, CultureInfo.InvariantCulture) : null;
    private void SetDaySetting(string key, DateOnly? day) => SetSetting(key, day!.Value.ToString("O", CultureInfo.InvariantCulture));
    private static DateOnly? Day(Microsoft.Data.Sqlite.SqliteDataReader r, int i) => r.IsDBNull(i) ? null : DateOnly.Parse(r.GetString(i), CultureInfo.InvariantCulture);
}
