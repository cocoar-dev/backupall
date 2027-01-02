using System.Text.Json;

namespace Backupall;

/// <param name="Times">Null when trials run only by hand.</param>
public sealed record ProbePlan(Times? Times);

/// <summary>
/// Queues what is due. Each schedule remembers up to when it was looked at. What fell into the time the app was off is
/// therefore made up for, once.
/// </summary>
public sealed class Scheduler(Database db, Catalog catalog, Runner runner, Inventory inventory, StoreState store, ILogger<Scheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                await store.Update();
                await Tick(DateTimeOffset.UtcNow, stopping);
                // Keeps the list of databases current for whoever looks at it.
                foreach (var server in db.Servers().Where(s => s.CheckedAt is null || s.CheckedAt < DateTimeOffset.UtcNow.AddMinutes(-15))) await inventory.Refresh(server, stopping);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Looking for what is due failed"); }
        } while (await timer.WaitForNextTickAsync(stopping));
    }

    public async Task Tick(DateTimeOffset now, CancellationToken ct)
    {
        var due = new List<Schedule>();
        foreach (var schedule in db.Schedules())
        {
            if (schedule.Paused) continue;
            if (schedule.Times.Next(schedule.CheckedAt, db.Zone) is not { } next || next > now) continue;
            due.Add(schedule);
        }
        if (due.Count > 0)
        {
            await Queue(due.Select(s => s.Id).ToHashSet(), "schedule", ct);
            foreach (var schedule in due) db.SetScheduleChecked(schedule.Id, now);
            db.TrimRuns();
        }
        QueueProbes(now);
    }

    public async Task<int> Queue(IReadOnlySet<long> scheduleIds, string trigger, CancellationToken ct)
    {
        var count = 0;
        foreach (var server in db.Servers())
        {
            var rules = db.Rules(server.Id);
            var choices = db.Choices(server.Id);
            if (!rules.Any(r => scheduleIds.Contains(r.ScheduleId)) && !choices.Values.Any(c => c.ScheduleId is { } id && scheduleIds.Contains(id))) continue;
            // An unreachable server keeps the list it had, so that its databases show up as failed.
            await inventory.Refresh(server, ct);
            foreach (var database in db.Databases(server.Id).Where(d => d.GoneAt is null))
            {
                var assignment = Selection.Resolve(database.Name, rules, choices.GetValueOrDefault(database.Name));
                if (assignment.Active && scheduleIds.Contains(assignment.ScheduleId!.Value) && runner.Backup(server, database.Name, trigger, assignment.ScheduleId)) count++;
            }
        }
        return count;
    }

    private void QueueProbes(DateTimeOffset now)
    {
        if (db.Setting("probes") is not { } text || JsonSerializer.Deserialize<ProbePlan>(text, Json.Web)?.Times is not { } times) return;
        var since = DateTimeOffset.Parse(db.Setting("probesCheckedAt")!, System.Globalization.CultureInfo.InvariantCulture);
        if (times.Next(since, db.Zone) is not { } next || next > now) return;
        db.SetSetting("probesCheckedAt", now.ToString("O"));
        foreach (var server in db.Servers())
            foreach (var newest in catalog.All.Where(b => b.Manifest.ServerKey == server.Key).GroupBy(b => b.Manifest.Database).Select(g => g.MaxBy(b => b.Manifest.CreatedAt)!))
                if (newest.Probe is null) runner.Probe(server, newest, "schedule");
    }
}

/// <summary>Knows which databases or buckets a server has.</summary>
public sealed class Inventory(Database db, Catalog catalog, BackupJob backups, BucketJob buckets)
{
    public async Task<string?> Refresh(Server server, CancellationToken ct)
    {
        string? error = null;
        try { db.SetDatabases(server.Id, server.Kind == Server.S3 ? await buckets.Buckets(server, ct) : await PgServer.Databases(backups.EndpointOf(server), ct)); }
        catch (UserError e) { error = e.Message; }
        db.SetServerState(server.Id, error);
        return error;
    }

    /// <summary>Removes databases or buckets that are gone from their server, or whose server is no longer set up, with all their backups.</summary>
    public async Task Remove(string serverKey, IReadOnlyCollection<string> names)
    {
        var server = db.Servers().FirstOrDefault(s => s.Key == serverKey);
        if (server is not null && db.Databases(server.Id).FirstOrDefault(d => d.GoneAt is null && names.Contains(d.Name)) is { } present)
            throw new UserError($"„{present.Name}“ gibt es auf {server.Name} noch. Entfernen lässt sich nur, was dort gelöscht ist.");
        var ids = names.SelectMany(n => catalog.Of(serverKey, n)).Select(b => b.Manifest.Id).ToArray();
        if (db.OpenRuns().Any(r => ids.Contains(r.BackupId) || (r.ServerId == server?.Id && names.Contains(r.Database))))
            throw new UserError("Damit läuft gerade etwas. Bitte warten oder abbrechen.");
        // Without its folder a backup would only seem to be deleted.
        await catalog.CheckStore();
        await catalog.Delete(ids);
        if (server is not null) foreach (var name in names) db.ForgetDatabase(server.Id, name);
    }
}
