namespace Backupall;

/// <summary>An error whose message is written for the person using the app.</summary>
public sealed class UserError(string message, Exception? inner = null) : Exception(message, inner);

public sealed record Options(string DataFolder, string BackupFolder, string WorkFolder, string PostgresFolder);

/// <param name="Key">Names the folder of the backups. Never changes, also when the server is renamed.</param>
/// <param name="Host">For S3 the whole address, such as <c>http://192.0.2.10:8333</c>, and then without a port of its own.</param>
/// <param name="Username">For S3 the access key, and the password is its secret.</param>
/// <param name="Password">Encrypted, see <see cref="Secrets"/>.</param>
/// <param name="Kind"><c>postgres</c> or <c>s3</c>. What a database is to PostgreSQL, a bucket is to S3.</param>
public sealed record Server(long Id, string Key, string Name, string Host, int Port, string Username, string Password,
    int Parallel, string? Error, DateTimeOffset? CheckedAt, string Kind = Server.Postgres, string? Region = null)
{
    public const string Postgres = "postgres", S3 = "s3";
}

public sealed record KnownDatabase(long ServerId, string Name, long Size, DateTimeOffset? GoneAt)
{
    /// <summary>The size of a bucket that could not be listed, or not in a short time.</summary>
    public const long SizeUnknown = -1;
}

public sealed record Rule(long Id, long ServerId, int Position, string Pattern, long ScheduleId, bool Paused);

/// <param name="Mode"><c>auto</c> follows the rules, <c>include</c> and <c>exclude</c> go before them.</param>
public sealed record Choice(long ServerId, string Database, string Mode, long? ScheduleId, bool Paused);

public sealed record Schedule(long Id, string Name, Times Times, Retention Retention, bool Paused, DateTimeOffset CheckedAt);

public sealed record Run(long Id, string Kind, long? ServerId, string ServerName, string Database, string Status, string Trigger,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long Bytes, string? Message, string? BackupId, string? Detail);

/// <summary>Describes a backup. It is written last: files without it are the rest of a run that was cut off.</summary>
public sealed record Manifest
{
    public int Format { get; init; } = 1;
    public required string Id { get; init; }
    public required string ServerKey { get; init; }
    public required string ServerName { get; init; }
    public required string Database { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string Trigger { get; init; }
    public int ToolMajor { get; init; }
    public required double Seconds { get; init; }
    public bool RolePasswords { get; init; }
    /// <summary>Of a database. Null when this is the state of a bucket.</summary>
    public DatabaseFacts? Facts { get; init; }
    /// <summary>Of a bucket. Null when this is the backup of a database.</summary>
    public BucketFacts? Bucket { get; init; }
    public required IReadOnlyList<ManifestFile> Files { get; init; }

    /// <summary>What this backup added to the store. For a bucket that is less than its state needs.</summary>
    public long StoredBytes() => Files.Sum(f => f.Size) + (Bucket?.StoredBytes ?? 0);
    public DatabaseFacts Postgres() => Facts ?? throw new UserError("Das ist kein Backup einer Datenbank.");
    public BucketFacts S3() => Bucket ?? throw new UserError("Das ist kein Backup eines Buckets.");
}

/// <param name="Objects">How many files the state has, copied now or before.</param>
/// <param name="StoredBytes">What the new and changed files take in the store.</param>
/// <param name="Missing">Files the server could not deliver. The state is kept, but the run counts as failed.</param>
public sealed record BucketFacts(long Objects, long Size, long Added, long Changed, long Removed, long StoredBytes, IReadOnlyList<string> Missing);

/// <summary>A file of a bucket in the list of a state.</summary>
/// <param name="Sha256">Of the content, not of what is stored encrypted.</param>
/// <param name="Blob">Names the file in the store. States share it as long as the file does not change.</param>
/// <param name="Stored">Its size in the store.</param>
public sealed record BucketObject(string Key, long Size, string ETag, DateTimeOffset LastModified, string Sha256, string Blob, long Stored,
    string? ContentType, string? CacheControl, string? ContentDisposition, string? ContentEncoding, IReadOnlyDictionary<string, string>? Metadata);

/// <param name="Prefix">Goes before each name. Empty puts the files where they were.</param>
/// <param name="Selection">Names of files, and folders that end with a slash. Empty means everything.</param>
/// <param name="Overwrite">Also replaces files that are there and differ. Nothing is ever deleted.</param>
public sealed record BucketRestoreRequest(string BackupId, long TargetServerId, string Bucket, string Prefix, string[] Selection, bool Overwrite, string? ConfirmName = null);

public sealed record ManifestFile(string Name, long Size, string Sha256);

public sealed record Probe(DateTimeOffset At, bool Ok, string Message, double Seconds);

/// <summary>What <c>pg_restore</c> does not bring along when the database gets another name.</summary>
public sealed record DatabaseFacts
{
    public required string ServerVersion { get; init; }
    public required int ServerMajor { get; init; }
    public required string Superuser { get; init; }
    public required string Owner { get; init; }
    public required string Encoding { get; init; }
    public required string LocaleProvider { get; init; }
    public required string Collate { get; init; }
    public required string Ctype { get; init; }
    public string? Locale { get; init; }
    public required long Size { get; init; }
    public required long Tables { get; init; }
    public required IReadOnlyList<string> Extensions { get; init; }
    public required IReadOnlyList<string> Roles { get; init; }
    /// <summary>Null when the database has the default rights.</summary>
    public IReadOnlyList<DatabaseGrant>? Grants { get; init; }
    public required IReadOnlyList<DatabaseSetting> Settings { get; init; }
}

/// <param name="Role">Null means everybody.</param>
public sealed record DatabaseGrant(string? Role, string Privilege, bool Grantable);

public sealed record DatabaseSetting(string? Role, string Name, string Value);

public sealed record RestoreRequest(string BackupId, long TargetServerId, string TargetName, bool Overwrite, bool CreateRoles, string? ConfirmName = null);
