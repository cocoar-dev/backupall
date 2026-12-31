using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Backupall.Tests;

/// <summary>The app with folders of its own, and PostgreSQL servers that run only for the test.</summary>
public sealed class World : IAsyncDisposable
{
    private readonly List<TemporaryPostgres> _servers = [];
    private ServiceProvider _services;

    public World()
    {
        Root = Path.Combine(Path.GetTempPath(), "ba-" + Guid.NewGuid().ToString("n")[..6]);
        Options = new(Path.Combine(Root, "data"), Path.Combine(Root, "backups"), Path.Combine(Root, "w"), "/usr/lib/postgresql");
        Directory.CreateDirectory(Options.BackupFolder);
        Directory.CreateDirectory(Options.WorkFolder);
        _services = Build();
    }

    public string Root { get; }
    public Options Options { get; }
    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();
    public Database Db => Get<Database>();
    public Catalog Catalog => Get<Catalog>();
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Build() => new ServiceCollection().AddLogging().AddBackupall(Options).BuildServiceProvider();

    /// <summary>As after a new start of the app.</summary>
    public async Task Restart()
    {
        await _services.DisposeAsync();
        _services = Build();
        await Catalog.Load(removeRest: true);
    }

    public async Task<(Server Server, TemporaryPostgres Postgres)> AddServer(int major, string name = "quelle", string superuser = "postgres")
    {
        var postgres = await TemporaryPostgres.Start(Options, Get<PgTools>(), major, superuser, Ct);
        _servers.Add(postgres);
        var id = Db.AddServer(new(0, name, name, postgres.Endpoint.Host, postgres.Endpoint.Port, superuser, Get<Secrets>().Protect("egal"), 1, null, null));
        return (Db.Server(id), postgres);
    }

    public static async Task Sql(TemporaryPostgres postgres, string database, params string[] statements)
    {
        await using var connection = await PgServer.Open(postgres.Endpoint, database, Ct);
        foreach (var statement in statements) await PgServer.Execute(connection, statement, Ct, unlimited: true);
    }

    public static async Task<string> Read(TemporaryPostgres postgres, string database, string sql)
    {
        await using var connection = await PgServer.Open(postgres.Endpoint, database, Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }

    public Task<Manifest> Backup(Server server, string database, string trigger = "manual") => Get<BackupJob>().Run(server, database, trigger, new(), Ct);

    /// <summary>Lets the queue run until nothing is open.</summary>
    public async Task Drain()
    {
        IHostedService runner = Get<Runner>();
        await runner.StartAsync(Ct);
        while (Db.OpenRuns().Count > 0) await Task.Delay(50, Ct);
        await runner.StopAsync(Ct);
    }

    public string[] Files() => Directory.GetFiles(Options.BackupFolder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Options.BackupFolder, f)).Order().ToArray();

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers) await server.DisposeAsync();
        await _services.DisposeAsync();
        Directory.Delete(Root, recursive: true);
    }
}
