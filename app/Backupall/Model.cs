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

public sealed record KnownDatabase(long ServerId, string Name, long Size, DateTimeOffset? GoneAt);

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
    public required int ToolMajor { get; init; }
    public required double Seconds { get; init; }
    public required bool RolePasswords { get; init; }
    public required DatabaseFacts Facts { get; init; }
    public required IReadOnlyList<ManifestFile> Files { get; init; }
}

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
