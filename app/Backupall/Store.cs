namespace Backupall;

public sealed record StoredFile(string Key, long Size);

/// <summary>Where backups lie. A key is a path with slashes, such as <c>server/database/time/backup.json</c>.</summary>
public interface IBackupStore
{
    Task Write(string key, Func<Stream, Task> write, CancellationToken ct);
    Stream OpenRead(string key);
    bool Exists(string key);
    /// <summary>Null when it is not there.</summary>
    long? Size(string key);
    /// <param name="folder">Empty for all.</param>
    IEnumerable<StoredFile> List(string folder = "");
    void Delete(string key);
}

public sealed class FolderStore(string root) : IBackupStore
{
    public async Task Write(string key, Func<Stream, Task> write, CancellationToken ct)
    {
        var file = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // The name appears only once the content is complete.
        var part = file + ".part";
        await using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 17, useAsync: true))
        {
            await write(stream);
            await stream.FlushAsync(ct);
            stream.Flush(flushToDisk: true);
        }
        File.Move(part, file, overwrite: true);
    }

    public Stream OpenRead(string key) => new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, useAsync: true);

    public bool Exists(string key) => File.Exists(PathOf(key));

    public long? Size(string key) => new FileInfo(PathOf(key)) is { Exists: true } file ? file.Length : null;

    public IEnumerable<StoredFile> List(string folder = "")
    {
        var start = new DirectoryInfo(folder.Length == 0 ? root : PathOf(folder));
        return start.Exists
            ? start.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(f => new StoredFile(Path.GetRelativePath(root, f.FullName).Replace(Path.DirectorySeparatorChar, '/'), f.Length))
            : [];
    }

    public void Delete(string key)
    {
        var file = PathOf(key);
        if (Directory.Exists(Path.GetDirectoryName(file)))
        {
            File.Delete(file + ".part");
            File.Delete(file);
        }
        // Folders that became empty go too, up to the root.
        for (var folder = Path.GetDirectoryName(file)!; folder.Length > Path.GetFullPath(root).Length; folder = Path.GetDirectoryName(folder)!)
        {
            if (!Directory.Exists(folder)) continue;
            if (Directory.EnumerateFileSystemEntries(folder).Any()) break;
            Directory.Delete(folder);
        }
    }

    private string PathOf(string key)
    {
        var full = Path.GetFullPath(Path.Combine(root, key));
        return full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : throw new ArgumentException($"Outside of the store: {key}");
    }
}
