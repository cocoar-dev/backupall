namespace Backupall.Tests;

public sealed class RestoreTests
{
    private static readonly string[] Content =
    [
        "create extension vector", "create extension pg_trgm", "create schema lager authorization laden",
        "create table lager.ware (id int primary key generated always as identity, name text not null, lage vector(3), bild bytea)",
        "alter table lager.ware owner to laden", "create index on lager.ware using gin (name gin_trgm_ops)",
        "insert into lager.ware (name, lage, bild) select 'Ware ' || i, '[1,2,3]', sha256(i::text::bytea) from generate_series(1, 5000) i",
        "create view lager.anzahl as select count(*) from lager.ware", "grant usage on schema lager to leser", "grant select on lager.ware to leser",
        "select lo_from_bytea(0, 'grosses Objekt')",
    ];

    private const string Fingerprint = """
        select (select count(*) || md5(string_agg(w::text, '' order by id)) from lager.ware w) || (select count(*) from pg_largeobject_metadata)
          || (select string_agg(relname || relkind::text || pg_get_userbyid(relowner) || coalesce(relacl::text, ''), ',' order by relname) from pg_class where relnamespace = 'lager'::regnamespace)
        """;

    private const string DatabaseFingerprint = """
        select pg_get_userbyid(datdba) || pg_encoding_to_char(encoding) || datcollate || datctype || datlocprovider::text
          || (select string_agg(a::text, ',' order by a::text) from unnest(datacl) a)
          || (select string_agg(coalesce(setrole::regrole::text, '') || setconfig::text, ',' order by setrole) from pg_db_role_setting where setdatabase = d.oid)
        from pg_database d where datname = current_database()
        """;

    private static async Task Fill(TemporaryPostgres postgres, string database)
    {
        await World.Sql(postgres, "postgres", "create role laden login password 'geheim'", "create role leser login", "create role \"Mit Leer'zeichen\"",
            $"create database {PgServer.Name(database)} template template0 owner laden locale 'en_US.UTF-8'",
            $"revoke all on database {PgServer.Name(database)} from public", $"grant connect on database {PgServer.Name(database)} to leser with grant option",
            $"alter database {PgServer.Name(database)} set search_path = \"$user\", lager, public", $"alter role leser in database {PgServer.Name(database)} set statement_timeout = '7s'");
        await World.Sql(postgres, database, [.. Content, "create table lager.\"Größe\" (x int)", "alter table lager.\"Größe\" owner to \"Mit Leer'zeichen\""]);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    public async Task A_restored_database_is_like_the_original_also_on_another_server(int major)
    {
        await using var world = new World();
        const string database = "shop-prod 'x'";
        var (source, from) = await world.AddServer(major);
        await Fill(from, database);
        var backup = await world.Backup(source, database);
        var (target, to) = await world.AddServer(major, "ziel");

        var check = await world.Get<RestoreJob>().Check(backup.Id, target, "kopie", World.Ct);
        Assert.Equal(["Mit Leer'zeichen", "laden", "leser"], check.MissingRoles.Order(StringComparer.Ordinal));
        Assert.Empty(check.Problems);
        await Assert.ThrowsAsync<UserError>(() => world.Get<RestoreJob>().Run(1, new(backup.Id, target.Id, "kopie", false, CreateRoles: false), target, new(), World.Ct));
        await world.Get<RestoreJob>().Run(2, new(backup.Id, target.Id, "kopie", false, CreateRoles: true), target, new(), World.Ct);

        Assert.Equal(await World.Read(from, database, Fingerprint), await World.Read(to, "kopie", Fingerprint));
        Assert.Equal(await World.Read(from, database, DatabaseFingerprint), await World.Read(to, "kopie", DatabaseFingerprint));
        const string password = "select rolpassword from pg_authid where rolname = 'laden'";
        Assert.Equal(await World.Read(from, "postgres", password), await World.Read(to, "postgres", password));

        await world.Get<RestoreJob>().Probe(backup.Id, new(), World.Ct);
        Assert.True(world.Catalog.Get(backup.Id).Probe!.Ok);
    }

    [Fact]
    public async Task A_backup_goes_into_a_newer_version()
    {
        await using var world = new World();
        var (source, from) = await world.AddServer(17);
        await Fill(from, "shop");
        var backup = await world.Backup(source, "shop");
        var (target, to) = await world.AddServer(19, "neu");
        await world.Get<RestoreJob>().Run(1, new(backup.Id, target.Id, "shop", false, CreateRoles: true), target, new(), World.Ct);
        Assert.Equal(await World.Read(from, "shop", Fingerprint), await World.Read(to, "shop", Fingerprint));
    }

    [Fact]
    public async Task Overwriting_keeps_the_state_before_and_works_while_somebody_is_connected()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        await World.Sql(postgres, "shop", "create table stand (wert text)", "insert into stand values ('alt')");
        var backup = await world.Backup(server, "shop");
        await World.Sql(postgres, "shop", "update stand set wert = 'neu'");
        var request = new RestoreRequest(backup.Id, server.Id, "shop", Overwrite: false, CreateRoles: false);
        await Assert.ThrowsAsync<UserError>(() => world.Get<RestoreJob>().Run(1, request, server, new(), World.Ct));
        Assert.Equal("neu", await World.Read(postgres, "shop", "select wert from stand"));

        await using var somebody = await PgServer.Open(postgres.Endpoint, "shop", World.Ct);
        var check = await world.Get<RestoreJob>().Check(backup.Id, server, "shop", World.Ct);
        Assert.Equal((true, 1), (check.TargetExists, check.Connections));
        Assert.Contains("PostgreSQL 19 auf beiden Seiten", check.Fits);
        await world.Get<RestoreJob>().Run(2, request with { Overwrite = true }, server, new(), World.Ct);
        Assert.Equal("alt", await World.Read(postgres, "shop", "select wert from stand"));
        Assert.Equal("postgres,shop", await World.Read(postgres, "postgres", "select string_agg(datname, ',' order by datname) from pg_database where not datistemplate"));

        var before = Assert.Single(world.Catalog.All, b => b.Manifest.Trigger == "before-restore");
        await world.Get<RestoreJob>().Run(3, new(before.Manifest.Id, server.Id, "davor", false, false), server, new(), World.Ct);
        Assert.Equal("neu", await World.Read(postgres, "davor", "select wert from stand"));
    }

    [Fact]
    public async Task A_dump_that_was_downloaded_can_be_restored_with_pg_restore_and_a_damaged_one_breaks_off()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop", "create database kopie");
        await World.Sql(postgres, "shop", "create table stand as select i, sha256(i::text::bytea) from generate_series(1, 20000) i");
        var backup = await world.Backup(server, "shop");
        using var dump = new MemoryStream();
        await world.Get<RestoreJob>().CopyDump(backup.Id, dump, World.Ct);
        dump.Position = 0;
        await Pipeline.Run([world.Get<PgTools>().Restore(19, postgres.Endpoint, "kopie")], dump, null, World.Ct);
        Assert.Equal("20000", await World.Read(postgres, "kopie", "select count(*) from stand"));

        var file = Path.Combine(world.Options.BackupFolder, backup.Id, Catalog.DumpFile);
        var bytes = await File.ReadAllBytesAsync(file, World.Ct);
        bytes[^1000] ^= 1;
        await File.WriteAllBytesAsync(file, bytes, World.Ct);
        await Assert.ThrowsAsync<UserError>(() => world.Get<RestoreJob>().CopyDump(backup.Id, Stream.Null, World.Ct));
    }

    [Fact]
    public async Task A_restore_that_fails_leaves_the_target_as_it_was()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(18);
        await World.Sql(postgres, "postgres", "create database shop");
        await World.Sql(postgres, "shop", "create table stand as select i, sha256(i::text::bytea) from generate_series(1, 200000) i");
        var backup = await world.Backup(server, "shop");
        var file = Path.Combine(world.Options.BackupFolder, backup.Id, Catalog.DumpFile);
        var bytes = await File.ReadAllBytesAsync(file, World.Ct);
        bytes[^1000] ^= 1;
        await File.WriteAllBytesAsync(file, bytes, World.Ct);

        await Assert.ThrowsAsync<UserError>(() => world.Get<RestoreJob>().Run(1, new(backup.Id, server.Id, "shop", true, false), server, new(), World.Ct));
        Assert.Equal("200000", await World.Read(postgres, "shop", "select count(*) from stand"));
        Assert.Equal("0", await World.Read(postgres, "postgres", "select count(*) from pg_database where datname like 'backupall%'"));
        await Assert.ThrowsAsync<UserError>(() => world.Get<RestoreJob>().Probe(backup.Id, new(), World.Ct));
        Assert.False(world.Catalog.Get(backup.Id).Probe!.Ok);
    }

    [Fact]
    public async Task What_the_target_cannot_take_is_said_before()
    {
        await using var world = new World();
        var (source, postgres) = await world.AddServer(19);
        await World.Sql(postgres, "postgres", "create database shop");
        var backup = await world.Backup(source, "shop");
        var (older, _) = await world.AddServer(18, "aelter");
        Assert.Single((await world.Get<RestoreJob>().Check(backup.Id, older, "shop", World.Ct)).Problems);
        Assert.Throws<UserError>(() => RestoreJob.CheckName("postgres"));
        Assert.Throws<UserError>(() => RestoreJob.CheckName(new string('ä', 32)));
    }

    /// <summary>The commands of docs/notfall.md.</summary>
    [Fact]
    public async Task A_backup_can_be_restored_without_the_app()
    {
        await using var world = new World();
        var (server, postgres) = await world.AddServer(18, superuser: "chef");
        await World.Sql(postgres, "postgres", "create role laden", "create database geo owner laden");
        await World.Sql(postgres, "geo", "create extension postgis", "create table ort as select st_point(i, i) p from generate_series(1, 80) i", "alter table ort owner to laden");
        var backup = await world.Backup(server, "geo");
        var (_, empty) = await world.AddServer(18, "leer", "chef");
        var script = $"""
            set -eu -o pipefail
            cd '{Path.Combine(world.Options.BackupFolder, backup.Id)}'
            export PGHOST='{empty.Endpoint.Host}' PGUSER=chef PATH=/usr/lib/postgresql/18/bin:$PATH
            age --decrypt --identity '{world.Get<Secrets>().BackupKeyFile}' roles.sql.age | psql --dbname=postgres
            createdb --template=template0 geo
            age --decrypt --identity '{world.Get<Secrets>().BackupKeyFile}' database.dump.age | pg_restore --exit-on-error --dbname=geo
            """;
        await Pipeline.Run([new("bash", ["-c", script])], null, null, World.Ct);
        Assert.Equal("80laden", await World.Read(empty, "geo", "select count(*) || (select tableowner from pg_tables where tablename = 'ort') from ort"));
        await world.Get<RestoreJob>().Probe(backup.Id, new(), World.Ct);
    }
}
