using System.Collections.Concurrent;
using System.Text.Json;

namespace Backupall;

/// <summary>Carries out what is queued: backups as many at once as the server allows, restores and trials one at a time.</summary>
public sealed class Runner(Database db, Catalog catalog, BackupJob backups, RestoreJob restores, BucketJob buckets, BucketRestoreJob bucketRestores, Inventory inventory, ILogger<Runner> log) : BackgroundService
{
    private sealed record Active(Run Run, Progress Progress, CancellationTokenSource Cancel);

    private readonly ConcurrentDictionary<long, Active> _active = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Lock _adding = new();

    public Progress? ProgressOf(long runId) => _active.TryGetValue(runId, out var active) ? active.Progress : null;

    /// <summary>Queues nothing when the same is waiting or running already.</summary>
    public bool Backup(Server server, string database, string trigger, long? scheduleId) =>
        Add("backup", server, database, trigger, null, scheduleId?.ToString()) is not null;

    public bool Probe(Server server, Backup backup, string trigger) => Add("probe", server, backup.Manifest.Database, trigger, backup.Manifest.Id, null) is not null;

    /// <summary>The run, or null when one for the same target is open.</summary>
    public long? Restore(Server target, RestoreRequest request) =>
        Add("restore", target, request.TargetName, "manual", request.BackupId, JsonSerializer.Serialize(request, Json.Web));

    public long? Restore(Server target, BucketRestoreRequest request) =>
        Add("restore", target, request.Bucket, "manual", request.BackupId, JsonSerializer.Serialize(request, Json.Web));

    private long? Add(string kind, Server server, string database, string trigger, string? backupId, string? detail)
    {
        lock (_adding)
        {
            if (db.OpenRuns().Any(r => r.Kind == kind && r.ServerId == server.Id && r.Database == database)) return null;
            var id = db.AddRun(kind, server, database, trigger, backupId, detail);
            _signal.Release();
            return id;
        }
    }

    public void Cancel(long runId)
    {
        lock (_adding)
        {
            if (_active.TryGetValue(runId, out var active)) active.Cancel.Cancel();
            else if (db.OpenRuns().Any(r => r.Id == runId)) db.EndRun(runId, "cancelled", null, 0, null);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        await Task.Yield();
        // Backups and trials that the last stop interrupted run again. A restore needs somebody to look at it.
        foreach (var run in db.OpenRuns())
            if (run.Kind != "restore") db.RequeueRun(run.Id);
            else if (db.Servers().Any(s => s.Id == run.ServerId && s.Kind == Server.S3)) db.EndRun(run.Id, "failed", "Die App wurde dabei beendet. Was schon zurückgelegt war, liegt im Bucket. Ein neuer Restore macht dort weiter.", 0, null);
            else db.EndRun(run.Id, "failed", $"Die App wurde dabei beendet. Bitte auf dem Server nach {PgServer.NewPrefix}{run.Id} und {PgServer.OldPrefix}{run.Id} sehen.", 0, null);

        while (!stopping.IsCancellationRequested)
        {
            lock (_adding)
            {
                var servers = db.Servers().ToDictionary(s => s.Id);
                foreach (var run in db.OpenRuns().Where(r => r.Status == "queued"))
                {
                    if (run.ServerId is not { } id || !servers.TryGetValue(id, out var server)) db.EndRun(run.Id, "failed", "Der Server wurde entfernt.", 0, null);
                    else if (HasRoom(run, server)) Begin(run, server, stopping);
                }
            }
            try { await _signal.WaitAsync(TimeSpan.FromSeconds(10), stopping); }
            catch (OperationCanceledException) { break; }
        }
        while (!_active.IsEmpty) await Task.Delay(100, CancellationToken.None);
    }

    private bool HasRoom(Run run, Server server) => run.Kind == "probe"
        ? _active.Values.All(a => a.Run.Kind != "probe")
        : _active.Values.Count(a => a.Run.Kind == run.Kind && a.Run.ServerId == server.Id) < (run.Kind == "backup" ? server.Parallel : 1)
            && !_active.Values.Any(a => a.Run.Kind != "probe" && a.Run.ServerId == server.Id && a.Run.Database == run.Database);

    private void Begin(Run run, Server server, CancellationToken stopping)
    {
        var active = new Active(run, new Progress(), CancellationTokenSource.CreateLinkedTokenSource(stopping));
        _active[run.Id] = active;
        db.StartRun(run.Id);
        _ = Task.Run(async () =>
        {
            try { await Carry(active, server, stopping); }
            catch (Exception e) { log.LogError(e, "Run {Run} could not be recorded", run.Id); }
            finally
            {
                _active.TryRemove(run.Id, out _);
                active.Cancel.Dispose();
                _signal.Release();
            }
        }, CancellationToken.None);
    }

    private async Task Carry(Active active, Server server, CancellationToken stopping)
    {
        var (run, progress, cancel) = active;
        try
        {
            string? message = null, backupId = null;
            var bytes = 0L;
            switch (run.Kind)
            {
                case "backup":
                    var manifest = server.Kind == Server.S3 ? await buckets.Run(server, run.Database, run.Trigger, progress, cancel.Token) : await backups.Run(server, run.Database, run.Trigger, progress, cancel.Token);
                    (backupId, bytes) = (manifest.Id, manifest.StoredBytes());
                    if (BucketJob.Doubt(manifest, catalog) is { } doubt)
                    {
                        // The state stays, but nothing older goes for it.
                        db.EndRun(run.Id, "failed", doubt, bytes, backupId);
                        return;
                    }
                    message = await Expire(server, run);
                    break;
                case "probe":
                    message = catalog.Get(run.BackupId!).Manifest.Bucket is null
                        ? await restores.Probe(run.BackupId!, progress, cancel.Token)
                        : await bucketRestores.Probe(run.BackupId!, progress, cancel.Token);
                    break;
                case "restore" when server.Kind == Server.S3:
                    message = await bucketRestores.Run(JsonSerializer.Deserialize<BucketRestoreRequest>(run.Detail!, Json.Web)!, server, progress, cancel.Token);
                    await inventory.Refresh(server, CancellationToken.None);
                    break;
                default:
                    message = await restores.Run(run.Id, JsonSerializer.Deserialize<RestoreRequest>(run.Detail!, Json.Web)!, server, progress, cancel.Token);
                    await inventory.Refresh(server, CancellationToken.None);
                    break;
            }
            db.EndRun(run.Id, "ok", message, bytes, backupId);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested && run.Kind != "restore") { /* Runs again after the start. */ }
        catch (OperationCanceledException) { db.EndRun(run.Id, "cancelled", null, 0, null); }
        catch (Exception e)
        {
            log.LogError(e, "{Kind} of {Database} on {Server} failed", run.Kind, run.Database, server.Name);
            db.EndRun(run.Id, "failed", e.Message, 0, null);
        }
    }

    /// <summary>
    /// Removes scheduled backups past their time, only after a new one succeeded. What was made by hand or before a
    /// restore stays until somebody deletes it.
    /// </summary>
    private async Task<string?> Expire(Server server, Run run)
    {
        if (!long.TryParse(run.Detail, out var scheduleId) || db.Schedules().FirstOrDefault(s => s.Id == scheduleId) is not { } schedule) return null;
        var expired = schedule.Retention.Expired(catalog.Of(server.Key, run.Database).Where(b => b.Manifest.Trigger == "schedule"), b => b.Manifest.CreatedAt, db.Zone);
        try { await catalog.Delete(expired.Select(b => b.Manifest.Id).ToArray()); }
        catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException) { return $"Gesichert, aber alte Backups ließen sich nicht löschen: {e.Message}"; }
        return expired.Count == 0 ? null : $"Alte Backups gelöscht: {expired.Count}.";
    }
}
