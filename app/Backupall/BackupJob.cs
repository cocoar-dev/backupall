using System.Diagnostics;
using System.Text;

namespace Backupall;

/// <summary>How far a run is, for the user interface.</summary>
public sealed class Progress
{
    public long Bytes { get; set; }
    public string Step { get; set; } = "";
    /// <summary>Of a bucket: files that are done, and how many there are.</summary>
    public int Done;
    public int Total { get; set; }
}

public sealed class BackupJob(PgTools tools, Secrets secrets, IBackupStore store, Catalog catalog)
{
    public Endpoint EndpointOf(Server server) => new(server.Host, server.Port, server.Username, secrets.Unprotect(server.Password));

    public async Task<Manifest> Run(Server server, string database, string trigger, Progress progress, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        await catalog.CheckStore();
        progress.Step = "Verbinden";
        var endpoint = EndpointOf(server);
        var facts = await PgServer.Facts(endpoint, database, ct);
        var major = tools.MajorFor(facts.ServerMajor);
        var at = DateTimeOffset.UtcNow;
        var id = catalog.NewId(server.Key, database, at);
        try
        {
            progress.Step = "Sichern";
            var dump = await Write($"{id}/{Catalog.DumpFile}", tools.Dump(major, endpoint, database), b => progress.Bytes = b, ct);
            var (roles, passwords) = await WriteRoles($"{id}/{Catalog.RolesFile}", major, endpoint, ct);

            progress.Step = "Zurücklesen";
            await Verify($"{id}/{Catalog.DumpFile}", dump, tools.Read(major), null, ct);
            using var text = new MemoryStream();
            await Verify($"{id}/{Catalog.RolesFile}", roles, null, text, ct);
            if (!Encoding.UTF8.GetString(text.ToArray()).Contains("PostgreSQL database cluster dump complete")) throw new UserError("Die Sicherung der Rollen ist unvollständig.");

            var manifest = new Manifest
            {
                Id = id, ServerKey = server.Key, ServerName = server.Name, Database = database, CreatedAt = at, Trigger = trigger, ToolMajor = major,
                Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1), RolePasswords = passwords, Facts = facts, Files = [dump, roles],
            };
            ct.ThrowIfCancellationRequested();
            await catalog.Add(manifest);
            return manifest;
        }
        catch
        {
            try { catalog.Discard(id); }
            catch (IOException) { /* The store is gone. The next start of the app removes the rest. */ }
            throw;
        }
    }

    private async Task<(ManifestFile File, bool Passwords)> WriteRoles(string key, int major, Endpoint endpoint, CancellationToken ct)
    {
        // Only a superuser may read the passwords of roles.
        var (_, _, superuser) = await PgServer.Version(endpoint, ct);
        return (await Write(key, tools.Roles(major, endpoint, superuser), null, ct), superuser);
    }

    private async Task<ManifestFile> Write(string key, Command dump, Action<long>? progress, CancellationToken ct)
    {
        ManifestFile? file = null;
        await store.Write(key, async stream =>
        {
            var metered = new MeteredStream(stream, progress);
            await Pipeline.Run([dump, tools.Encrypt()], null, metered, ct);
            file = new(key[(key.LastIndexOf('/') + 1)..], metered.Count, metered.Sha256());
        }, ct);
        return file!;
    }

    /// <summary>Reads what the store really holds: the checksum, the encryption, and the dump to its end.</summary>
    private async Task Verify(string key, ManifestFile file, Command? reader, Stream? output, CancellationToken ct)
    {
        await using var metered = new MeteredStream(store.OpenRead(key));
        await Pipeline.Run(reader is null ? [tools.Decrypt()] : [tools.Decrypt(), reader], metered, output, ct);
        await metered.CopyToAsync(Stream.Null, ct);
        if (metered.Count != file.Size || metered.Sha256() != file.Sha256) throw new UserError("Beim Zurücklesen kam etwas anderes heraus, als geschrieben wurde. Bitte den Speicher prüfen.");
    }
}
