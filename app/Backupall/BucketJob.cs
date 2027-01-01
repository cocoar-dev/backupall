using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;

namespace Backupall;

/// <summary>
/// Copies a bucket. Each run gives a complete state, but only files that are new or changed are copied: a state is a
/// list, and its files lie beside it in a folder that all states of the bucket share.
/// </summary>
public sealed class BucketJob(PgTools tools, Secrets secrets, IBackupStore store, Catalog catalog, Database db)
{
    private const int AtOnce = 4, TooManyMissing = 20;
    private sealed record ObjectList(string Id, IReadOnlyList<BucketObject> Objects);
    private volatile ObjectList? _lastRead;

    public AmazonS3Client Connect(Server server) => S3.Connect(server.Host, server.Region, server.Username, secrets.Unprotect(server.Password));

    private static readonly TimeSpan MeasureFor = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The size is the one of the last backup. S3 itself knows none: for a bucket without a backup every file is listed,
    /// as far as that goes in a short time, because the scheduler waits for it.
    /// </summary>
    public async Task<IReadOnlyList<(string Name, long Size)>> Buckets(Server server, CancellationToken ct)
    {
        using var s3 = Connect(server);
        var names = await S3.Buckets(s3, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(MeasureFor);
        return await Task.WhenAll(names.Select(async b => (b, Newest(server.Key, b)?.Bucket!.Size ?? await Measure(b))));

        async Task<long> Measure(string bucket)
        {
            try { return (await S3.Objects(s3, bucket, "", deadline.Token)).Sum(o => o.Size ?? 0); }
            catch (UserError) { return KnownDatabase.SizeUnknown; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return KnownDatabase.SizeUnknown; }
        }
    }

    public async Task<Manifest> Run(Server server, string bucket, string trigger, Progress progress, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        await catalog.CheckStore();
        var at = DateTimeOffset.UtcNow;
        var id = catalog.NewId(server.Key, bucket, at);
        var folder = Catalog.FolderOfSource(id);
        using var held = catalog.Hold(folder) ?? throw new UserError("Dieser Bucket wird gerade schon gesichert.");
        // What a run that was cut off had copied.
        await catalog.RemoveUnused(folder);

        progress.Step = "Auflisten";
        using var s3 = Connect(server);
        var listed = await S3.Objects(s3, bucket, "", ct);
        var before = Newest(server.Key, bucket) is { } newest ? (await Objects(newest, ct)).ToDictionary(o => o.Key) : [];
        progress.Total = listed.Count;
        progress.Step = "Kopieren";
        try
        {
            var state = new ConcurrentBag<BucketObject>();
            var missing = new ConcurrentBag<string>();
            long added = 0, changed = 0, stored = 0, bytes = 0;
            await Parallel.ForEachAsync(listed, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (o, stop) =>
            {
                var known = before.GetValueOrDefault(o.Key);
                if (known is not null && IsSame(known, o) && store.Size(Catalog.BlobKey(folder, known.Blob)) == known.Stored) state.Add(known);
                else
                {
                    BucketObject? copy = null;
                    try { copy = await Copy(s3, bucket, o.Key, o.Size > 0, folder, stop); }
                    catch (AmazonS3Exception e) when (e.StatusCode != 0)
                    {
                        missing.Add(o.Key);
                        if (missing.Count > TooManyMissing || missing.Count == listed.Count) throw S3.Explain($"„{o.Key}“", e);
                    }
                    if (copy is not null)
                    {
                        state.Add(copy);
                        Interlocked.Increment(ref known is null ? ref added : ref changed);
                        Interlocked.Add(ref stored, copy.Stored);
                        progress.Bytes = Interlocked.Add(ref bytes, copy.Size);
                    }
                }
                Interlocked.Increment(ref progress.Done);
            });

            progress.Step = "Abschließen";
            var objects = state.OrderBy(o => o.Key, StringComparer.Ordinal).ToList();
            var files = new[] { await WriteObjects(id, objects, ct), await WriteBlobs(id, objects, ct) };
            var names = listed.Select(o => o.Key).ToHashSet();
            var manifest = new Manifest
            {
                Id = id, ServerKey = server.Key, ServerName = server.Name, Database = bucket, CreatedAt = at, Trigger = trigger, Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1), Files = files,
                Bucket = new(objects.Count, objects.Sum(o => o.Size), added, changed, before.Keys.Count(k => !names.Contains(k)), stored, missing.Order(StringComparer.Ordinal).ToList()),
            };
            ct.ThrowIfCancellationRequested();
            await catalog.Add(manifest);
            db.SetDatabaseSize(server.Id, bucket, manifest.Bucket.Size);
            return manifest;
        }
        catch
        {
            try { catalog.Discard(id); await catalog.RemoveUnused(folder); }
            catch (IOException) { /* The store is gone. The next run removes the rest. */ }
            throw;
        }
    }

    /// <summary>Why a state that was saved is still no success, so that it draws attention and older states stay.</summary>
    public static string? Doubt(Manifest manifest, Catalog catalog)
    {
        if (manifest.Bucket is not { } facts) return null;
        if (facts.Missing.Count > 0)
            return $"Der Stand ist gesichert, aber {(facts.Missing.Count == 1 ? "eine Datei fehlt" : $"{facts.Missing.Count} Dateien fehlen")}, weil der Server sie nicht lesen konnte: {string.Join(", ", facts.Missing.Take(5))}{(facts.Missing.Count > 5 ? " …" : "")}. Ältere Stände bleiben.";
        var before = catalog.Of(manifest.ServerKey, manifest.Database).Where(b => b.Manifest.Id != manifest.Id && b.Manifest.CreatedAt < manifest.CreatedAt).MaxBy(b => b.Manifest.CreatedAt);
        // Said once: when it is still empty the next time, somebody wanted it so.
        return facts.Objects == 0 && before?.Manifest.Bucket is { Objects: > 0 } had
            ? $"Der Bucket ist leer, beim letzten Mal hatte er {had.Objects} Dateien. Bitte prüfen, ob das so sein soll. Ältere Stände bleiben." : null;
    }

    private Manifest? Newest(string serverKey, string bucket) => catalog.Of(serverKey, bucket).Select(b => b.Manifest).Where(m => m.Bucket is not null).MaxBy(m => m.CreatedAt);

    private static bool IsSame(BucketObject known, S3Object now) => known.Size == now.Size && known.ETag == now.ETag && now.LastModified is { } at && Whole(known.LastModified) == Whole(at.ToUniversalTime());

    // Lists have milliseconds, the header of a file has not.
    private static long Whole(DateTimeOffset at) => at.ToUnixTimeSeconds();

    /// <summary>Null when the file was deleted since the bucket was listed.</summary>
    private async Task<BucketObject?> Copy(IAmazonS3 s3, string bucket, string key, bool hasContent, string folder, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!hasContent)
                {
                    var empty = await s3.GetObjectMetadataAsync(bucket, key, ct);
                    if (empty.ContentLength == 0) return await Keep(Stream.Null, 0, empty.ETag, empty.LastModified, empty.Headers, empty.Metadata, key, folder, ct);
                }
                // The library takes the ETag for an MD5 and fails when it is none, unless a range is asked for. SeaweedFS has others for files that did not come over S3.
                using var response = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ByteRange = new ByteRange("bytes=0-") }, ct);
                return await Keep(response.ResponseStream, response.ContentLength, response.ETag, response.LastModified, response.Headers, response.Metadata, key, folder, ct);
            }
            catch (AmazonS3Exception e) when (e.ErrorCode is "NoSuchKey" or "NotFound") { return null; }
            // The connection broke in the middle of a file.
            catch (Exception e) when (attempt < 3 && e is not (AmazonS3Exception { StatusCode: not 0 } or OperationCanceledException)) { await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct); }
            catch (Exception e) when (e is not (AmazonS3Exception { StatusCode: not 0 } or OperationCanceledException or UserError)) { throw S3.Explain($"„{key}“", e); }
        }
    }

    private async Task<BucketObject> Keep(Stream content, long length, string etag, DateTime? lastModified, HeadersCollection headers, MetadataCollection metadata, string key, string folder, CancellationToken ct)
    {
        var blob = Guid.NewGuid().ToString("n");
        var place = Catalog.BlobKey(folder, blob);
        long size = 0, stored = 0;
        var sha = "";
        await store.Write(place, async stream =>
        {
            await using var plain = new MeteredStream(content);
            var cipher = new MeteredStream(stream);
            await Pipeline.Run([tools.Encrypt()], plain, cipher, ct);
            (size, sha, stored) = (plain.Count, plain.Sha256(), cipher.Count);
        }, ct);
        if (size != length) throw new UserError($"„{key}“ kam unvollständig an.");
        await CopyTo(folder, blob, sha, Stream.Null, ct);
        var own = metadata.Keys.ToDictionary(k => k, k => metadata[k]);
        return new(key, size, etag, lastModified is { } at ? at.ToUniversalTime() : default, sha, blob, stored,
            headers.ContentType, Text(headers.CacheControl), Text(headers.ContentDisposition), Text(headers.ContentEncoding), own.Count == 0 ? null : own);

        static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Decrypts a file of the store and fails when it is not what was copied.</summary>
    public async Task CopyTo(string folder, string blob, string sha256, Stream output, CancellationToken ct)
    {
        if (store.Size(Catalog.BlobKey(folder, blob)) is null) throw new UserError($"Im Backup-Ordner fehlt die Datei {Catalog.BlobKey(folder, blob)}.");
        var plain = new MeteredStream(output);
        await using (var stored = store.OpenRead(Catalog.BlobKey(folder, blob))) await Pipeline.Run([tools.Decrypt()], stored, plain, ct);
        if (plain.Sha256() != sha256) throw new UserError("Beim Zurücklesen kam etwas anderes heraus, als geschrieben wurde. Bitte den Speicher prüfen.");
    }

    // The list of a state

    /// <summary>The files of a state, ordered by name. The last list read is kept for browsing.</summary>
    public async Task<IReadOnlyList<BucketObject>> Objects(Manifest manifest, CancellationToken ct)
    {
        manifest.S3();
        if (_lastRead is { } last && last.Id == manifest.Id) return last.Objects;
        var file = manifest.Files.First(f => f.Name == Catalog.ObjectsFile);
        using var text = new MemoryStream();
        await using (var stored = new MeteredStream(store.OpenRead($"{manifest.Id}/{file.Name}")))
        {
            await Pipeline.Run([tools.Decrypt()], stored, text, ct);
            await stored.CopyToAsync(Stream.Null, ct);
            if (stored.Sha256() != file.Sha256) throw new UserError("Die Liste der Dateien dieses Standes ist beschädigt.");
        }
        text.Position = 0;
        var objects = (await JsonSerializer.DeserializeAsync<List<BucketObject>>(text, Json.Web, ct))!;
        _lastRead = new(manifest.Id, objects);
        return objects;
    }

    private async Task<ManifestFile> WriteObjects(string id, IReadOnlyList<BucketObject> objects, CancellationToken ct)
    {
        ManifestFile? file = null;
        using var text = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(objects, Json.Web));
        await store.Write($"{id}/{Catalog.ObjectsFile}", async stream =>
        {
            var metered = new MeteredStream(stream);
            await Pipeline.Run([tools.Encrypt()], text, metered, ct);
            file = new(Catalog.ObjectsFile, metered.Count, metered.Sha256());
        }, ct);
        await using var check = new MeteredStream(store.OpenRead($"{id}/{Catalog.ObjectsFile}"));
        await check.CopyToAsync(Stream.Null, ct);
        return check.Sha256() == file!.Sha256 ? file : throw new UserError("Beim Zurücklesen kam etwas anderes heraus, als geschrieben wurde. Bitte den Speicher prüfen.");
    }

    /// <summary>Says without the key which files a state needs. Their names tell nothing.</summary>
    private async Task<ManifestFile> WriteBlobs(string id, IReadOnlyList<BucketObject> objects, CancellationToken ct)
    {
        ManifestFile? file = null;
        await store.Write($"{id}/{Catalog.BlobsFile}", async stream =>
        {
            var metered = new MeteredStream(stream);
            await metered.WriteAsync(System.Text.Encoding.ASCII.GetBytes(string.Concat(objects.Select(o => o.Blob + "\n"))), ct);
            file = new(Catalog.BlobsFile, metered.Count, metered.Sha256());
        }, ct);
        return file!;
    }
}
