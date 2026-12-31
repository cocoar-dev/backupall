namespace Backupall;

/// <summary>The command line tools of PostgreSQL in the versions of the image, and age.</summary>
public sealed class PgTools(Options options, Secrets secrets)
{
    public IReadOnlyList<int> Majors { get; } = Directory.Exists(options.PostgresFolder)
        ? Directory.GetDirectories(options.PostgresFolder).Select(d => int.TryParse(Path.GetFileName(d), out var v) ? v : 0).Where(v => v > 0).Order().ToList()
        : [];

    /// <summary>The same version if there is one. A newer pg_dump reads older servers, an older one does not read newer servers.</summary>
    public int MajorFor(int server)
    {
        if (server < 14) throw new UserError($"PostgreSQL {server} wird nicht unterstützt, erst ab Version 14.");
        var fitting = Majors.FirstOrDefault(m => m >= server);
        return fitting > 0 ? fitting : throw new UserError($"Für PostgreSQL {server} fehlen die Werkzeuge in dieser Version der App.");
    }

    public string Path_(int major, string tool) => Path.Combine(options.PostgresFolder, major.ToString(), "bin", tool);

    public Command Dump(int major, Endpoint server, string database) =>
        new(Path_(major, "pg_dump"), ["--format=custom", "--compress=zstd:3", "--no-password", "--lock-wait-timeout=60s", "--dbname=" + Target(server, database)], server.Password);

    public Command Roles(int major, Endpoint server, bool passwords)
    {
        List<string> arguments = ["--globals-only", "--no-password", "--dbname=" + Target(server, "postgres")];
        if (!passwords) arguments.Add("--no-role-passwords");
        return new(Path_(major, "pg_dumpall"), arguments, server.Password);
    }

    public Command Restore(int major, Endpoint server, string database) =>
        new(Path_(major, "pg_restore"), ["--exit-on-error", "--no-password", "--dbname=" + Target(server, database)], server.Password);

    /// <summary>Reads a dump to its end without a server.</summary>
    public Command Read(int major) => new(Path_(major, "pg_restore"), ["--file=/dev/null"]);

    public Command Psql(int major, Endpoint server) => new(Path_(major, "psql"), ["--no-psqlrc", "--quiet", "--no-password", "--dbname=" + Target(server, "postgres")], server.Password);

    public Command Encrypt() => new("age", ["--encrypt", "--recipient", secrets.BackupRecipient]);
    public Command Decrypt() => new("age", ["--decrypt", "--identity", secrets.BackupKeyFile]);

    // A connection that broke is noticed after about a minute, not after hours.
    private static string Target(Endpoint server, string database) =>
        $"host={Quote(server.Host)} port={server.Port} user={Quote(server.Username)} dbname={Quote(database)} application_name=backupall connect_timeout=10 " +
        "keepalives=1 keepalives_idle=20 keepalives_interval=10 keepalives_count=4 tcp_user_timeout=60000";

    private static string Quote(string value) => $"'{value.Replace("\\", "\\\\").Replace("'", "\\'")}'";
}
