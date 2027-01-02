using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Backupall;

public sealed record PasswordInput(string Password);
public sealed record ServerInput(string Name, string Host, int Port, string Username, string? Password, int Parallel, string Kind = Server.Postgres, string? Region = null);
public sealed record RuleInput(string Pattern, long ScheduleId, bool Paused);
public sealed record ChoiceInput(string[] Databases, string Mode, long? ScheduleId, bool Paused);
public sealed record DatabasesInput(string[] Databases);
public sealed record SourcesInput(string ServerKey, string[] Databases);
public sealed record ScheduleInput(string Name, Times Times, Retention Retention, bool Paused);
public sealed record IdInput(string Id);
public sealed record RestoreInput(RestoreRequest[] Items);
public sealed record SettingsInput(string TimeZone, Times? Probes);

public static partial class Api
{
    private static readonly PasswordHasher<string> Hasher = new();

    public static void Map(WebApplication app)
    {
        var open = app.MapGroup("/api");
        open.MapGet("/state", (HttpContext http, Database db) => new { setup = db.Setting("password") is null, signedIn = http.User.Identity?.IsAuthenticated == true });
        open.MapPost("/setup", async (PasswordInput input, HttpContext http, Database db, Secrets secrets) =>
        {
            if (db.Setting("password") is not null) throw new UserError("Die App ist schon eingerichtet.");
            if (input.Password.Length < 10) throw new UserError("Das Passwort braucht mindestens 10 Zeichen.");
            db.SetSetting("password", Hasher.HashPassword("", input.Password));
            if (db.Schedules().Count == 0)
                db.AddSchedule(new(0, "Nächtlich", new("daily", At: ["03:30"]), new(1, 14, 8, 6), false, DateTimeOffset.UtcNow));
            await SignIn(http);
            return new { key = secrets.BackupKey };
        }).RequireRateLimiting("password");
        open.MapPost("/login", async (PasswordInput input, HttpContext http, Database db) =>
        {
            CheckPassword(db, input.Password);
            await SignIn(http);
        }).RequireRateLimiting("password");
        open.MapPost("/logout", (HttpContext http) => http.SignOutAsync());

        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapPost("/key", (PasswordInput input, Database db, Secrets secrets) =>
        {
            CheckPassword(db, input.Password);
            return new { key = secrets.BackupKey };
        }).RequireRateLimiting("password");

        api.MapGet("/overview", Overview);
        MapServers(api);
        MapSchedules(api);

        api.MapGet("/backups", (string server, string database, Catalog catalog) =>
            catalog.Of(server, database).OrderByDescending(b => b.Manifest.CreatedAt).Select(Describe));
        api.MapPost("/backups/delete", (IdInput input, Catalog catalog) => catalog.Delete(catalog.Get(input.Id).Manifest.Id));
        api.MapPost("/backups/probe", (IdInput input, Catalog catalog, Database db, Runner runner) =>
        {
            var backup = catalog.Get(input.Id);
            var server = db.Servers().FirstOrDefault(s => s.Key == backup.Manifest.ServerKey) ?? db.Servers().FirstOrDefault()
                ?? throw new UserError("Bitte zuerst einen Server anlegen.");
            if (!runner.Probe(server, backup, "manual")) throw new UserError("Für diese Datenbank läuft schon eine Probe.");
        });
        api.MapGet("/backups/dump", (string id, Catalog catalog, RestoreJob job, CancellationToken ct) =>
        {
            var manifest = catalog.Get(id).Manifest;
            manifest.Postgres();
            return Results.Stream(output => job.CopyDump(id, output, ct), "application/octet-stream", $"{manifest.Database}-{manifest.CreatedAt:yyyy-MM-dd-HHmm}.dump");
        });
        api.MapPost("/backups/reload", async (Catalog catalog) => { await catalog.CheckStore(); await catalog.Load(removeRest: false); });

        api.MapPost("/restore/check", (RestoreRequest input, RestoreJob job, Database db, CancellationToken ct) =>
            job.Check(input.BackupId, db.Server(input.TargetServerId), input.TargetName, ct));
        api.MapPost("/restore", (RestoreInput input, Catalog catalog, Database db, Runner runner) =>
        {
            foreach (var item in input.Items)
            {
                catalog.Get(item.BackupId);
                db.Server(item.TargetServerId);
                RestoreJob.CheckName(item.TargetName);
                if (item.Overwrite && item.ConfirmName != item.TargetName) throw new UserError("Zum Überschreiben muss der Name der Datenbank eingetippt werden.");
            }
            if (input.Items.GroupBy(i => (i.TargetServerId, i.TargetName)).Any(g => g.Count() > 1)) throw new UserError("Zwei Backups haben dasselbe Ziel.");
            return new { runs = input.Items.Select(i => runner.Restore(db.Server(i.TargetServerId), i) ?? throw new UserError($"Für „{i.TargetName}“ läuft schon ein Restore.")).ToList() };
        });

        api.MapGet("/runs/{id:long}", (long id, Database db, Runner runner) => Describe(db.Run(id) ?? throw new UserError("Diesen Lauf gibt es nicht mehr."), runner));
        api.MapGet("/runs", (Database db, Runner runner) => db.RecentRuns(300).Select(r => Describe(r, runner)));
        api.MapPost("/runs/{id:long}/cancel", (long id, Runner runner) => runner.Cancel(id));

        api.MapPut("/settings", (SettingsInput input, Database db) =>
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out _)) throw new UserError("Diese Zeitzone gibt es nicht.");
            input.Probes?.Check();
            db.SetSetting("timeZone", input.TimeZone);
            db.SetSetting("probesCheckedAt", DateTimeOffset.UtcNow.ToString("O"));
            db.SetSetting("probes", JsonSerializer.Serialize(new ProbePlan(input.Probes), Json.Web));
        });
        app.MapGet("/health", () => "ok");
    }

    private static void MapServers(RouteGroupBuilder api)
    {
        api.MapPost("/servers/test", async (ServerInput input, long? id, Database db, BackupJob jobs, Secrets secrets, CancellationToken ct) =>
        {
            Check(input);
            var password = input.Password is { Length: > 0 } given ? given : id is { } known ? secrets.Unprotect(db.Server(known).Password) : null;
            if (input.Kind == Server.S3) return await TestS3(input, password ?? "", ct);
            var endpoint = new Endpoint(input.Host, input.Port, input.Username, password);
            var (major, version, superuser) = await PgServer.Version(endpoint, ct);
            return new { version, superuser, databases = (await PgServer.Databases(endpoint, ct)).Count, denied = Array.Empty<string>() };
        });
        api.MapPost("/servers", async (ServerInput input, Database db, Secrets secrets, Inventory inventory, CancellationToken ct) =>
        {
            Check(input);
            var key = NotPlain().Replace(input.Name.Trim().ToLowerInvariant(), "-").Trim('-');
            if (key.Length == 0) throw new UserError("Der Name braucht mindestens einen Buchstaben oder eine Ziffer.");
            if (db.Servers().Any(s => s.Key == key || s.Name == input.Name.Trim())) throw new UserError("Einen Server mit diesem oder einem sehr ähnlichen Namen gibt es schon.");
            var id = db.AddServer(new(0, key, input.Name.Trim(), input.Host.Trim(), input.Port, input.Username.Trim(), secrets.Protect(input.Password ?? ""), input.Parallel, null, null, input.Kind, input.Region?.Trim()));
            await inventory.Refresh(db.Server(id), ct);
            return new { id };
        });
        api.MapPut("/servers/{id:long}", async (long id, ServerInput input, Database db, Secrets secrets, Inventory inventory, CancellationToken ct) =>
        {
            Check(input);
            var server = db.Server(id);
            if (server.Kind != input.Kind) throw new UserError("Die Art eines Servers lässt sich nicht ändern.");
            if (db.Servers().Any(s => s.Id != id && s.Name == input.Name.Trim())) throw new UserError("Einen Server mit diesem Namen gibt es schon.");
            db.UpdateServer(server with
            {
                Name = input.Name.Trim(), Host = input.Host.Trim(), Port = input.Port, Username = input.Username.Trim(), Parallel = input.Parallel, Region = input.Region?.Trim(),
                Password = input.Password is { Length: > 0 } ? secrets.Protect(input.Password) : server.Password,
            });
            await inventory.Refresh(db.Server(id), ct);
        });
        api.MapDelete("/servers/{id:long}", (long id, Database db) =>
        {
            if (db.OpenRuns().Any(r => r.ServerId == id)) throw new UserError("Auf diesem Server läuft gerade etwas. Bitte warten oder abbrechen.");
            db.DeleteServer(id);
        });
        api.MapPost("/servers/{id:long}/refresh", async (long id, Database db, Inventory inventory, CancellationToken ct) =>
        {
            if (await inventory.Refresh(db.Server(id), ct) is { } error) throw new UserError(error);
        });
        api.MapPut("/servers/{id:long}/rules", (long id, RuleInput[] rules, Database db) =>
        {
            db.Server(id);
            foreach (var rule in rules)
            {
                if (string.IsNullOrWhiteSpace(rule.Pattern)) throw new UserError("Das Muster einer Regel fehlt.");
                CheckSchedule(db, rule.ScheduleId);
            }
            db.SetRules(id, rules.Select(r => (r.Pattern.Trim(), r.ScheduleId, r.Paused)).ToList());
        });
        api.MapPut("/servers/{id:long}/choice", (long id, ChoiceInput input, Database db) =>
        {
            db.Server(id);
            if (input.Mode is not ("auto" or "include" or "exclude")) throw new UserError("Unbekannte Auswahl.");
            if (input.Mode == "include") CheckSchedule(db, input.ScheduleId ?? throw new UserError("Es fehlt ein Zeitplan."));
            db.SetChoices(input.Databases.Select(d => new Choice(id, d, input.Mode, input.Mode == "include" ? input.ScheduleId : null, input.Paused)).ToList());
        });
        api.MapPost("/servers/{id:long}/backup", (long id, DatabasesInput input, Database db, Runner runner) =>
        {
            var server = db.Server(id);
            var known = db.Databases(id).Where(d => d.GoneAt is null).Select(d => d.Name).ToHashSet();
            if (input.Databases.FirstOrDefault(d => !known.Contains(d)) is { } unknown) throw new UserError($"Die Datenbank „{unknown}“ gibt es nicht.");
            return new { queued = input.Databases.Count(d => runner.Backup(server, d, "manual", null)) };
        });
        api.MapPost("/sources/remove", (SourcesInput input, Inventory inventory) => inventory.Remove(input.ServerKey, input.Databases));
    }

    /// <summary>Also looks into every bucket: a key may list the buckets and still not be allowed to read them.</summary>
    private static async Task<object> TestS3(ServerInput input, string secret, CancellationToken ct)
    {
        using var s3 = S3.Connect(input.Host.Trim(), input.Region?.Trim(), input.Username.Trim(), secret);
        var buckets = await S3.Buckets(s3, ct);
        var denied = new List<string>();
        foreach (var bucket in buckets)
            try { await S3.Objects(s3, bucket, "", ct, limit: 1); }
            catch (UserError) { denied.Add(bucket); }
        return new { version = "", superuser = true, databases = buckets.Count, denied };
    }

    private static void MapSchedules(RouteGroupBuilder api)
    {
        api.MapPost("/schedules", (ScheduleInput input, Database db) =>
        {
            Check(input, db, null);
            return new { id = db.AddSchedule(new(0, input.Name.Trim(), input.Times, input.Retention, input.Paused, DateTimeOffset.UtcNow)) };
        });
        // Counts from now on: a time that the new schedule had earlier today is not made up for.
        api.MapPut("/schedules/{id:long}", (long id, ScheduleInput input, Database db) =>
        {
            Check(input, db, id);
            CheckSchedule(db, id);
            db.UpdateSchedule(new(id, input.Name.Trim(), input.Times, input.Retention, input.Paused, DateTimeOffset.UtcNow));
        });
        api.MapDelete("/schedules/{id:long}", (long id, Database db) => db.DeleteSchedule(id));
        api.MapPost("/schedules/preview", (Times times, Database db) => { times.Check(); return times.NextRuns(DateTimeOffset.UtcNow, db.Zone, 5); });
        api.MapPost("/schedules/{id:long}/run", async (long id, Database db, Scheduler scheduler, CancellationToken ct) =>
        {
            CheckSchedule(db, id);
            return new { queued = await scheduler.Queue(new HashSet<long> { id }, "manual", ct) };
        });
    }

    private static object Overview(Database db, Catalog catalog, Runner runner, StoreState store)
    {
        var now = DateTimeOffset.UtcNow;
        var zone = db.Zone;
        var schedules = db.Schedules();
        var next = schedules.ToDictionary(s => s.Id, s => s.Paused ? null : s.Times.Next(now, zone));
        var newest = catalog.All.GroupBy(b => (b.Manifest.ServerKey, b.Manifest.Database)).ToDictionary(g => g.Key, g => (Last: g.MaxBy(b => b.Manifest.CreatedAt)!, Count: g.Count(), Size: catalog.StoredSize(g.Key.ServerKey, g.Key.Database)));
        var lastRuns = db.LastBackupRuns().Where(r => r.ServerId is not null).ToDictionary(r => (r.ServerId!.Value, r.Database));
        var servers = db.Servers();
        var probes = db.Setting("probes") is { } text ? JsonSerializer.Deserialize<ProbePlan>(text, Json.Web)!.Times : null;
        return new
        {
            servers = servers.Select(s =>
            {
                var rules = db.Rules(s.Id);
                var choices = db.Choices(s.Id);
                return new
                {
                    s.Id, s.Kind, s.Key, s.Name, s.Host, s.Port, s.Username, s.Region, s.Parallel, s.Error, s.CheckedAt, rules,
                    databases = db.Databases(s.Id).Select(d =>
                    {
                        var choice = choices.GetValueOrDefault(d.Name);
                        var assignment = Selection.Resolve(d.Name, rules, choice);
                        var have = newest.TryGetValue((s.Key, d.Name), out var n);
                        var run = lastRuns.GetValueOrDefault((s.Id, d.Name));
                        return new
                        {
                            d.Name, size = d.Size == KnownDatabase.SizeUnknown ? (long?)null : d.Size, d.GoneAt, assignment.State, assignment.ScheduleId, assignment.RuleId, mode = choice?.Mode ?? "auto", paused = choice?.Paused ?? false,
                            nextRun = assignment.Active && d.GoneAt is null ? next.GetValueOrDefault(assignment.ScheduleId!.Value) : null,
                            last = have ? Describe(n.Last) : null, backups = have ? n.Count : 0, backupSize = have ? n.Size : 0,
                            error = run?.Status == "failed" ? run.Message : null,
                        };
                    }),
                };
            }),
            // Backups of servers that are not set up any more, such as after the database of the app was lost.
            orphans = newest.Where(p => servers.All(s => s.Key != p.Key.ServerKey) || db.Databases(servers.First(s => s.Key == p.Key.ServerKey).Id).All(d => d.Name != p.Key.Database))
                .Select(p => new { serverKey = p.Key.ServerKey, serverName = p.Value.Last.Manifest.ServerName, database = p.Key.Database, last = Describe(p.Value.Last), backups = p.Value.Count, backupSize = p.Value.Size })
                .OrderBy(o => o.serverKey).ThenBy(o => o.database),
            schedules = schedules.Select(s => new { s.Id, s.Name, s.Times, s.Retention, s.Paused, nextRun = next[s.Id] }),
            running = db.OpenRuns().Select(r => Describe(r, runner)),
            settings = new { timeZone = zone.Id, probes },
            store = store.Read(),
        };
    }

    private static object Describe(Backup b) => new
    {
        b.Manifest.Id, b.Manifest.ServerKey, b.Manifest.ServerName, b.Manifest.Database, b.Manifest.CreatedAt, b.Manifest.Trigger, b.Manifest.Seconds, size = b.Manifest.StoredBytes(), b.Manifest.Bucket,
        databaseSize = b.Manifest.Facts?.Size ?? b.Manifest.Bucket?.Size, version = b.Manifest.Facts?.ServerVersion, b.Manifest.Facts?.Tables, b.Manifest.Facts?.Extensions, b.Manifest.RolePasswords, b.Probe,
    };

    private static object Describe(Run r, Runner runner)
    {
        var progress = runner.ProgressOf(r.Id);
        return new { r.Id, r.Kind, r.ServerId, r.ServerName, r.Database, r.Status, r.Trigger, r.CreatedAt, r.StartedAt, r.FinishedAt, bytes = progress?.Bytes ?? r.Bytes, step = progress?.Step, done = progress?.Done, total = progress?.Total, r.Message, r.BackupId, overwrites = r.Kind == "restore" && r.Detail is { } detail && JsonSerializer.Deserialize<Replacing>(detail, Json.Web)!.Overwrite };
    }

    /// <summary>What the requests of all restores have in common.</summary>
    private sealed record Replacing(bool Overwrite);

    private static void Check(ServerInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new UserError("Der Name fehlt.");
        if (string.IsNullOrWhiteSpace(input.Host)) throw new UserError("Die Adresse fehlt.");
        if (input.Kind is not (Server.Postgres or Server.S3)) throw new UserError("Unbekannte Art von Server.");
        if (input.Kind == Server.S3 && (!Uri.TryCreate(input.Host.Trim(), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") || address.PathAndQuery != "/"))
            throw new UserError("Die Adresse muss mit http:// oder https:// beginnen und darf keinen Pfad haben, etwa http://192.0.2.10:8333.");
        if (input.Kind == Server.Postgres && input.Port is < 1 or > 65535) throw new UserError("Der Port muss zwischen 1 und 65535 liegen.");
        if (string.IsNullOrWhiteSpace(input.Username)) throw new UserError(input.Kind == Server.S3 ? "Der Zugangsschlüssel fehlt." : "Der Benutzer fehlt.");
        if (input.Parallel is < 1 or > 8) throw new UserError("Gleichzeitig gehen 1 bis 8.");
    }

    private static void Check(ScheduleInput input, Database db, long? own)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new UserError("Der Name fehlt.");
        if (db.Schedules().Any(s => s.Id != own && s.Name == input.Name.Trim())) throw new UserError("Einen Zeitplan mit diesem Namen gibt es schon.");
        input.Times.Check();
        input.Retention.Check();
    }

    private static void CheckSchedule(Database db, long id)
    {
        if (db.Schedules().All(s => s.Id != id)) throw new UserError("Diesen Zeitplan gibt es nicht mehr.");
    }

    private static void CheckPassword(Database db, string password)
    {
        if (db.Setting("password") is not { } hash || Hasher.VerifyHashedPassword("", hash, password) == PasswordVerificationResult.Failed) throw new UserError("Das Passwort stimmt nicht.");
    }

    private static Task SignIn(HttpContext http) => http.SignInAsync(
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], CookieAuthenticationDefaults.AuthenticationScheme)), new AuthenticationProperties { IsPersistent = true });

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotPlain();
}

/// <summary>Whether the folder of the backups is the right one, and how much room it has.</summary>
public sealed class StoreState(Catalog catalog, Options options)
{
    public string? Error { get; private set; }

    public async Task Update()
    {
        try
        {
            await catalog.CheckStore();
            // The folder came back, such as a share that was mounted after the start.
            if (Error is not null) await catalog.Load(removeRest: false);
            Error = null;
        }
        catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException) { Error = e.Message; }
    }

    public object Read()
    {
        long? free = null, total = null;
        try { var drive = new DriveInfo(options.BackupFolder); (free, total) = (drive.AvailableFreeSpace, drive.TotalSize); }
        catch (IOException) { /* Then the size is unknown. */ }
        return new { Error, free, total };
    }
}
