using System.Diagnostics;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;

namespace Backupall.Tests;

/// <summary>An S3 server for all tests of this class. "leser" may only read and list, "halb" may only list.</summary>
public sealed class Weed : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("weed-").FullName;
    private Process? _process;
    public const string Address = "http://127.0.0.1:8333";

    public AmazonS3Client Client { get; } = S3.Connect(Address, null, "chef", "geheim");

    public async ValueTask InitializeAsync()
    {
        var config = Path.Combine(_folder, "s3.json");
        await File.WriteAllTextAsync(config, """
            {"identities":[
              {"name":"chef","credentials":[{"accessKey":"chef","secretKey":"geheim"}],"actions":["Admin","Read","List","Write"]},
              {"name":"leser","credentials":[{"accessKey":"leser","secretKey":"geheim"}],"actions":["Read","List"]},
              {"name":"halb","credentials":[{"accessKey":"halb","secretKey":"geheim"}],"actions":["List"]}]}
            """);
        _process = Process.Start(new ProcessStartInfo("weed", ["mini", "-dir=" + Directory.CreateDirectory(Path.Combine(_folder, "data")).FullName, "-s3.config=" + config, "-ip=127.0.0.1"]) { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = _folder })!;
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        for (var i = 0; ; i++)
        {
            try { await Client.PutBucketAsync("bereit"); return; }
            catch (Exception) when (i < 100) { await Task.Delay(200); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _process!.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        Client.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    public async Task<string> Bucket(params (string Key, string Content)[] files)
    {
        var name = "b" + Guid.NewGuid().ToString("n")[..12];
        await Client.PutBucketAsync(name);
        foreach (var (key, content) in files) await Put(name, key, content);
        return name;
    }

    public Task Put(string bucket, string key, string content) => Client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = content, ContentType = "text/plain" });

    public async Task<string> Read(string bucket, string key)
    {
        using var response = await Client.GetObjectAsync(bucket, key);
        return await new StreamReader(response.ResponseStream).ReadToEndAsync();
    }

    public async Task<string[]> Keys(string bucket) => (await S3.Objects(Client, bucket, "", CancellationToken.None)).Select(o => o.Key).Order(StringComparer.Ordinal).ToArray();
}

public sealed class BucketTests(Weed weed) : IClassFixture<Weed>
{
    private static Server AddStorage(World world, string key = "chef", string secret = "geheim", string name = "ablage") =>
        world.Db.Server(world.Db.AddServer(new(0, name, name, Weed.Address, 0, key, world.Get<Secrets>().Protect(secret), 1, null, null, Server.S3)));

    private static Task<Manifest> Backup(World world, Server server, string bucket, string trigger = "manual") => world.Get<BucketJob>().Run(server, bucket, trigger, new(), World.Ct);

    private static string[] Blobs(World world) => world.Files().Where(f => f.Contains("/objects/")).ToArray();

    private static async Task<Dictionary<string, string>> Contents(World world, Manifest state)
    {
        var all = new Dictionary<string, string>();
        foreach (var o in await world.Get<BucketJob>().Objects(state, World.Ct))
        {
            using var text = new MemoryStream();
            await world.Get<BucketJob>().CopyTo(Catalog.FolderOfSource(state.Id), o.Blob, o.Sha256, text, World.Ct);
            all[o.Key] = Encoding.UTF8.GetString(text.ToArray());
        }
        return all;
    }

    [Fact]
    public async Task Each_state_is_complete_but_only_changes_are_copied()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("a.txt", "eins"), ("ordner/b.txt", "zwei"), ("ordner/c.txt", "drei"));
        var first = await Backup(world, server, bucket);
        Assert.Equal((3L, 3L, 0L, 0L), (first.Bucket!.Objects, first.Bucket.Added, first.Bucket.Changed, first.Bucket.Removed));

        await weed.Put(bucket, "a.txt", "EINS");
        await weed.Client.DeleteObjectAsync(bucket, "ordner/b.txt");
        await weed.Put(bucket, "neu.txt", "vier");
        var second = await Backup(world, server, bucket);
        Assert.Equal((3L, 1L, 1L, 1L), (second.Bucket!.Objects, second.Bucket.Added, second.Bucket.Changed, second.Bucket.Removed));
        Assert.Equal(5, Blobs(world).Length);
        Assert.Equal(new() { ["a.txt"] = "eins", ["ordner/b.txt"] = "zwei", ["ordner/c.txt"] = "drei" }, await Contents(world, first));
        Assert.Equal(new() { ["a.txt"] = "EINS", ["neu.txt"] = "vier", ["ordner/c.txt"] = "drei" }, await Contents(world, second));

        var third = await Backup(world, server, bucket);
        Assert.Equal((3L, 0L, 0L), (third.Bucket!.Objects, third.Bucket.Added, third.Bucket.StoredBytes));

        // Also after a new start, only from the folder.
        await world.Restart();
        Assert.Equal(3, world.Catalog.Of("ablage", bucket).Count());
        await world.Catalog.Delete(first.Id);
        Assert.Equal(3, Blobs(world).Length);
        Assert.Equal("EINS", (await Contents(world, second))["a.txt"]);
        await world.Catalog.Delete(second.Id, third.Id);
        Assert.Equal(["backupall-store.json"], world.Files());
    }

    [Fact]
    public async Task Names_types_and_contents_of_any_kind_survive()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("leer.txt", ""), ("Ä & ö/mit leer+plus%20.txt", "ü"), ("a//doppelt.txt", "x"));
        var large = new byte[70 << 20];
        new Random(1).NextBytes(large);
        await weed.Client.PutObjectAsync(new() { BucketName = bucket, Key = "groß.bin", InputStream = new MemoryStream(large), ContentType = "application/x-groß".Replace("ß", "ss"), Headers = { CacheControl = "max-age=60" }, Metadata = { ["farbe"] = "blau" } });
        // Files that did not come over S3 have an ETag that is no MD5.
        using (var http = new HttpClient())
            foreach (var (name, text) in new[] { ("daneben.txt", "z"), ("daneben-leer.txt", "") })
                (await http.PutAsync($"http://127.0.0.1:8888/buckets/{bucket}/{name}", new StringContent(text))).EnsureSuccessStatusCode();
        var keys = await weed.Keys(bucket);
        Assert.Equal(6, keys.Length);
        var state = await Backup(world, server, bucket);

        var target = bucket + "-neu";
        var message = await world.Get<BucketRestoreJob>().Run(new(state.Id, server.Id, target, "", [], false), server, new(), World.Ct);
        Assert.Contains($"{keys.Length} Dateien", message);
        Assert.Equal(keys, await weed.Keys(target));
        using var back = await weed.Client.GetObjectAsync(target, "groß.bin");
        Assert.Equal(("application/x-gross", "max-age=60", "blau"), (back.Headers.ContentType, back.Headers.CacheControl, back.Metadata["farbe"]));
        var content = new MemoryStream();
        await back.ResponseStream.CopyToAsync(content);
        Assert.True(large.AsSpan().SequenceEqual(content.ToArray()));
        Assert.Empty(Directory.GetFiles(world.Options.WorkFolder));
        await world.Get<BucketRestoreJob>().Probe(state.Id, new(), World.Ct);
        Assert.True(world.Catalog.Get(state.Id).Probe!.Ok);
    }

    [Fact]
    public async Task A_restore_replaces_only_when_asked_and_never_deletes()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("a.txt", "alt"), ("ordner/b.txt", "alt"), ("gleich.txt", "gleich"));
        var state = await Backup(world, server, bucket);
        await weed.Put(bucket, "a.txt", "neu");
        await weed.Put(bucket, "dazu.txt", "neu");
        await weed.Client.DeleteObjectAsync(bucket, "ordner/b.txt");
        var restores = world.Get<BucketRestoreJob>();

        await restores.Run(new(state.Id, server.Id, bucket, "restore/", ["ordner/", "a.txt"], false), server, new(), World.Ct);
        Assert.Equal(["a.txt", "dazu.txt", "gleich.txt", "restore/a.txt", "restore/ordner/b.txt"], await weed.Keys(bucket));

        var message = await restores.Run(new(state.Id, server.Id, bucket, "", [], false), server, new(), World.Ct);
        Assert.Contains("1 Datei ist dort anders vorhanden", message);
        Assert.Contains("1 Datei war schon gleich da", message);
        Assert.Equal(("neu", "alt"), (await weed.Read(bucket, "a.txt"), await weed.Read(bucket, "ordner/b.txt")));

        await Assert.ThrowsAsync<UserError>(() => restores.Run(new(state.Id, server.Id, bucket, "", [], true), server, new(), World.Ct));
        await restores.Run(new(state.Id, server.Id, bucket, "", [], true, bucket), server, new(), World.Ct);
        Assert.Equal(("alt", "neu"), (await weed.Read(bucket, "a.txt"), await weed.Read(bucket, "dazu.txt")));
        var safety = world.Catalog.Of("ablage", bucket).Single(b => b.Manifest.Trigger == "before-restore");
        Assert.Equal("neu", (await Contents(world, safety.Manifest))["a.txt"]);
    }

    [Fact]
    public async Task A_bucket_has_a_size_before_its_first_backup()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var (bucket, empty) = (await weed.Bucket(("a.txt", "eins"), ("ordner/b.txt", "zwei!")), await weed.Bucket());
        long Size(string name) => world.Db.Databases(server.Id).Single(d => d.Name == name).Size;
        Assert.Null(await world.Get<Inventory>().Refresh(server, World.Ct));
        Assert.Equal((9L, 0L), (Size(bucket), Size(empty)));
    }

    [Fact]
    public async Task Retention_runs_through_the_queue_and_stops_when_the_bucket_is_suddenly_empty()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("a.txt", "eins"));
        await world.Get<Inventory>().Refresh(server, World.Ct);
        Assert.Contains(bucket, world.Db.Databases(server.Id).Select(d => d.Name));
        var schedule = world.Db.AddSchedule(new(0, "nachts", new("daily", At: ["03:00"]), new(1, 0, 0, 0), false, DateTimeOffset.UtcNow));
        world.Db.SetRules(server.Id, [(bucket, schedule, false)]);
        async Task<Run> Night()
        {
            Assert.Equal(1, await world.Get<Scheduler>().Queue(new HashSet<long> { schedule }, "schedule", World.Ct));
            await world.Drain();
            return world.Db.RecentRuns(1)[0];
        }
        Assert.Equal("ok", (await Night()).Status);
        await weed.Put(bucket, "a.txt", "zwei");
        Assert.Equal("Alte Backups gelöscht: 1.", (await Night()).Message);
        Assert.Single(Blobs(world));
        world.Get<Snapshots>().Take(DateTimeOffset.UtcNow);
        var today = DateTimeOffset.UtcNow.DayIn(world.Db.Zone);
        var noted = world.Db.Snapshots(today, today).Single();
        Assert.Equal((Server.S3, 1, world.Catalog.StoredSize("ablage", bucket)), (noted.Kind, noted.Count, noted.Bytes));

        await weed.Client.DeleteObjectAsync(bucket, "a.txt");
        var empty = await Night();
        Assert.Equal("failed", empty.Status);
        Assert.Contains("ist leer", empty.Message);
        Assert.Equal(2, world.Catalog.Of("ablage", bucket).Count());
        Assert.Equal("ok", (await Night()).Status);
        Assert.Single(world.Catalog.Of("ablage", bucket));
    }

    [Fact]
    public async Task Failures_are_explained_and_leave_nothing_behind()
    {
        await using var world = new World();
        var bucket = await weed.Bucket(("a.txt", "eins"), ("b.txt", "zwei"));
        var unknown = AddStorage(world, "niemand", name: "x1");
        Assert.Contains("kennt diesen Zugangsschlüssel nicht", await world.Get<Inventory>().Refresh(unknown, World.Ct));
        var wrong = AddStorage(world, "chef", "falsch", "x2");
        Assert.Contains("geheime Schlüssel passt nicht", await world.Get<Inventory>().Refresh(wrong, World.Ct));
        var half = AddStorage(world, "halb", name: "x3");
        Assert.Contains("fehlen Rechte", (await Assert.ThrowsAsync<UserError>(() => Backup(world, half, bucket))).Message);
        var reader = AddStorage(world, "leser", name: "x4");
        var state = await Backup(world, reader, bucket);
        Assert.Contains("fehlen Rechte", (await Assert.ThrowsAsync<UserError>(() => world.Get<BucketRestoreJob>().Run(new(state.Id, reader.Id, bucket, "zurück/", [], false), reader, new(), World.Ct))).Message);
        Assert.Contains("gibt es nicht", (await Assert.ThrowsAsync<UserError>(() => Backup(world, reader, "gibtesnicht"))).Message);
        await world.Catalog.Delete(state.Id);
        Assert.Equal(["backupall-store.json"], world.Files());
        var nowhere = world.Db.Server(world.Db.AddServer(new(0, "x5", "x5", "http://127.0.0.1:1", 0, "a", world.Get<Secrets>().Protect("b"), 1, null, null, Server.S3)));
        Assert.Contains("nicht erreichbar", await world.Get<Inventory>().Refresh(nowhere, World.Ct));
    }

    [Fact]
    public async Task Damage_is_found_and_the_file_is_copied_again()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("a.txt", "eins"), ("b.txt", "zwei"));
        var first = await Backup(world, server, bucket);
        var file = Path.Combine(world.Options.BackupFolder, Blobs(world)[0]);
        File.Delete(file);
        var error = await Assert.ThrowsAsync<UserError>(() => world.Get<BucketRestoreJob>().Probe(first.Id, new(), World.Ct));
        Assert.Contains("fehlt die Datei", error.Message);
        Assert.False(world.Catalog.Get(first.Id).Probe!.Ok);
        var second = await Backup(world, server, bucket);
        Assert.Equal(2, (await Contents(world, second)).Count);

        var other = Path.Combine(world.Options.BackupFolder, Blobs(world)[0]);
        var bytes = await File.ReadAllBytesAsync(other);
        bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(other, bytes);
        await Assert.ThrowsAsync<UserError>(() => world.Get<BucketRestoreJob>().Probe(second.Id, new(), World.Ct));
    }

    [Fact]
    public async Task What_a_cut_off_run_copied_is_removed_and_used_files_are_kept()
    {
        await using var world = new World();
        var server = AddStorage(world);
        var bucket = await weed.Bucket(("a.txt", "eins"));
        var state = await Backup(world, server, bucket);
        var folder = Path.Combine(world.Options.BackupFolder, "ablage", bucket);
        Directory.CreateDirectory(Path.Combine(folder, "objects", "zz"));
        await File.WriteAllTextAsync(Path.Combine(folder, "objects", "zz", "zz1.age"), "Rest");
        await File.WriteAllTextAsync(Path.Combine(folder, "objects", "zz", "zz2.age.part"), "Rest");

        // Without the list of a state nobody can tell what it needs, so nothing goes.
        var list = Path.Combine(world.Options.BackupFolder, state.Id, Catalog.BlobsFile);
        File.Move(list, list + "x");
        await world.Catalog.RemoveUnused($"ablage/{bucket}");
        Assert.Equal(3, Blobs(world).Length);
        File.Move(list + "x", list);

        using (world.Catalog.Hold($"ablage/{bucket}")) await Assert.ThrowsAsync<UserError>(() => world.Catalog.Delete(state.Id));
        await Backup(world, server, bucket);
        Assert.Single(Blobs(world));
        Assert.Equal("eins", (await Contents(world, state))["a.txt"]);
    }

    [Fact]
    public async Task What_is_gone_from_the_server_can_be_removed_with_its_backups()
    {
        await using var world = new World();
        var server = AddStorage(world);
        string bucket = await weed.Bucket(("a.txt", "eins")), other = await weed.Bucket(("b.txt", "zwei"));
        foreach (var name in new[] { bucket, bucket, other }) await Backup(world, server, name);
        var inventory = world.Get<Inventory>();
        world.Db.SetDatabases(server.Id, [(bucket, 1), (other, 1)]);
        world.Db.SetChoices([new(server.Id, bucket, "exclude", null, false)]);
        Assert.Contains("gibt es auf ablage noch", (await Assert.ThrowsAsync<UserError>(() => inventory.Remove("ablage", [bucket]))).Message);

        world.Db.SetDatabases(server.Id, [(other, 1)]);
        var probe = world.Db.AddRun("probe", server, bucket, "manual", world.Catalog.Of("ablage", bucket).First().Manifest.Id, null);
        Assert.Contains("läuft gerade etwas", (await Assert.ThrowsAsync<UserError>(() => inventory.Remove("ablage", [bucket]))).Message);
        world.Db.EndRun(probe, "cancelled", null, 0, null);
        Assert.Equal(2, world.Catalog.Of("ablage", bucket).Count());

        await inventory.Remove("ablage", [bucket]);
        Assert.DoesNotContain(world.Files(), f => f.Contains(bucket));
        Assert.Equal([other], world.Db.Databases(server.Id).Select(d => d.Name));
        Assert.Empty(world.Db.Choices(server.Id));
        Assert.Single(world.Catalog.Of("ablage", other));

        // Backups whose server is no longer set up.
        world.Db.DeleteServer(server.Id);
        await inventory.Remove("ablage", [other]);
        Assert.Equal(["backupall-store.json"], world.Files());
    }

    /// <summary>The commands of docs/notfall.md.</summary>
    [Fact]
    public async Task A_bucket_can_be_restored_without_the_app()
    {
        await using var world = new World();
        var bucket = await weed.Bucket(("a.txt", "eins"), ("Ordner mit Ä/b c.txt", "zwei"));
        var state = await Backup(world, AddStorage(world), bucket);
        var home = Directory.CreateDirectory(Path.Combine(world.Root, "home")).FullName;
        File.Copy(world.Get<Secrets>().BackupKeyFile, Path.Combine(home, "backup.key"));
        var script = $$"""
            set -eu -o pipefail
            export HOME='{{home}}'
            cd '{{Path.Combine(world.Options.BackupFolder, "ablage", bucket)}}'
            age --decrypt --identity ~/backup.key {{state.Id.Split('/')[2]}}/objects.json.age |
              jq --raw-output '.[] | select(.key | endswith("/") | not) | .blob, .key' |
              while IFS= read -r blob && IFS= read -r key; do
                mkdir -p "$(dirname "$HOME/dateien/$key")"
                age --decrypt --identity ~/backup.key --output "$HOME/dateien/$key" "objects/${blob:0:2}/$blob.age"
              done
            """;
        await Pipeline.Run([new("bash", ["-c", script])], null, null, World.Ct);
        Assert.Equal("eins", await File.ReadAllTextAsync(Path.Combine(home, "dateien", "a.txt")));
        Assert.Equal("zwei", await File.ReadAllTextAsync(Path.Combine(home, "dateien", "Ordner mit Ä", "b c.txt")));
    }

    [Fact]
    public void A_database_of_the_first_version_gets_the_new_columns()
    {
        var folder = Directory.CreateTempSubdirectory("alt-").FullName;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={folder}/backupall.db"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                create table server (id integer primary key autoincrement, key text not null unique, name text not null unique, host text not null, port integer not null,
                  username text not null, password text not null, parallel integer not null, error text, checked_at text);
                insert into server (key, name, host, port, username, password, parallel) values ('prod', 'Prod', 'h', 5432, 'u', 'p', 2);
                """;
            command.ExecuteNonQuery();
        }
        var options = new Options(folder, folder, folder, folder);
        _ = new Database(options);
        Assert.Equal((Server.Postgres, null), (new Database(options).Server(1).Kind, new Database(options).Server(1).Region));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
    }
}
