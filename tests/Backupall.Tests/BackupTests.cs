namespace Backupall.Tests;

public sealed class BackupTests
{
    private static readonly Retention KeepOne = new(1, 0, 0, 0);

    private static long AddSchedule(World world, DateTimeOffset checkedAt, Retention? retention = null) =>
        world.Db.AddSchedule(new(0, "Nächtlich", new("daily", At: ["03:00"]), retention ?? new(1, 7, 0, 0), false, checkedAt));

    [Fact]
    public async Task A_rule_secures_databases_that_appear_later_and_leaves_out_what_is_excluded()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database modgud_system", "create database modgud_test", "create database shelf");
        var now = DateTimeOffset.UtcNow;
        var schedule = AddSchedule(world, now.AddDays(-3));
        world.Db.SetRules(server.Id, [("modgud_*", schedule, false)]);
        world.Db.SetChoices([new(server.Id, "modgud_test", "exclude", null, false)]);
        await World.Sql(postgres, "postgres", "create database modgud_neu");

        // Three days were missed. They are made up for once.
        await world.Get<Scheduler>().Tick(now, World.Ct);
        await world.Get<Scheduler>().Tick(now, World.Ct);
        await world.Drain();
        await world.Get<Scheduler>().Tick(now.AddSeconds(10), World.Ct);
        Assert.Empty(world.Db.OpenRuns());
        Assert.Equal(["modgud_neu", "modgud_system"], world.Catalog.All.Select(b => b.Manifest.Database).Order());
    }

    [Fact]
    public async Task A_changed_schedule_counts_at_once_and_a_paused_one_does_not_run()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        world.Db.SetSetting("timeZone", "UTC");
        var night = new DateTimeOffset(2026, 5, 4, 1, 0, 0, TimeSpan.Zero);
        var id = AddSchedule(world, night);
        world.Db.SetRules(server.Id, [("shop", id, false)]);
        var schedule = world.Db.Schedules()[0] with { Times = new("daily", At: ["04:30"]) };
        world.Db.UpdateSchedule(schedule);
        var scheduler = world.Get<Scheduler>();
        await scheduler.Tick(night.AddHours(2.5), World.Ct);
        Assert.Empty(world.Db.OpenRuns());
        world.Db.UpdateSchedule(schedule with { Paused = true });
        await scheduler.Tick(night.AddHours(4), World.Ct);
        Assert.Empty(world.Db.OpenRuns());
        world.Db.UpdateSchedule(schedule);
        await scheduler.Tick(night.AddHours(3.5), World.Ct);
        Assert.Single(world.Db.OpenRuns());
    }

    [Fact]
    public async Task A_connection_that_breaks_leaves_nothing_half_and_no_old_backup_is_lost()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        await World.Sql(postgres, "shop", "create table klein as select 1 x");
        var schedule = AddSchedule(world, DateTimeOffset.UtcNow, KeepOne);
        world.Get<Runner>().Backup(server, "shop", "schedule", schedule);
        await world.Drain();
        var files = world.Files();

        await World.Sql(postgres, "shop", "create table gross as select i, sha256(i::text::bytea) a, sha256((i + 1)::text::bytea) b from generate_series(1, 3000000) i");
        var progress = new Progress();
        var running = world.Get<BackupJob>().Run(server, "shop", "schedule", progress, World.Ct);
        while (progress.Bytes < 1_000_000 && !running.IsCompleted) await Task.Delay(5, World.Ct);
        Assert.False(running.IsCompleted, "The dump was too quick to be interrupted.");
        await postgres.DisposeAsync();
        await Assert.ThrowsAsync<UserError>(() => running);
        Assert.Equal(files, world.Files());

        world.Get<Runner>().Backup(server, "shop", "schedule", schedule);
        await world.Drain();
        Assert.Equal("failed", world.Db.RecentRuns(1)[0].Status);
        Assert.Contains("nicht erreichbar", world.Db.RecentRuns(1)[0].Message);
        Assert.Equal(files, world.Files());
    }

    [Fact]
    public async Task A_cancelled_backup_leaves_nothing()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(18);
        await World.Sql(postgres, "postgres", "create database shop");
        await World.Sql(postgres, "shop", "create table gross as select i, sha256(i::text::bytea) a, sha256((i + 1)::text::bytea) b from generate_series(1, 3000000) i");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(World.Ct);
        var progress = new Progress();
        var running = world.Get<BackupJob>().Run(server, "shop", "manual", progress, cancel.Token);
        while (progress.Bytes < 1_000_000 && !running.IsCompleted) await Task.Delay(5, World.Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(["backupall-store.json"], world.Files());
    }

    [Fact]
    public async Task Retention_removes_only_scheduled_backups()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(17);
        await World.Sql(postgres, "postgres", "create database shop");
        var schedule = AddSchedule(world, DateTimeOffset.UtcNow, KeepOne);
        var manual = await world.Backup(server, "shop");
        for (var i = 0; i < 3; i++)
        {
            world.Get<Runner>().Backup(server, "shop", "schedule", schedule);
            await world.Drain();
        }
        Assert.Equal(2, world.Catalog.All.Count());
        Assert.Contains(world.Catalog.All, b => b.Manifest.Id == manual.Id);
        Assert.Equal(1 + 2 * 3, world.Files().Length);
    }

    [Fact]
    public async Task The_backups_are_found_again_when_the_database_of_the_app_is_lost()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        var backup = await world.Backup(server, "shop");
        var half = Path.Combine(world.Options.BackupFolder, "quelle", "shop", "20260101T000000Z");
        Directory.CreateDirectory(half);
        await File.WriteAllTextAsync(Path.Combine(half, Catalog.DumpFile + ".part"), "halb", World.Ct);
        var foreign = Path.Combine(world.Options.BackupFolder, "eigene-notizen.txt");
        await File.WriteAllTextAsync(foreign, "bleibt", World.Ct);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(world.Options.DataFolder, "backupall.db*")) File.Delete(file);
        await world.Restart();
        Assert.Equal(backup.Id, Assert.Single(world.Catalog.All).Manifest.Id);
        Assert.False(Directory.Exists(half));
        Assert.True(File.Exists(foreign));
        await world.Catalog.CheckStore();
    }

    [Fact]
    public async Task Nothing_is_written_when_the_folder_of_the_backups_is_not_the_usual_one()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        await world.Backup(server, "shop");
        Directory.Move(world.Options.BackupFolder, world.Options.BackupFolder + "-weg");
        Directory.CreateDirectory(world.Options.BackupFolder);
        Assert.Contains("eingebunden", (await Assert.ThrowsAsync<UserError>(() => world.Backup(server, "shop"))).Message);
        Assert.Empty(world.Files());

        // Once the right folder is back, the backups are there again without a new start.
        var state = world.Get<StoreState>();
        await state.Update();
        Assert.NotNull(state.Error);
        await world.Catalog.Delete(world.Catalog.All.Single().Manifest.Id);
        Directory.Delete(world.Options.BackupFolder);
        Directory.Move(world.Options.BackupFolder + "-weg", world.Options.BackupFolder);
        await state.Update();
        Assert.Null(state.Error);
        Assert.Single(world.Catalog.All);
    }

    [Fact]
    public async Task Without_superuser_the_roles_come_without_passwords()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(18);
        await World.Sql(postgres, "postgres", "create role sicherung login", "grant pg_read_all_data to sicherung", "create database shop");
        await World.Sql(postgres, "shop", "create table t as select 1 x");
        var backup = await world.Backup(server with { Username = "sicherung" }, "shop");
        Assert.False(backup.RolePasswords);
        await world.Get<RestoreJob>().Probe(backup.Id, new(), World.Ct);
    }
}
