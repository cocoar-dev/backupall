using Npgsql;

namespace Backupall;

/// <summary>Where a PostgreSQL server answers. The host may be the folder of a socket.</summary>
public sealed record Endpoint(string Host, int Port, string Username, string? Password);

/// <summary>What the app asks a PostgreSQL server itself, without its command line tools.</summary>
public static class PgServer
{
    /// <summary>Databases that a restore works in. They are never backed up.</summary>
    public const string NewPrefix = "backupall_new_", OldPrefix = "backupall_old_";

    public static async Task<NpgsqlConnection> Open(Endpoint server, string database, CancellationToken ct)
    {
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = server.Host, Port = server.Port, Username = server.Username, Password = server.Password, Database = database,
            Timeout = 10, CommandTimeout = 60, KeepAlive = 30, Pooling = false, ApplicationName = "backupall",
        };
        var connection = new NpgsqlConnection(settings.ToString());
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            await connection.DisposeAsync();
            throw new UserError(e is PostgresException p ? $"Der Server lehnt ab: {p.MessageText}" : $"Der Server {server.Host}:{server.Port} ist nicht erreichbar: {(e.InnerException ?? e).Message}", e);
        }
    }

    public static async Task<IReadOnlyList<(string Name, long Size)>> Databases(Endpoint server, CancellationToken ct)
    {
        await using var connection = await Open(server, "postgres", ct);
        return await Query(connection, """
            select datname::text, case when has_database_privilege(oid, 'connect') then pg_database_size(oid) else 0 end
            from pg_database where datallowconn and not datistemplate and not starts_with(datname, $1) and not starts_with(datname, $2) order by datname
            """, r => (r.GetString(0), r.GetInt64(1)), ct, NewPrefix, OldPrefix);
    }

    public static async Task<(int Major, string Version, bool Superuser)> Version(Endpoint server, CancellationToken ct)
    {
        await using var connection = await Open(server, "postgres", ct);
        return (await Query(connection, "select current_setting('server_version_num')::int / 10000, split_part(current_setting('server_version'), ' ', 1), rolsuper from pg_roles where rolname = current_user",
            r => (r.GetInt32(0), r.GetString(1), r.GetBoolean(2)), ct))[0];
    }

    public static async Task<DatabaseFacts> Facts(Endpoint server, string database, CancellationToken ct)
    {
        await using var connection = await Open(server, database, ct);
        var grants = await Query(connection, """
            select case when a.grantee = 0 then null else pg_get_userbyid(a.grantee)::text end, a.privilege_type, a.is_grantable
            from pg_database d, aclexplode(d.datacl) a where d.datname = current_database()
            """, r => new DatabaseGrant(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetBoolean(2)), ct);
        var settings = await Query(connection, """
            select r.rolname::text, split_part(c, '=', 1), substr(c, strpos(c, '=') + 1)
            from pg_db_role_setting s join pg_database d on d.oid = s.setdatabase left join pg_roles r on r.oid = s.setrole, unnest(s.setconfig) c
            where d.datname = current_database()
            """, r => new DatabaseSetting(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetString(2)), ct);
        // The first superuser owns things without a trace in pg_shdepend.
        var roles = await Query(connection, """
            select distinct r.rolname::text from pg_shdepend s join pg_roles r on r.oid = s.refobjid, pg_database d
            where d.datname = current_database() and s.refclassid = 'pg_authid'::regclass
              and (s.dbid = d.oid or (s.classid = 'pg_database'::regclass and s.objid = d.oid))
            union select pg_get_userbyid(datdba)::text from pg_database where datname = current_database()
            union select pg_get_userbyid(10)::text
            """, r => r.GetString(0), ct);
        var extensions = await Query(connection, "select extname::text from pg_extension where extname <> 'plpgsql' order by 1", r => r.GetString(0), ct);
        // Columns that not every version has are read by way of JSON.
        return (await Query(connection, $"""
            select split_part(current_setting('server_version'), ' ', 1), current_setting('server_version_num')::int / 10000, pg_get_userbyid(10)::text,
              pg_get_userbyid(d.datdba)::text, pg_encoding_to_char(d.encoding)::text, coalesce(to_jsonb(d) ->> 'datlocprovider', 'c'), d.datcollate::text, d.datctype::text,
              coalesce(to_jsonb(d) ->> 'datlocale', to_jsonb(d) ->> 'daticulocale'), pg_database_size(d.oid), ({TableCount}), d.datacl is null
            from pg_database d where d.datname = current_database()
            """, r => new DatabaseFacts
        {
            ServerVersion = r.GetString(0), ServerMajor = r.GetInt32(1), Superuser = r.GetString(2), Owner = r.GetString(3), Encoding = r.GetString(4),
            LocaleProvider = r.GetString(5), Collate = r.GetString(6), Ctype = r.GetString(7), Locale = r.IsDBNull(8) ? null : r.GetString(8),
            Size = r.GetInt64(9), Tables = r.GetInt64(10), Grants = r.GetBoolean(11) ? null : grants, Settings = settings, Roles = roles, Extensions = extensions,
        }, ct))[0];
    }

    private const string TableCount = """
        select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
        where c.relkind in ('r', 'p', 'm') and n.nspname <> 'information_schema' and not starts_with(n.nspname, 'pg_')
        """;

    public static async Task<long> Tables(Endpoint server, string database, CancellationToken ct)
    {
        await using var connection = await Open(server, database, ct);
        return (await Query(connection, TableCount, r => r.GetInt64(0), ct))[0];
    }

    /// <summary>Creates an empty database like the one described.</summary>
    public static async Task Create(NpgsqlConnection connection, string name, DatabaseFacts facts, CancellationToken ct)
    {
        var provider = facts.LocaleProvider switch { "i" => "icu", "b" => "builtin", _ => "libc" };
        var sql = $"create database {Name(name)} template template0 owner {Name(facts.Owner)} encoding {Text(facts.Encoding)} lc_collate {Text(facts.Collate)} lc_ctype {Text(facts.Ctype)} locale_provider {provider}";
        if (facts.Locale is not null && provider != "libc") sql += $" {provider}_locale {Text(facts.Locale)}";
        await Execute(connection, sql, ct);
    }

    /// <summary>Rights and settings that belong to the database itself.</summary>
    public static async Task ApplyFacts(NpgsqlConnection connection, string name, DatabaseFacts facts, CancellationToken ct)
    {
        if (facts.Grants is { } grants)
        {
            await Execute(connection, $"revoke all on database {Name(name)} from public", ct);
            foreach (var g in grants)
                await Execute(connection, $"grant {Privilege(g.Privilege)} on database {Name(name)} to {(g.Role is null ? "public" : Name(g.Role))}{(g.Grantable ? " with grant option" : "")}", ct);
        }
        foreach (var s in facts.Settings)
        {
            var target = s.Role is null ? $"database {Name(name)}" : $"role {Name(s.Role)} in database {Name(name)}";
            // Lists such as search_path are kept with the quotes of their parts.
            var value = s.Name is "search_path" or "temp_tablespaces" or "session_preload_libraries" or "local_preload_libraries" && s.Value.Length > 0 ? s.Value : Text(s.Value);
            await Execute(connection, $"alter {target} set {string.Join('.', s.Name.Split('.').Select(Name))} = {value}", ct);
        }
    }

    public static async Task<IReadOnlySet<string>> Roles(NpgsqlConnection connection, CancellationToken ct) =>
        (await Query(connection, "select rolname::text from pg_roles", r => r.GetString(0), ct)).ToHashSet();

    public static async Task<bool> Exists(NpgsqlConnection connection, string database, CancellationToken ct) =>
        (await Query(connection, "select 1 from pg_database where datname = $1", _ => 1, ct, database)).Count > 0;

    /// <summary>How many clients are connected to a database.</summary>
    public static async Task<int> Connections(NpgsqlConnection connection, string database, CancellationToken ct) =>
        (await Query(connection, "select count(*)::int from pg_stat_activity where datname = $1 and backend_type = 'client backend'", r => r.GetInt32(0), ct, database))[0];

    public static async Task<IReadOnlySet<string>> AvailableExtensions(NpgsqlConnection connection, CancellationToken ct) =>
        (await Query(connection, "select name::text from pg_available_extensions", r => r.GetString(0), ct)).ToHashSet();

    public static async Task<List<T>> Query<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> read, CancellationToken ct, params string[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(read(reader));
        return rows;
    }

    public static async Task Execute(NpgsqlConnection connection, string sql, CancellationToken ct, bool unlimited = false)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        if (unlimited) command.CommandTimeout = 0;
        try { await command.ExecuteNonQueryAsync(ct); }
        catch (PostgresException e) { throw new UserError($"PostgreSQL: {e.MessageText}{(e.Detail is null ? "" : $" ({e.Detail})")}", e); }
    }

    public static string Name(string name) => $"\"{name.Replace("\"", "\"\"")}\"";
    public static string Text(string text) => text.Contains('\\') ? $"E'{text.Replace("\\", "\\\\").Replace("'", "''")}'" : $"'{text.Replace("'", "''")}'";

    private static string Privilege(string privilege) =>
        privilege is "CONNECT" or "CREATE" or "TEMPORARY" ? privilege : throw new UserError($"Unbekanntes Recht: {privilege}");
}
