using System.Diagnostics;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;

namespace Backupall;

/// <summary>Puts files of a state back into a bucket. It adds and, if asked to, replaces, but never deletes.</summary>
public sealed class BucketRestoreJob(Options options, Catalog catalog, BucketJob buckets)
{
    public static void Check(BucketRestoreRequest request)
    {
        if (request.Bucket.Length is < 3 or > 63) throw new UserError("Der Name des Buckets muss 3 bis 63 Zeichen lang sein.");
        if (request.Prefix.StartsWith('/') || request.Prefix.Length > 0 && !request.Prefix.EndsWith('/')) throw new UserError("Der Ordner muss mit einem Schrägstrich enden und darf nicht damit beginnen.");
        if (request.Overwrite && request.ConfirmName != request.Bucket) throw new UserError("Zum Überschreiben muss der Name des Buckets eingetippt werden.");
    }

    public static IEnumerable<BucketObject> Select(IEnumerable<BucketObject> objects, IReadOnlyCollection<string> selection)
    {
        if (selection.Count == 0) return objects;
        var names = selection.ToHashSet();
        var folders = selection.Where(s => s.EndsWith('/')).ToList();
        return objects.Where(o => names.Contains(o.Key) || folders.Any(f => o.Key.StartsWith(f, StringComparison.Ordinal)));
    }

    public async Task<string> Run(BucketRestoreRequest request, Server target, Progress progress, CancellationToken ct)
    {
        Check(request);
        await catalog.CheckStore();
        progress.Step = "Prüfen";
        var manifest = catalog.Get(request.BackupId).Manifest;
        var folder = Catalog.FolderOfSource(manifest.Id);
        var chosen = Select(await buckets.Objects(manifest, ct), request.Selection).ToList();
        if (chosen.Count == 0) throw new UserError("In diesem Stand gibt es keine der ausgewählten Dateien.");

        using var s3 = buckets.Connect(target);
        string? safety = null;
        if (!(await S3.Buckets(s3, ct)).Contains(request.Bucket)) await S3.Call($"Den Bucket „{request.Bucket}“ anlegen", () => s3.PutBucketAsync(new PutBucketRequest { BucketName = request.Bucket }, ct));
        else if (request.Overwrite)
        {
            progress.Step = "Jetzigen Stand sichern";
            var saved = await buckets.Run(target, request.Bucket, "before-restore", progress, ct);
            if (saved.Bucket!.Missing.Count > 0) throw new UserError("Der jetzige Stand ließ sich nicht vollständig sichern. Es wurde nichts überschrieben.");
            safety = saved.Id;
            progress.Bytes = 0;
        }
        var there = (await S3.Objects(s3, request.Bucket, request.Prefix, ct)).ToDictionary(o => o.Key);

        progress.Step = "Zurücklegen";
        (progress.Done, progress.Total) = (0, chosen.Count);
        int written = 0, same = 0, kept = 0;
        long bytes = 0;
        await Parallel.ForEachAsync(chosen, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (o, stop) =>
        {
            var key = request.Prefix + o.Key;
            var existing = there.GetValueOrDefault(key);
            if (existing is not null && existing.Size == o.Size && existing.ETag == o.ETag) Interlocked.Increment(ref same);
            else if (existing is not null && !request.Overwrite) Interlocked.Increment(ref kept);
            else
            {
                await Put(s3, request.Bucket, key, folder, o, stop);
                Interlocked.Increment(ref written);
                progress.Bytes = Interlocked.Add(ref bytes, o.Size);
            }
            Interlocked.Increment(ref progress.Done);
        });

        var place = $"{request.Bucket}/{request.Prefix}";
        var message = $"{Files(written)} nach {place} auf {target.Name} zurückgelegt und geprüft.";
        if (same > 0) message += $" {Files(same)} {(same == 1 ? "war" : "waren")} schon gleich da.";
        if (kept > 0) message += $" {Files(kept)} {(kept == 1 ? "ist" : "sind")} dort anders vorhanden und {(kept == 1 ? "blieb" : "blieben")} unverändert.";
        if (safety is not null) message += $" Der Stand davor ist gesichert: {safety}";
        return message;
    }

    /// <summary>Only what was decrypted completely and is right goes to the server.</summary>
    private async Task Put(IAmazonS3 s3, string bucket, string key, string folder, BucketObject o, CancellationToken ct)
    {
        var file = Path.Combine(options.WorkFolder, "object-" + Guid.NewGuid().ToString("n"));
        try
        {
            await using (var plain = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite, Options = FileOptions.Asynchronous }))
                await buckets.CopyTo(folder, o.Blob, o.Sha256, plain, ct);
            await S3.Call($"„{key}“ schreiben", async () =>
            {
                using var transfer = new TransferUtility(s3, new TransferUtilityConfig { ConcurrentServiceRequests = 2, MinSizeBeforePartUpload = 64 << 20 });
                var request = new TransferUtilityUploadRequest { BucketName = bucket, Key = key, FilePath = file, ContentType = o.ContentType, PartSize = 64 << 20 };
                if (o.CacheControl is not null) request.Headers.CacheControl = o.CacheControl;
                if (o.ContentDisposition is not null) request.Headers.ContentDisposition = o.ContentDisposition;
                if (o.ContentEncoding is not null) request.Headers.ContentEncoding = o.ContentEncoding;
                foreach (var (name, value) in o.Metadata ?? new Dictionary<string, string>()) request.Metadata[name] = value;
                await transfer.UploadAsync(request, ct);
                var written = await s3.GetObjectMetadataAsync(bucket, key, ct);
                if (written.ContentLength != o.Size) throw new UserError($"„{key}“ kam unvollständig im Bucket an.");
                return true;
            });
        }
        finally { File.Delete(file); }
    }

    /// <summary>Reads every file of a state from the store, as a restore would.</summary>
    public async Task<string> Probe(string backupId, Progress progress, CancellationToken ct)
    {
        var manifest = catalog.Get(backupId).Manifest;
        var clock = Stopwatch.StartNew();
        try
        {
            await catalog.CheckStore();
            var objects = await buckets.Objects(manifest, ct);
            progress.Step = "Zurücklesen";
            progress.Total = objects.Count;
            long bytes = 0;
            await Parallel.ForEachAsync(objects, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (o, stop) =>
            {
                try { await buckets.CopyTo(Catalog.FolderOfSource(backupId), o.Blob, o.Sha256, Stream.Null, stop); }
                catch (UserError e) { throw new UserError($"„{o.Key}“: {e.Message}", e); }
                progress.Bytes = Interlocked.Add(ref bytes, o.Size);
                Interlocked.Increment(ref progress.Done);
            });
            var message = $"{Files(objects.Count)} vollständig gelesen, alle Prüfsummen stimmen.";
            await catalog.SetProbe(backupId, new(DateTimeOffset.UtcNow, true, message, Math.Round(clock.Elapsed.TotalSeconds, 1)));
            return message;
        }
        catch (UserError e)
        {
            await catalog.SetProbe(backupId, new(DateTimeOffset.UtcNow, false, e.Message, Math.Round(clock.Elapsed.TotalSeconds, 1)));
            throw;
        }
    }

    private static string Files(int count) => count == 1 ? "1 Datei" : $"{count} Dateien";
}
