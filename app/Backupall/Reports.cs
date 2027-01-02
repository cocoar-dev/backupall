using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Backupall;

/// <param name="State">current, failed, overdue, waiting (for its first backup), or as in <see cref="Assignment"/> when no schedule secures it.</param>
/// <param name="ScheduleId">What secures it at the moment. Null when nothing does.</param>
/// <param name="Due">When the newest backup had to begin.</param>
/// <param name="Proven">Whether the newest backup passed its trial. Null when it had none.</param>
public sealed record Source(long ServerId, string Server, string Kind, string Database, string State, long? ScheduleId, DateTimeOffset? Last, DateTimeOffset? Due, DateTimeOffset? Next, string? Message, bool? Proven);

/// <summary>How the backups of what a schedule secures on a server went, day by day.</summary>
public sealed record Protection(long ServerId, long ScheduleId, IReadOnlyList<DayReport> Days);

/// <summary>Runs of one kind that were queued together, such as those of a schedule on a server.</summary>
/// <param name="Schedule">Null for what no schedule made, or one that is no longer known. Then the trigger says more.</param>
public sealed record Batch(string Server, string Kind, string? Schedule, string Trigger, DateTimeOffset Start, DateTimeOffset? End, string[] Databases, string[] Failed, int Cancelled, long Bytes);

/// <summary>The backups of a day.</summary>
/// <param name="Storage">What all backups took at the end of the day, by kind of server. Null when nobody knows.</param>
public sealed record DayReport(DateOnly Date, int Ok, int Failed, int Cancelled, double Seconds, long Bytes, IReadOnlyDictionary<string, long>? Storage);

/// <param name="Open">No backup succeeded after the last failure.</param>
public sealed record Trouble(string Server, string Database, int Count, DateTimeOffset Last, string? Message, bool Open);

/// <summary>What the overview and the reports show, worked out from the runs, the backups and the snapshots.</summary>
public sealed class Reports(Database db, Catalog catalog, Snapshots snapshots)
{
    private const int StripDays = 30;
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(15), Together = TimeSpan.FromMinutes(2);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/summary", (Reports reports) => reports.Summary(DateTimeOffset.UtcNow));
        api.MapGet("/reports", (int? days, string? month, Reports reports) => reports.Report(days, month, DateTimeOffset.UtcNow));
        api.MapGet("/reports/runs.csv", (int? days, string? month, Reports reports) =>
        {
            var (name, text) = reports.Csv(days, month, DateTimeOffset.UtcNow);
            // Excel takes a file for UTF-8 only when it begins with this mark.
            return Results.File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)], "text/csv; charset=utf-8", name);
        });
    }

    public object Summary(DateTimeOffset now)
    {
        snapshots.Take(now);
        var zone = db.Zone;
        var today = now.DayIn(zone);
        var schedules = db.Schedules().ToDictionary(s => s.Id);
        var sources = Sources(now, zone, schedules);
        var from = today.AddDays(1 - StripDays);
        var runs = Runs(from);
        var probes = db.Setting("probes") is { } text ? JsonSerializer.Deserialize<ProbePlan>(text, Json.Web)!.Times?.Next(now, zone) : null;
        return new
        {
            now, sources,
            timeline = Timeline(runs, now, id => schedules.GetValueOrDefault(id)?.Name),
            protection = Protections(sources, runs, from, today, zone),
            nextProbe = probes,
            storage = PerDay([], db.Snapshots(today, today), today, today, db.NotedDays(), zone)[0].Storage,
            perWeek = PerWeek(today),
        };
    }

    private List<Source> Sources(DateTimeOffset now, TimeZoneInfo zone, Dictionary<long, Schedule> schedules)
    {
        var newest = catalog.All.GroupBy(b => (b.Manifest.ServerKey, b.Manifest.Database)).ToDictionary(g => g.Key, g => g.MaxBy(b => b.Manifest.CreatedAt)!);
        var lastRuns = db.LastBackupRuns().Where(r => r.ServerId is not null).ToDictionary(r => (r.ServerId!.Value, r.Database));
        var open = db.OpenRuns().Where(r => r is { Kind: "backup", ServerId: not null }).Select(r => (r.ServerId!.Value, r.Database)).ToHashSet();
        var due = schedules.Values.ToDictionary(s => s.Id, s => (Now: DueAt(s.Times, now, false, zone), Open: DueAt(s.Times, now, true, zone), Next: s.Times.Next(now, zone)));
        var sources = new List<Source>();
        foreach (var server in db.Servers())
        {
            var rules = db.Rules(server.Id);
            var choices = db.Choices(server.Id);
            foreach (var database in db.Databases(server.Id).Where(d => d.GoneAt is null))
            {
                var assignment = Selection.Resolve(database.Name, rules, choices.GetValueOrDefault(database.Name));
                if (assignment.Active && schedules.GetValueOrDefault(assignment.ScheduleId!.Value) is not { Paused: false }) assignment = assignment with { State = "paused" };
                var backup = newest.GetValueOrDefault((server.Key, database.Name));
                var run = lastRuns.GetValueOrDefault((server.Id, database.Name));
                var times = assignment.Active ? due[assignment.ScheduleId!.Value] : default;
                var dueAt = open.Contains((server.Id, database.Name)) ? times.Open : times.Now;
                var state = StateOf(assignment, backup?.Manifest.CreatedAt, run?.Status == "failed", dueAt);
                sources.Add(new(server.Id, server.Name, server.Kind, database.Name, state, assignment.Active ? assignment.ScheduleId : null, backup?.Manifest.CreatedAt, dueAt, times.Next, state == "failed" ? run!.Message : null, backup?.Probe?.Ok));
            }
        }
        return sources;
    }

    /// <summary>Backups made by hand count as well: what matters is whether there was one.</summary>
    public static List<Protection> Protections(IEnumerable<Source> sources, IEnumerable<Run> runs, DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        // A backup from before the first run of the app knows only the name of its server.
        var all = runs.ToList();
        var byId = all.Where(r => r.ServerId is not null).ToLookup(r => (r.ServerId!.Value, r.Database));
        var byName = all.Where(r => r.ServerId is null).ToLookup(r => (r.ServerName, r.Database));
        return sources.Where(s => s.ScheduleId is not null).GroupBy(s => (s.ServerId, ScheduleId: s.ScheduleId!.Value))
            .Select(g => new Protection(g.Key.ServerId, g.Key.ScheduleId, PerDay(g.SelectMany(s => byId[(s.ServerId, s.Database)].Concat(byName[(s.Server, s.Database)])), [], from, to, null, zone))).ToList();
    }

    /// <summary>Whether a database has the backup that its schedule asks for.</summary>
    public static string StateOf(Assignment assignment, DateTimeOffset? last, bool failed, DateTimeOffset? due) =>
        !assignment.Active ? assignment.State : failed ? "failed" : last is null ? "waiting" : last < due ? "overdue" : "current";

    /// <summary>When the newest backup had to begin. One that waits or runs has time until the next one is due.</summary>
    public static DateTimeOffset? DueAt(Times times, DateTimeOffset now, bool open, TimeZoneInfo zone) =>
        times.Previous(now - Grace, zone) is { } due ? open ? times.Previous(due, zone) : due : null;

    /// <summary>The last 24 hours.</summary>
    public static List<Batch> Timeline(IEnumerable<Run> runs, DateTimeOffset now, Func<long, string?> scheduleName)
    {
        var batches = new List<List<Run>>();
        var open = new Dictionary<(string, string, string), List<Run>>();
        foreach (var run in runs.Where(r => r.StartedAt is not null && (r.FinishedAt ?? now) > now.AddDays(-1)).OrderBy(r => r.CreatedAt))
        {
            var key = (run.ServerName, run.Kind, run.Kind == "backup" ? run.Detail ?? run.Trigger : "");
            if (!open.TryGetValue(key, out var batch) || run.CreatedAt - batch[^1].CreatedAt > Together) batches.Add(open[key] = batch = []);
            batch.Add(run);
        }
        return batches.Select(b => new Batch(b[0].ServerName, b[0].Kind, b[0].Kind == "backup" && long.TryParse(b[0].Detail, out var id) ? scheduleName(id) : null, b[0].Trigger,
            b.Min(r => r.StartedAt)!.Value, b.Any(r => r.FinishedAt is null) ? null : b.Max(r => r.FinishedAt), b.Select(r => r.Database).ToArray(),
            b.Where(r => r.Status == "failed").Select(r => r.Database).ToArray(), b.Count(r => r.Status == "cancelled"), b.Sum(r => r.Bytes))).ToList();
    }

    public object Report(int? days, string? month, DateTimeOffset now)
    {
        snapshots.Take(now);
        var zone = db.Zone;
        var today = now.DayIn(zone);
        var first = First(zone) ?? today;
        var (from, to) = Range(days, month, today, first);
        var runs = Runs(from).Where(r => At(r).DayIn(zone) is var day && day >= from && day <= to).ToList();
        var stored = db.Snapshots(from, to);
        var servers = db.Servers().ToDictionary(s => s.Key, s => s.Name);
        var restores = runs.Where(r => r is { Kind: "restore", Status: "ok" }).ToList();
        return new
        {
            from, to, today, first, since = db.SnapshotsSince,
            months = Enumerable.Range(0, 12).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(-i)).Where(m => m.AddMonths(1) > first).Select(m => m.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
            days = PerDay(runs, stored, from, to, db.NotedDays(), zone),
            sources = stored.Where(s => s.Day == to).OrderByDescending(s => s.Bytes)
                .Select(s => new { server = servers.GetValueOrDefault(s.ServerKey) ?? catalog.Of(s.ServerKey, s.Database).FirstOrDefault()?.Manifest.ServerName ?? s.ServerKey, s.Database, s.Kind, s.Count, s.Bytes }),
            problems = Problems(runs),
            probes = new { ok = runs.Count(r => r is { Kind: "probe", Status: "ok" }), failed = runs.Count(r => r is { Kind: "probe", Status: "failed" }) },
            restores = new { ok = restores.Count, failed = runs.Count(r => r is { Kind: "restore", Status: "failed" }), last = restores.Count == 0 ? null : new { restores[^1].Database, at = restores[^1].FinishedAt } },
            perWeek = to == today ? PerWeek(today) : null,
        };
    }

    /// <summary>A line for every run that ended, for a spreadsheet set to German.</summary>
    public (string Name, string Text) Csv(int? days, string? month, DateTimeOffset now)
    {
        var zone = db.Zone;
        var today = now.DayIn(zone);
        var (from, to) = Range(days, month, today, First(zone) ?? today);
        var text = new StringBuilder("Beginn;Ende;Art;Anlass;Server;Datenbank;Status;Dauer in Sekunden;Größe in Byte;Meldung\r\n");
        foreach (var r in Runs(from).Where(r => r.FinishedAt is not null && At(r).DayIn(zone) is var day && day >= from && day <= to).OrderBy(At))
            text.AppendJoin(';', new[]
            {
                Local(At(r)), Local(r.FinishedAt!.Value), r.Kind switch { "backup" => "Backup", "restore" => "Restore", _ => "Probe-Restore" },
                r.Trigger switch { "schedule" => "Zeitplan", "manual" => "von Hand", "before-restore" => "vor Restore", _ => r.Trigger }, r.ServerName, r.Database,
                r.Status switch { "ok" => "fertig", "failed" => "gescheitert", _ => "abgebrochen" }, Math.Round(Seconds(r)).ToString(CultureInfo.InvariantCulture), r.Bytes.ToString(CultureInfo.InvariantCulture), r.Message ?? "",
            }.Select(Field)).Append("\r\n");
        return ($"backupall-{from:yyyy-MM-dd}-{to:yyyy-MM-dd}.csv", text.ToString());

        string Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>Quoted, and never a formula: the names of databases come from elsewhere.</summary>
    public static string Field(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return value.AsSpan().IndexOfAny(";\"\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <param name="noted">The first and the last day with snapshots. One between them without any had no backups.</param>
    public static List<DayReport> PerDay(IEnumerable<Run> runs, IEnumerable<Snapshot> snapshots, DateOnly from, DateOnly to, (DateOnly First, DateOnly Last)? noted, TimeZoneInfo zone)
    {
        var backups = runs.Where(r => r.Kind == "backup").ToLookup(r => At(r).DayIn(zone));
        var stored = snapshots.ToLookup(s => s.Day);
        var days = new List<DayReport>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var ok = backups[day].Where(r => r.Status == "ok").ToList();
            days.Add(new(day, ok.Count, backups[day].Count(r => r.Status == "failed"), backups[day].Count(r => r.Status == "cancelled"), Math.Round(ok.Sum(Seconds), 1), ok.Sum(r => r.Bytes),
                day >= noted?.First && day <= noted?.Last ? stored[day].GroupBy(s => s.Kind).ToDictionary(g => g.Key, g => g.Sum(s => s.Bytes)) : null));
        }
        return days;
    }

    public static List<Trouble> Problems(IEnumerable<Run> runs) => runs.Where(r => r is { Kind: "backup", Status: "ok" or "failed" }).OrderBy(At).GroupBy(r => (r.ServerName, r.Database))
        .Where(g => g.Any(r => r.Status == "failed")).Select(g =>
        {
            var last = g.Last(r => r.Status == "failed");
            return new Trouble(g.Key.ServerName, g.Key.Database, g.Count(r => r.Status == "failed"), At(last), last.Message, g.Last() == last);
        }).OrderByDescending(p => p.Open).ThenByDescending(p => p.Last).ToList();

    /// <summary>The range of a report. Without older data it is shorter than asked for, but never less than a week.</summary>
    public static (DateOnly From, DateOnly To) Range(int? days, string? month, DateOnly today, DateOnly first)
    {
        if (month is not null)
        {
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) || start > today) throw new UserError("Für diesen Monat gibt es keinen Bericht.");
            var end = start.AddMonths(1).AddDays(-1);
            return (start, end < today ? end : today);
        }
        if (days is not (>= 1 and <= 366)) throw new UserError("Ein Bericht geht über 1 bis 366 Tage.");
        var from = today.AddDays(1 - days.Value);
        var week = today.AddDays(-6);
        return (from >= week || from >= first ? from : first < week ? first : week, today);
    }

    /// <summary>
    /// How much more the backups take after a week. Counts only days that were noted as they were: of older ones only the
    /// backups that are left are known, which would look like growth.
    /// </summary>
    private long? PerWeek(DateOnly today)
    {
        if (db.SnapshotsSince is not { } since) return null;
        var from = today.AddDays(-28);
        var days = db.Snapshots(from > since ? from : since, today).GroupBy(s => s.Day).Select(g => (Day: g.Key, Bytes: g.Sum(s => s.Bytes))).ToList();
        return days.Count > 0 && days[^1].Day.DayNumber - days[0].Day.DayNumber is var span and >= 14 ? (days[^1].Bytes - days[0].Bytes) * 7 / span : null;
    }

    private DateOnly? First(TimeZoneInfo zone)
    {
        DateOnly?[] days = [db.NotedDays()?.First, db.FirstRunAt()?.DayIn(zone)];
        return days.Min();
    }

    /// <summary>All runs of these days and a few more. The database of the app may be newer than the backups: before its first run they tell what was done.</summary>
    private List<Run> Runs(DateOnly from)
    {
        var start = new DateTimeOffset(from.AddDays(-2).ToDateTime(default), TimeSpan.Zero);
        var first = db.FirstRunAt();
        return catalog.All.Select(b => b.Manifest).Where(m => m.CreatedAt >= start && (first is null || m.CreatedAt < first)).OrderBy(m => m.CreatedAt)
            .Select(m => new Run(0, "backup", null, m.ServerName, m.Database, "ok", m.Trigger, m.CreatedAt, m.CreatedAt, m.CreatedAt.AddSeconds(m.Seconds), m.StoredBytes(), null, m.Id, null))
            .Concat(db.RunsSince(start)).ToList();
    }

    /// <summary>A run counts for the day on which it began.</summary>
    private static DateTimeOffset At(Run run) => run.StartedAt ?? run.CreatedAt;
    private static double Seconds(Run run) => run is { StartedAt: { } start, FinishedAt: { } end } ? (end - start).TotalSeconds : 0;
}
