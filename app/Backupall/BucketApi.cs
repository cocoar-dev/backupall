using System.IO.Compression;

namespace Backupall;

/// <summary>Browsing the states of buckets, downloading from them and putting files back.</summary>
public static class BucketApi
{
    private const int MostRows = 1000;

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/bucket").RequireAuthorization();
        api.MapGet("/objects", async (string id, string? prefix, string? search, Catalog catalog, BucketJob buckets, CancellationToken ct) =>
            Browse(await buckets.Objects(catalog.Get(id).Manifest, ct), prefix ?? "", search));
        api.MapGet("/file", async (string id, string key, Catalog catalog, BucketJob buckets, CancellationToken ct) =>
        {
            var o = (await buckets.Objects(catalog.Get(id).Manifest, ct)).FirstOrDefault(x => x.Key == key) ?? throw new UserError("Diese Datei gibt es in dem Stand nicht.");
            // As a plain download: what lies in a bucket must not run as a page of this app.
            return Results.Stream(output => buckets.CopyTo(Catalog.FolderOfSource(id), o.Blob, o.Sha256, output, ct), "application/octet-stream", o.Key.TrimEnd('/').Split('/')[^1]);
        });
        api.MapGet("/zip", async (string id, string[] select, Catalog catalog, BucketJob buckets, CancellationToken ct) =>
        {
            var manifest = catalog.Get(id).Manifest;
            var chosen = BucketRestoreJob.Select(await buckets.Objects(manifest, ct), select).Where(o => !o.Key.EndsWith('/')).ToList();
            if (chosen.Count == 0) throw new UserError("Es ist keine Datei ausgewählt.");
            return Results.Stream(async output =>
            {
                await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
                foreach (var o in chosen)
                {
                    var entry = zip.CreateEntry(o.Key, CompressionLevel.Fastest);
                    if (o.LastModified.Year is >= 1980 and <= 2107) entry.LastWriteTime = o.LastModified;
                    await using var content = await entry.OpenAsync(ct);
                    await buckets.CopyTo(Catalog.FolderOfSource(id), o.Blob, o.Sha256, content, ct);
                }
            }, "application/zip", $"{manifest.Database}-{manifest.CreatedAt:yyyy-MM-dd-HHmm}.zip");
        });
        api.MapPost("/restore", (BucketRestoreRequest input, Catalog catalog, Database db, Runner runner) =>
        {
            catalog.Get(input.BackupId).Manifest.S3();
            var target = db.Server(input.TargetServerId);
            if (target.Kind != Server.S3) throw new UserError("Dateien lassen sich nur in einen S3-Speicher zurücklegen.");
            BucketRestoreJob.Check(input);
            return new { runs = new[] { runner.Restore(target, input) ?? throw new UserError($"Für „{input.Bucket}“ läuft schon ein Restore.") } };
        });
    }

    /// <summary>One level of folders, or everything below that contains the text.</summary>
    public static object Browse(IReadOnlyList<BucketObject> all, string prefix, string? search)
    {
        var below = all.Where(o => o.Key.StartsWith(prefix, StringComparison.Ordinal) && o.Key.Length > prefix.Length);
        var flat = !string.IsNullOrWhiteSpace(search);
        if (flat) below = below.Where(o => o.Key[prefix.Length..].Contains(search!.Trim(), StringComparison.OrdinalIgnoreCase));
        var rows = below.ToLookup(o => !flat && o.Key.IndexOf('/', prefix.Length) >= 0);
        var folders = rows[true].GroupBy(o => o.Key[..(o.Key.IndexOf('/', prefix.Length) + 1)])
            .Select(g => new { key = g.Key, objects = g.Count(), size = g.Sum(o => o.Size), lastModified = g.Max(o => o.LastModified) }).ToList();
        var files = rows[false].Select(o => new { o.Key, o.Size, o.LastModified, o.ContentType }).ToList();
        return new { folders = folders.Take(MostRows), files = files.Take(MostRows), more = Math.Max(0, folders.Count - MostRows) + Math.Max(0, files.Count - MostRows) };
    }
}
