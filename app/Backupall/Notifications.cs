using System.Globalization;
using System.Text.RegularExpressions;

namespace Backupall;

/// <param name="Key">Names the problem as long as it lasts. A restore is a problem of its own each time.</param>
/// <param name="Scope">What many problems have in common, such as a server that does not answer. A channel hears of it once for all of them.</param>
/// <param name="Lasting">Is reported again while it lasts, also when nothing new ran.</param>
/// <param name="AlsoFailed">An overdue backup whose last run failed: a channel that hears of failures knows already.</param>
public sealed record Problem(string Key, string Event, string What, long? ServerId, string Server, string Database, string Reason, string? Scope, DateTimeOffset At, long RunId, bool Lasting, bool AlsoFailed = false)
{
    public string Cause => Scope ?? Regex.Replace(Reason, @"\d+", "#");
}

/// <summary>
/// Reports what the finished runs came to. It only reads what the others leave in the database, so no run waits for it or
/// fails with it. What a channel knows already is kept there too, see <see cref="NotificationStore"/>.
/// </summary>
public sealed class Notifier(Database db, NotificationStore store, NotificationSender sender, Catalog catalog, StoreState folder, Options options, ILogger<Notifier> log) : BackgroundService
{
    public static readonly string[] Events = ["failed", "overdue", "recovered", "restored"];
    /// <summary>A backup may take this long, or be made up for, before it counts as overdue.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(3);
    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1), LongQuiet = TimeSpan.FromMinutes(5), LongestWait = TimeSpan.FromHours(1);
    // A little more or less than a day, because a nightly run does not end at the same second.
    private static readonly TimeSpan AgainAfterRun = TimeSpan.FromHours(23), AgainAnyway = TimeSpan.FromHours(25);
    private static readonly TimeSpan GiveUp = TimeSpan.FromHours(12);
    private static readonly int[] RetryMinutes = [1, 5, 15, 30, 60];
    private const string Backup = "Backup", ProbeRestore = "Probe-Restore", Restore = "Restore", Folder = "folder";

    private DateTimeOffset? _folderLostAt;

    private sealed record Good(string What, string Server, string Database, DateTimeOffset At, string Text = "");
    private sealed record Situation(IReadOnlyList<Problem> Problems, IReadOnlyDictionary<string, Good> Fine, IReadOnlySet<string> Unsure, IReadOnlyList<(string Key, Good Restore)> Restored,
        IReadOnlyDictionary<long, DateTimeOffset> LastSuccess, bool Running);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        // After a start the scheduler first makes up for what was missed.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stopping))
        {
            try { await Tick(DateTimeOffset.UtcNow, stopping); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Looking for what to report failed"); }
        }
    }

    public async Task Tick(DateTimeOffset now, CancellationToken ct)
    {
        var situation = Look(now);
        var channels = store.Channels().Where(c => !c.Paused).ToList();
        foreach (var channel in channels)
        {
            ReportRecovered(channel, situation, now);
            ReportProblems(channel, situation, now);
            ReportRestored(channel, situation, now);
            Summarize(channel, situation, now);
        }
        store.Trim(now);
        await Task.WhenAll(channels.Select(c => Deliver(c, now, ct)));
    }

    /// <summary>What is wrong right now, and what is known to be fine.</summary>
    private Situation Look(DateTimeOffset now)
    {
        var problems = new List<Problem>();
        var fine = new Dictionary<string, Good>();
        var unsure = new HashSet<string>();
        var servers = db.Servers().ToDictionary(s => s.Id);
        var open = db.OpenRuns();
        var expected = Expected(servers.Values, now);
        var gone = servers.Keys.SelectMany(id => db.Databases(id).Where(d => d.GoneAt is not null).Select(d => (id, d.Name))).ToHashSet();
        var lastSuccess = new Dictionary<long, DateTimeOffset>();
        var failing = new HashSet<(long, string)>();

        foreach (var run in store.LastFinished())
        {
            if (!servers.TryGetValue(run.ServerId, out var server) || (run.Kind == "backup" && gone.Contains((run.ServerId, run.Database)))) continue;
            var (key, what) = ($"{run.Kind}:{run.ServerId}:{run.Database}", run.Kind == "backup" ? Backup : ProbeRestore);
            if (run.Ok)
            {
                fine[key] = new(what, server.Name, run.Database, run.At);
                if (run.Kind == "backup") lastSuccess[run.ServerId] = lastSuccess.TryGetValue(run.ServerId, out var t) && t > run.At ? t : run.At;
                continue;
            }
            if (run.Kind == "backup") failing.Add((run.ServerId, run.Database));
            problems.Add(new(key, "failed", what, run.ServerId, server.Name, run.Database, run.Message ?? "", ScopeOf(run), run.At, run.Id, run.Kind == "backup" && expected.ContainsKey((run.ServerId, run.Database))));
        }
        var restored = new List<(string, Good)>();
        foreach (var run in store.Restores(now.AddDays(-2)))
            if (run.Ok) restored.Add(($"restored:{run.Id}", new(Restore, run.ServerName, run.Database, run.At, run.Message ?? "")));
            else problems.Add(new($"restore:{run.Id}", "failed", Restore, run.ServerId, run.ServerName, run.Database, run.Message ?? "", null, run.At, run.Id, false));

        _folderLostAt = folder.Error is null ? null : _folderLostAt ?? now;
        if (folder.Error is { } error) problems.Add(new(Folder, "overdue", Folder, null, "", "", error, Folder, _folderLostAt!.Value, 0, true));
        else fine[Folder] = new(Folder, "", "", now);

        var newest = catalog.All.GroupBy(b => (b.Manifest.ServerKey, b.Manifest.Database)).ToDictionary(g => g.Key, g => g.Max(b => b.Manifest.CreatedAt));
        foreach (var ((serverId, database), (schedule, since)) in expected)
        {
            var key = $"overdue:{serverId}:{database}";
            var server = servers[serverId];
            DateTimeOffset? last = newest.TryGetValue((server.Key, database), out var at) ? at : null;
            // Without the folder nobody knows, and a backup that is on its way decides it soon.
            if (folder.Error is not null || open.Any(r => r.Kind == "backup" && r.ServerId == serverId && r.Database == database && r.CreatedAt > now.AddDays(-1))) unsure.Add(key);
            else if (schedule.Times.Next(last > since ? last.Value : since, db.Zone) + Grace is { } limit && limit < now)
                problems.Add(new(key, "overdue", Backup, serverId, server.Name, database, last is null ? "Es gibt noch kein Backup." : $"Letztes Backup: {When(last.Value)}.", null, limit, 0, true, failing.Contains((serverId, database))));
            else if (last is not null) fine[key] = new(Backup, server.Name, database, last.Value);
        }
        return new(problems, fine, unsure, restored, lastSuccess, open.Count > 0);
    }

    /// <summary>The databases that a schedule secures, and since when. A schedule that was changed or switched on counts from then on.</summary>
    private Dictionary<(long, string), (Schedule Schedule, DateTimeOffset Since)> Expected(IEnumerable<Server> servers, DateTimeOffset now)
    {
        var schedules = db.Schedules().Where(s => !s.Paused).ToDictionary(s => s.Id);
        var known = store.Watches();
        var expected = new Dictionary<(long, string), (Schedule, DateTimeOffset)>();
        var changed = new List<Watch>();
        foreach (var server in servers)
        {
            var (rules, choices) = (db.Rules(server.Id), db.Choices(server.Id));
            foreach (var database in db.Databases(server.Id).Where(d => d.GoneAt is null))
            {
                var assignment = Selection.Resolve(database.Name, rules, choices.GetValueOrDefault(database.Name));
                if (!assignment.Active || !schedules.TryGetValue(assignment.ScheduleId!.Value, out var schedule)) continue;
                var expects = System.Text.Json.JsonSerializer.Serialize(schedule.Times, Json.Web);
                if (known.GetValueOrDefault((server.Id, database.Name)) is not { } watch || watch.Expects != expects) changed.Add(watch = new(server.Id, database.Name, expects, now));
                expected[(server.Id, database.Name)] = (schedule, watch.Since);
            }
        }
        store.SetWatches(changed, known.Values.Where(w => !expected.ContainsKey((w.ServerId, w.Database))).ToList());
        return expected;
    }

    /// <summary>Known by the messages of <see cref="PgServer"/>, <see cref="Catalog"/> and the tools of PostgreSQL.</summary>
    private static string? ScopeOf(FinishedRun run) =>
        run.Message is not { } message ? null
        : message.StartsWith("Der Backup-Ordner", StringComparison.Ordinal) ? Folder
        : message.Contains("ist nicht erreichbar", StringComparison.Ordinal) || message.Contains("connection to server", StringComparison.Ordinal) ? $"server:{run.ServerId}"
        : null;

    private void ReportProblems(Channel channel, Situation situation, DateTimeOffset now)
    {
        var told = store.Told(channel.Id);
        var byCause = told.ToDictionary(t => (t.Key, t.Cause));
        var fresh = new List<Problem>();
        var again = new List<Problem>();
        var covered = new List<Told>();
        foreach (var p in situation.Problems)
        {
            if (!channel.Events.Contains(p.Event) || (p.AlsoFailed && channel.Events.Contains("failed")) || (!p.Lasting && p.At < channel.Since)) continue;
            if (byCause.TryGetValue((p.Key, p.Cause), out var before))
            {
                if (p.RunId > before.RunId && before.At <= now - AgainAfterRun) fresh.Add(p);
                else if (p.Lasting && before.At <= now - AgainAnyway && !situation.Running) again.Add(p);
                continue;
            }
            var common = p.Scope is null ? null : told.Where(t => t.Cause == p.Scope).MaxBy(t => t.At);
            if (common is not null && common.At > now - AgainAfterRun && !WorkedSince(common.At, p, situation)) covered.Add(common with { Key = p.Key, RunId = p.RunId });
            else fresh.Add(p);
        }
        var due = fresh.Count > 0 && !IsOver(fresh.Select(p => p.At), situation, now) ? [] : fresh.Concat(again).ToList();
        if (due.Count + covered.Count == 0) return;
        var message = due.Count == 0 ? null : NotificationText.Problems(due, due.All(p => told.Any(t => t.Key == p.Key)), now);
        store.Report(channel.Id, message, covered.Concat(due.Select(p => new Told(p.Key, p.Cause, now, p.RunId))), []);
    }

    /// <summary>Then it is another failure of the same server, and not the one the channel knows.</summary>
    private static bool WorkedSince(DateTimeOffset at, Problem p, Situation situation) =>
        situation.LastSuccess.Any(s => (p.Scope == Folder || s.Key == p.ServerId) && s.Value > at);

    private void ReportRecovered(Channel channel, Situation situation, DateTimeOffset now)
    {
        var problems = situation.Problems.Select(p => p.Key).ToHashSet();
        var back = new Dictionary<string, Good>();
        var forget = new List<string>();
        foreach (var group in store.Told(channel.Id).GroupBy(t => t.Key))
        {
            if (problems.Contains(group.Key) || situation.Unsure.Contains(group.Key) || group.Key.StartsWith("restore", StringComparison.Ordinal)) continue;
            // What was excluded or removed in the meantime is no success.
            if (channel.Events.Contains("recovered") && situation.Fine.TryGetValue(group.Key, out var good) && good.At > group.Max(t => t.At)) back[group.Key] = good;
            else forget.Add(group.Key);
        }
        var over = back.Count > 0 && (back.Keys.All(k => k == Folder) || IsOver(back.Where(b => b.Key != Folder).Select(b => b.Value.At), situation, now));
        if (over) forget.AddRange(back.Keys);
        if (forget.Count > 0) store.Report(channel.Id, over ? Recovered(back.Values, now) : null, [], forget);
    }

    private static Message Recovered(IEnumerable<Good> back, DateTimeOffset now) =>
        NotificationText.Recovered(back.Any(g => g.What == Folder), back.Where(g => g.What != Folder).Select(g => (g.What, g.Server, g.Database)).Distinct().ToList(), now);

    private void ReportRestored(Channel channel, Situation situation, DateTimeOffset now)
    {
        if (!channel.Events.Contains("restored")) return;
        var told = store.Told(channel.Id).Select(t => t.Key).ToHashSet();
        var done = situation.Restored.Where(r => r.Restore.At >= channel.Since && !told.Contains(r.Key)).ToList();
        if (done.Count == 0 || !IsOver(done.Select(r => r.Restore.At), situation, now)) return;
        store.Report(channel.Id, NotificationText.Restored(done.Select(r => (r.Restore.Server, r.Restore.Database, r.Restore.Text)).ToList(), now), done.Select(r => new Told(r.Key, "", now, 0)), []);
    }

    /// <summary>Whether a wave has ended, so that forty failures become one message and not forty.</summary>
    private static bool IsOver(IEnumerable<DateTimeOffset> times, Situation situation, DateTimeOffset now)
    {
        var all = times.ToList();
        return all.Max() <= now - (situation.Running ? LongQuiet : Quiet) || all.Min() <= now - LongestWait;
    }

    private void Summarize(Channel channel, Situation situation, DateTimeOffset now)
    {
        if (channel.Summary?.Next(channel.SummaryCheckedAt, db.Zone) is not { } next || next > now) return;
        var text = NotificationText.Summary(When(channel.SummaryCheckedAt), store.Counts(channel.SummaryCheckedAt), situation.Problems.Where(p => p.Lasting && !p.AlsoFailed).ToList(), catalog.All.Count(), folder.Error is null ? Room() : null, now);
        store.Report(channel.Id, text, [], []);
        store.SetSummaryChecked(channel.Id, now);
    }

    private long? Room()
    {
        try { return new DriveInfo(options.BackupFolder).AvailableFreeSpace; }
        catch (IOException) { return null; }
    }

    private string When(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, db.Zone).ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);

    private async Task Deliver(Channel channel, DateTimeOffset now, CancellationToken ct)
    {
        var pending = store.Pending(channel.Id);
        if (!pending.Any(m => m.NextAt <= now)) return;
        foreach (var m in pending)
        {
            try
            {
                var missing = await sender.Send(channel, m.Message, ct);
                store.EndMessage(m.Id, "sent", missing);
                store.SetResult(channel.Id, missing, now);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Channel {Channel} did not take a message: {Error}", channel.Name, e.Message);
                store.SetResult(channel.Id, e.Message, now);
                if (now - m.Message.At >= GiveUp) { store.EndMessage(m.Id, "failed", e.Message); continue; }
                store.Postpone(m, now.AddMinutes(RetryMinutes[Math.Min(m.Attempts, RetryMinutes.Length - 1)]), e.Message);
                return;
            }
        }
    }
}
