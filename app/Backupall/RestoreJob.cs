using System.Diagnostics;
using System.Text;
using Npgsql;

namespace Backupall;

/// <param name="Fits">What was looked at and is right.</param>
/// <param name="Connections">How many clients are connected to the target at the moment.</param>
public sealed record RestoreCheck(bool TargetExists, IReadOnlyList<string> Fits, IReadOnlyList<string> Problems, IReadOnlyList<string> MissingRoles, IReadOnlyList<string> Notes, int Connections);

public sealed class RestoreJob(Options options, PgTools tools, IBackupStore store, Catalog catalog, BackupJob backups)
{
    public async Task<RestoreCheck> Check(string backupId, Server target, string name, CancellationToken ct)
    {
        var facts = catalog.Get(backupId).Manifest.Postgres();
        CheckName(name);
        var endpoint = backups.EndpointOf(target);
        var (major, _, superuser) = await PgServer.Version(endpoint, ct);
        await using var connection = await PgServer.Open(endpoint, "postgres", ct);
        var roles = await PgServer.Roles(connection, ct);
        var available = await PgServer.AvailableExtensions(connection, ct);

        List<string> fits = [], problems = [], notes = [];
        if (major < facts.ServerMajor) problems.Add($"Das Ziel hat PostgreSQL {major}, das Backup kommt von {facts.ServerMajor}. Ein Restore in eine ältere Version geht nicht.");
        else fits.Add(major == facts.ServerMajor ? $"PostgreSQL {major} auf beiden Seiten" : $"PostgreSQL {major} nimmt ein Backup von {facts.ServerMajor}");
        if (facts.Extensions.Where(e => !available.Contains(e)).ToList() is { Count: > 0 } missing) problems.Add($"Auf dem Ziel fehlen Erweiterungen: {string.Join(", ", missing)}.");
        else if (facts.Extensions.Count > 0) fits.Add($"Erweiterungen vorhanden: {string.Join(", ", facts.Extensions)}");
        var missingRoles = facts.Roles.Where(r => !roles.Contains(r)).ToList();
        if (missingRoles.Count == 0) fits.Add(facts.Roles.Count == 1 ? "Die Rolle ist vorhanden" : $"Alle {facts.Roles.Count} Rollen sind vorhanden");
        if (!superuser) notes.Add("Der Benutzer des Ziels ist kein Superuser. Der Restore kann an fehlenden Rechten scheitern.");
        var exists = await PgServer.Exists(connection, name, ct);
        if (!exists) fits.Add($"Der Name {name} ist frei");
        return new(exists, fits, problems, missingRoles, notes, exists ? await PgServer.Connections(connection, name, ct) : 0);
    }

    /// <summary>
    /// Restores into a database with a name of its own and renames it at the end. The target never exists half
    /// restored, and a database that is replaced stays in place until the new one is complete.
    /// </summary>
    public async Task<string> Run(long runId, RestoreRequest request, Server target, Progress progress, CancellationToken ct)
    {
        var manifest = catalog.Get(request.BackupId).Manifest;
        var facts = manifest.Postgres();
        await catalog.CheckStore();
        progress.Step = "Prüfen";
        var check = await Check(request.BackupId, target, request.TargetName, ct);
        if (check.Problems.Count > 0) throw new UserError(string.Join(' ', check.Problems));
        if (check.TargetExists && !request.Overwrite) throw new UserError($"Auf {target.Name} gibt es „{request.TargetName}“ schon.");
        if (check.MissingRoles.Count > 0 && !request.CreateRoles) throw new UserError($"Auf dem Ziel fehlen Rollen: {string.Join(", ", check.MissingRoles)}.");

        string? safety = null;
        if (check.TargetExists)
        {
            progress.Step = "Jetzigen Stand sichern";
            safety = (await backups.Run(target, request.TargetName, "before-restore", progress, ct)).Id;
            progress.Bytes = 0;
        }

        var endpoint = backups.EndpointOf(target);
        string fresh = PgServer.NewPrefix + runId, old = PgServer.OldPrefix + runId;
        await using var connection = await PgServer.Open(endpoint, "postgres", ct);
        if (check.MissingRoles.Count > 0) await CreateRoles(connection, manifest, check.MissingRoles, ct);
        try
        {
            await PgServer.Create(connection, fresh, facts, ct);
            await Fill(manifest, endpoint, fresh, progress, ct);
            await PgServer.ApplyFacts(connection, fresh, facts, ct);

            // From here on it is quick, and a cancellation would leave the target without a database.
            progress.Step = "Umschalten";
            ct.ThrowIfCancellationRequested();
            if (check.TargetExists) await Swap(connection, endpoint, request.TargetName, fresh, old);
            else await PgServer.Execute(connection, $"alter database {PgServer.Name(fresh)} rename to {PgServer.Name(request.TargetName)}", CancellationToken.None);
        }
        catch (Exception e)
        {
            // The connection may be what broke, so the cleaning up gets one of its own.
            try
            {
                await using var cleaning = await PgServer.Open(endpoint, "postgres", CancellationToken.None);
                await PgServer.Execute(cleaning, $"drop database if exists {PgServer.Name(fresh)} with (force)", CancellationToken.None, unlimited: true);
            }
            catch (UserError) when (e is not OperationCanceledException) { throw new UserError($"{e.Message}\nDie unfertige Datenbank {fresh} ließ sich nicht entfernen, bitte von Hand löschen.", e); }
            throw;
        }

        if (!check.TargetExists) return $"Wiederhergestellt als „{request.TargetName}“ auf {target.Name}.";
        try { await PgServer.Execute(connection, $"drop database if exists {PgServer.Name(old)} with (force)", CancellationToken.None, unlimited: true); }
        catch (UserError e) { return $"„{request.TargetName}“ ist ersetzt. Der alte Stand liegt noch als {old} auf dem Server und ließ sich nicht löschen: {e.Message}"; }
        return $"„{request.TargetName}“ auf {target.Name} ist ersetzt. Der Stand davor ist gesichert: {safety}";
    }

    /// <summary>The dump as pg_restore takes it. What is damaged breaks off: age checks each part before it gives it out.</summary>
    public async Task CopyDump(string backupId, Stream output, CancellationToken ct)
    {
        await catalog.CheckStore();
        await using var dump = store.OpenRead($"{backupId}/{Catalog.DumpFile}");
        await Pipeline.Run([tools.Decrypt()], dump, output, ct);
    }

    /// <summary>Restores a backup into a server of its own that disappears afterwards.</summary>
    public async Task<string> Probe(string backupId, Progress progress, CancellationToken ct)
    {
        var manifest = catalog.Get(backupId).Manifest;
        var facts = manifest.Postgres();
        var clock = Stopwatch.StartNew();
        try
        {
            await catalog.CheckStore();
            var free = new DriveInfo(options.WorkFolder).AvailableFreeSpace;
            if (free < facts.Size * 1.5) throw new UserError($"Für die Probe ist zu wenig Platz im Arbeitsordner: {free / 1_000_000} MB frei, die Datenbank hat {facts.Size / 1_000_000} MB.");
            progress.Step = "Server starten";
            await using var postgres = await TemporaryPostgres.Start(options, tools, manifest.ToolMajor, facts.Superuser, ct);
            // Roles that exist already are reported as errors, which psql passes over.
            await using (var roles = store.OpenRead($"{backupId}/{Catalog.RolesFile}"))
                await Pipeline.Run([tools.Decrypt(), tools.Psql(manifest.ToolMajor, postgres.Endpoint)], roles, null, ct);
            await using (var connection = await PgServer.Open(postgres.Endpoint, "postgres", ct))
            {
                await PgServer.Create(connection, "probe", facts, ct);
                await Fill(manifest, postgres.Endpoint, "probe", progress, ct);
                await PgServer.ApplyFacts(connection, "probe", facts, ct);
            }
            var message = facts.Tables == 1 ? "1 Tabelle vollständig eingespielt." : $"{facts.Tables} Tabellen vollständig eingespielt.";
            await catalog.SetProbe(backupId, new(DateTimeOffset.UtcNow, true, message, Math.Round(clock.Elapsed.TotalSeconds, 1)));
            return message;
        }
        catch (UserError e)
        {
            await catalog.SetProbe(backupId, new(DateTimeOffset.UtcNow, false, e.Message, Math.Round(clock.Elapsed.TotalSeconds, 1)));
            throw;
        }
    }

    private async Task Fill(Manifest manifest, Endpoint endpoint, string database, Progress progress, CancellationToken ct)
    {
        progress.Step = "Einspielen";
        var file = manifest.Files.First(f => f.Name == Catalog.DumpFile);
        await using (var dump = new MeteredStream(store.OpenRead($"{manifest.Id}/{file.Name}"), b => progress.Bytes = b))
        {
            await Pipeline.Run([tools.Decrypt(), tools.Restore(manifest.ToolMajor, endpoint, database)], dump, null, ct);
            await dump.CopyToAsync(Stream.Null, ct);
            if (dump.Sha256() != file.Sha256) throw new UserError("Die Prüfsumme des Backups stimmt nicht. Die Datei ist beschädigt.");
        }
        var tables = await PgServer.Tables(endpoint, database, ct);
        if (tables != manifest.Postgres().Tables) throw new UserError($"Nach dem Einspielen sind es {tables} Tabellen statt {manifest.Postgres().Tables}.");
        progress.Step = "Statistik";
        await using var connection = await PgServer.Open(endpoint, database, ct);
        await PgServer.Execute(connection, "analyze", ct, unlimited: true);
    }

    private static async Task Swap(NpgsqlConnection connection, Endpoint endpoint, string name, string fresh, string old)
    {
        // Nobody may connect between ending the connections and the renaming.
        await PgServer.Execute(connection, $"alter database {PgServer.Name(name)} with allow_connections false", CancellationToken.None);
        try
        {
            await PgServer.Query(connection, "select pg_terminate_backend(pid, 5000) from pg_stat_activity where datname = $1", _ => 0, CancellationToken.None, name);
            await using var transaction = await connection.BeginTransactionAsync();
            await PgServer.Execute(connection, $"alter database {PgServer.Name(name)} rename to {PgServer.Name(old)}", CancellationToken.None);
            await PgServer.Execute(connection, $"alter database {PgServer.Name(fresh)} rename to {PgServer.Name(name)}", CancellationToken.None);
            await transaction.CommitAsync();
        }
        catch (Exception e)
        {
            var unlock = $"alter database {PgServer.Name(name)} with allow_connections true";
            try
            {
                await connection.CloseAsync();
                await using var again = await PgServer.Open(endpoint, "postgres", CancellationToken.None);
                await PgServer.Execute(again, unlock, CancellationToken.None);
            }
            catch (Exception) { throw new UserError($"Das Umschalten ist gescheitert, und „{name}“ nimmt keine Verbindungen an. Bitte auf dem Server ausführen: {unlock};", e); }
            throw;
        }
    }

    /// <summary>Creates only the roles that are missing. What pg_dumpall writes has one statement on each line.</summary>
    private async Task CreateRoles(NpgsqlConnection connection, Manifest manifest, IReadOnlyList<string> missing, CancellationToken ct)
    {
        using var text = new MemoryStream();
        await using (var roles = store.OpenRead($"{manifest.Id}/{Catalog.RolesFile}")) await Pipeline.Run([tools.Decrypt()], roles, text, ct);
        var lines = Encoding.UTF8.GetString(text.ToArray()).Split('\n');
        foreach (var role in missing)
        {
            var quoted = (await PgServer.Query(connection, "select quote_ident($1)", r => r.GetString(0), ct, role))[0];
            var own = lines.Where(l => l == $"CREATE ROLE {quoted};" || l.StartsWith($"ALTER ROLE {quoted} WITH ", StringComparison.Ordinal)).ToList();
            if (own.Count == 0) throw new UserError($"Die Rolle {role} steht nicht im Backup.");
            foreach (var line in own) await PgServer.Execute(connection, line, ct);
        }
    }

    public static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Encoding.UTF8.GetByteCount(name) > 63) throw new UserError("Der Name der Datenbank muss 1 bis 63 Zeichen lang sein.");
        if (name is "postgres" or "template0" or "template1" || name.StartsWith("backupall_", StringComparison.Ordinal)) throw new UserError($"„{name}“ kann kein Ziel sein.");
    }
}
