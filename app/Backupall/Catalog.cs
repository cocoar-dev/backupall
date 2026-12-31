using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backupall;

public sealed record Backup(Manifest Manifest, Probe? Probe);

/// <summary>All backups, read from the store. The store is the truth: the app keeps no list of its own that could be lost.</summary>
public sealed partial class Catalog(IBackupStore store, Database db)
{
    public const string DumpFile = "database.dump.age", RolesFile = "roles.sql.age", ManifestName = "backup.json", ProbeName = "probe.json";
    private const string Marker = "backupall-store.json";
    private static readonly string[] Files = [ManifestName, ProbeName, DumpFile, RolesFile];

    private readonly ConcurrentDictionary<string, Backup> _backups = new();

    public IEnumerable<Backup> All => _backups.Values;
    public Backup Get(string id) => _backups.TryGetValue(id, out var backup) ? backup : throw new UserError("Dieses Backup gibt es nicht mehr.");
    public IEnumerable<Backup> Of(string serverKey, string database) =>
        _backups.Values.Where(b => b.Manifest.ServerKey == serverKey && b.Manifest.Database == database);

    /// <param name="removeRest">Removes what runs that were cut off left behind. Only while no run is active.</param>
    public async Task Load(bool removeRest)
    {
        var keys = store.List().ToList();
        var found = new Dictionary<string, Backup>();
        foreach (var key in keys.Where(k => k.EndsWith("/" + ManifestName, StringComparison.Ordinal)))
        {
            var id = key[..^(ManifestName.Length + 1)];
            if (await Read<Manifest>(key) is { } manifest && manifest.Id == id)
                found[id] = new(manifest, store.Exists($"{id}/{ProbeName}") ? await Read<Probe>($"{id}/{ProbeName}") : null);
        }
        foreach (var id in _backups.Keys.Where(id => !found.ContainsKey(id) && !store.Exists($"{id}/{ManifestName}"))) _backups.TryRemove(id, out _);
        foreach (var (id, backup) in found) _backups[id] = backup;

        if (!removeRest) return;
        foreach (var key in keys)
            if (Rest().Match(key) is { Success: true } m && !store.Exists($"{m.Groups["id"].Value}/{ManifestName}")) store.Delete(key);
    }

    /// <summary>Fails when the folder is not the one used before, such as when the share is not mounted.</summary>
    public async Task CheckStore()
    {
        var known = db.Setting("store");
        if (store.Exists(Marker))
        {
            var id = (await Read<StoreMarker>(Marker))?.Id ?? throw new UserError($"{Marker} im Backup-Ordner ist unlesbar.");
            if (known is null) db.SetSetting("store", id);
            else if (known != id) throw new UserError("Der Backup-Ordner ist ein anderer als bisher. Bitte prüfen, ob der richtige Ordner eingebunden ist.");
            return;
        }
        if (known is not null) throw new UserError("Der Backup-Ordner ist nicht der gewohnte, seine Kennung fehlt. Bitte prüfen, ob das NAS eingebunden ist.");
        var marker = new StoreMarker(Guid.NewGuid().ToString("n"));
        await WriteJson(Marker, marker);
        db.SetSetting("store", marker.Id);
    }

    public string NewId(string serverKey, string database, DateTimeOffset at)
    {
        for (var time = at.UtcDateTime; ; time = time.AddSeconds(1))
        {
            var id = $"{serverKey}/{FolderOf(database)}/{time:yyyyMMdd'T'HHmmss'Z'}";
            if (!_backups.ContainsKey(id) && !store.Exists($"{id}/{DumpFile}")) return id;
        }
    }

    public async Task Add(Manifest manifest)
    {
        await WriteJson($"{manifest.Id}/{ManifestName}", manifest);
        _backups[manifest.Id] = new(manifest, null);
    }

    public async Task SetProbe(string id, Probe probe)
    {
        var backup = Get(id);
        await WriteJson($"{id}/{ProbeName}", probe);
        _backups[id] = backup with { Probe = probe };
    }

    /// <summary>The description goes first, so that a deletion that is cut off leaves no backup that looks complete.</summary>
    public void Delete(string id)
    {
        _backups.TryRemove(id, out _);
        foreach (var file in Files) store.Delete($"{id}/{file}");
    }

    /// <summary>A name that every file system takes. What is not plain is written as in a URL.</summary>
    public static string FolderOf(string database)
    {
        var name = Uri.EscapeDataString(database);
        return name.StartsWith('.') ? "%2E" + name[1..] : name;
    }

    private async Task WriteJson<T>(string key, T value) =>
        await store.Write(key, s => JsonSerializer.SerializeAsync(s, value, Json.Pretty), CancellationToken.None);

    private async Task<T?> Read<T>(string key) where T : class
    {
        await using var stream = store.OpenRead(key);
        try { return await JsonSerializer.DeserializeAsync<T>(stream, Json.Pretty); }
        catch (JsonException) { return null; }
    }

    private sealed record StoreMarker(string Id);

    [GeneratedRegex(@"^(?<id>[^/]+/[^/]+/\d{8}T\d{6}Z)/(database\.dump\.age|roles\.sql\.age|probe\.json|backup\.json)(\.part)?$")]
    private static partial Regex Rest();
}

public static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}
