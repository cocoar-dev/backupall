using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backupall;

public sealed record Backup(Manifest Manifest, Probe? Probe);

/// <summary>All backups, read from the store. The store is the truth: the app keeps no list of its own that could be lost.</summary>
public sealed partial class Catalog(IBackupStore store, Database db)
{
    public const string DumpFile = "database.dump.age", RolesFile = "roles.sql.age", ObjectsFile = "objects.json.age", BlobsFile = "blobs.txt", ManifestName = "backup.json", ProbeName = "probe.json";
    private const string BlobFolder = "objects";
    private const string Marker = "backupall-store.json";
    private static readonly string[] Files = [ManifestName, ProbeName, DumpFile, RolesFile, ObjectsFile, BlobsFile];

    private readonly ConcurrentDictionary<string, Backup> _backups = new();
    private readonly ConcurrentDictionary<string, long> _stored = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public IEnumerable<Backup> All => _backups.Values;
    public Backup Get(string id) => _backups.TryGetValue(id, out var backup) ? backup : throw new UserError("Dieses Backup gibt es nicht mehr.");
    public IEnumerable<Backup> Of(string serverKey, string database) =>
        _backups.Values.Where(b => b.Manifest.ServerKey == serverKey && b.Manifest.Database == database);

    /// <param name="removeRest">Removes what runs that were cut off left behind. Only while no run is active.</param>
    public async Task Load(bool removeRest)
    {
        var files = store.List().ToList();
        var keys = files.Select(f => f.Key).ToList();
        var found = new Dictionary<string, Backup>();
        foreach (var key in keys.Where(k => k.EndsWith("/" + ManifestName, StringComparison.Ordinal)))
        {
            var id = key[..^(ManifestName.Length + 1)];
            if (await Read<Manifest>(key) is { } manifest && manifest.Id == id)
                found[id] = new(manifest, store.Exists($"{id}/{ProbeName}") ? await Read<Probe>($"{id}/{ProbeName}") : null);
        }
        foreach (var id in _backups.Keys.Where(id => !found.ContainsKey(id) && !store.Exists($"{id}/{ManifestName}"))) _backups.TryRemove(id, out _);
        foreach (var (id, backup) in found) _backups[id] = backup;
        var sizes = files.GroupBy(f => FolderOfSource(f.Key)).ToDictionary(g => g.Key, g => g.Sum(f => f.Size));
        foreach (var gone in _stored.Keys.Where(f => !sizes.ContainsKey(f))) _stored.TryRemove(gone, out _);
        foreach (var (folder, size) in sizes) _stored[folder] = size;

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
            if (!_backups.ContainsKey(id) && !store.Exists($"{id}/{DumpFile}") && !store.Exists($"{id}/{BlobsFile}")) return id;
        }
    }

    public async Task Add(Manifest manifest)
    {
        await WriteJson($"{manifest.Id}/{ManifestName}", manifest);
        _backups[manifest.Id] = new(manifest, null);
        Measure(FolderOfSource(manifest.Id));
    }

    public async Task SetProbe(string id, Probe probe)
    {
        var backup = Get(id);
        await WriteJson($"{id}/{ProbeName}", probe);
        _backups[id] = backup with { Probe = probe };
    }

    /// <summary>Removes backups, and of buckets also the files that no other state needs.</summary>
    public async Task Delete(params string[] ids)
    {
        foreach (var source in ids.GroupBy(FolderOfSource))
        {
            using var held = Hold(source.Key) ?? throw new UserError("Diese Quelle wird gerade gesichert. Bitte danach noch einmal löschen.");
            var bucket = source.Any(id => _backups.TryGetValue(id, out var b) && b.Manifest.Bucket is not null);
            foreach (var id in source) Discard(id);
            if (bucket) await RemoveUnused(source.Key);
            Measure(source.Key);
        }
    }

    /// <summary>The description goes first, so that a deletion that is cut off leaves no backup that looks complete.</summary>
    public void Discard(string id)
    {
        _backups.TryRemove(id, out _);
        foreach (var file in Files) store.Delete($"{id}/{file}");
    }

    // Files of buckets. The states of a bucket share them, in a folder beside their own.

    /// <summary>While it is held, no file of the source is removed as unused. Null when somebody else holds it.</summary>
    public IDisposable? Hold(string folder)
    {
        var gate = _locks.GetOrAdd(folder, _ => new(1));
        return gate.Wait(0) ? new Held(gate) : null;
    }

    public static string BlobKey(string folder, string blob) => $"{folder}/{BlobFolder}/{blob[..2]}/{blob}.age";

    /// <summary>Removes what no state names. Reads the lists from the store, also those of states the app cannot read, and keeps everything when one is missing.</summary>
    public async Task RemoveUnused(string folder)
    {
        var keys = store.List(folder).Select(f => f.Key).ToHashSet();
        var used = new HashSet<string>();
        foreach (var key in keys.Where(k => k.EndsWith("/" + ManifestName, StringComparison.Ordinal)))
        {
            var list = key[..^ManifestName.Length] + BlobsFile;
            if (!keys.Contains(list)) return;
            using var reader = new StreamReader(store.OpenRead(list));
            while (await reader.ReadLineAsync() is { } blob) used.Add(BlobKey(folder, blob));
        }
        foreach (var key in keys.Where(k => k.StartsWith($"{folder}/{BlobFolder}/", StringComparison.Ordinal) && !used.Contains(k)))
            store.Delete(key);
    }

    /// <summary>What all backups of a source take together.</summary>
    public long StoredSize(string serverKey, string database) => _stored.GetValueOrDefault($"{serverKey}/{FolderOf(database)}");

    private void Measure(string folder) => _stored[folder] = store.List(folder).Sum(f => f.Size);

    /// <summary>The folder with all backups of a database or bucket, from the key of anything in it.</summary>
    public static string FolderOfSource(string key) => string.Join('/', key.Split('/').Take(2));

    private sealed class Held(SemaphoreSlim gate) : IDisposable { public void Dispose() => gate.Release(); }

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

    [GeneratedRegex(@"^(?<id>[^/]+/[^/]+/\d{8}T\d{6}Z)/(database\.dump\.age|roles\.sql\.age|objects\.json\.age|blobs\.txt|probe\.json|backup\.json)(\.part)?$")]
    private static partial Regex Rest();
}

public static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}
