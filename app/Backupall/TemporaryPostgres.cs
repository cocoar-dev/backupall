using System.Diagnostics;

namespace Backupall;

/// <summary>A PostgreSQL server of its own that is reachable only through a socket and disappears afterwards.</summary>
public sealed class TemporaryPostgres : IAsyncDisposable
{
    private readonly string _folder;
    private readonly string _control;
    private Process? _process;

    private TemporaryPostgres(string folder, string control, Endpoint endpoint) => (_folder, _control, Endpoint) = (folder, control, endpoint);

    public Endpoint Endpoint { get; }

    public static async Task<TemporaryPostgres> Start(Options options, PgTools tools, int major, string superuser, CancellationToken ct)
    {
        // The path of a socket must be short.
        var folder = Path.Combine(options.WorkFolder, "pg-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(folder);
        var postgres = new TemporaryPostgres(folder, tools.Path_(major, "pg_ctl"), new(folder, 5432, superuser, null));
        try
        {
            var data = Path.Combine(folder, "data");
            await Pipeline.Run([new(tools.Path_(major, "initdb"), ["--pgdata", data, "--username", superuser, "--auth=trust", "--encoding=UTF8", "--locale=C.UTF-8", "--no-sync"])], null, null, ct);
            var start = new ProcessStartInfo(tools.Path_(major, "postgres"),
                ["-D", data, "-k", folder, "-c", "listen_addresses=", "-c", "fsync=off", "-c", "full_page_writes=off", "-c", "wal_level=minimal", "-c", "max_wal_senders=0",
                 "-c", "max_wal_size=2GB", "-c", "shared_buffers=128MB", "-c", "maintenance_work_mem=256MB", "-c", "autovacuum=off", "-c", "log_min_messages=fatal"])
            { RedirectStandardError = true, RedirectStandardOutput = true };
            postgres._process = Process.Start(start)!;
            postgres._process.ErrorDataReceived += (_, _) => { };
            postgres._process.OutputDataReceived += (_, _) => { };
            postgres._process.BeginErrorReadLine();
            postgres._process.BeginOutputReadLine();
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await using var connection = await PgServer.Open(postgres.Endpoint, "postgres", ct);
                    return postgres;
                }
                catch (UserError) when (attempt < 150 && !postgres._process.HasExited) { await Task.Delay(200, ct); }
            }
        }
        catch
        {
            await postgres.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            try { await Pipeline.Run([new(_control, ["stop", "--pgdata", Path.Combine(_folder, "data"), "--mode=immediate", "--silent"])], null, null, CancellationToken.None); }
            catch (UserError) { _process.Kill(entireProcessTree: true); }
            await _process.WaitForExitAsync();
        }
        _process?.Dispose();
        _process = null;
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>What a crash of the app left behind.</summary>
    public static void RemoveRest(Options options)
    {
        Directory.CreateDirectory(options.WorkFolder);
        foreach (var folder in Directory.GetDirectories(options.WorkFolder, "pg-*")) Directory.Delete(folder, recursive: true);
    }
}
