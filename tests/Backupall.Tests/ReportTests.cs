namespace Backupall.Tests;

public sealed class ReportTests
{
    private static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");
    private static readonly Times Nightly = new("daily", At: ["03:30"]);
    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    private static DateOnly Day(string text) => DateOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static Run Backup(string start, string status = "ok", string database = "shop", int seconds = 60, long bytes = 100, string? schedule = "1", string? message = null, string kind = "backup") =>
        new(0, kind, 1, "Quelle", database, status, "schedule", At(start), At(start), status == "running" ? null : At(start).AddSeconds(seconds), bytes, message, null, schedule);

    private static async Task Store(World world, string at, string database = "shop", long size = 100, string server = "quelle", bool bucket = false) => await world.Catalog.Add(new()
    {
        Id = world.Catalog.NewId(server, database, At(at)), ServerKey = server, ServerName = "Quelle", Database = database, CreatedAt = At(at), Trigger = "schedule", ToolMajor = 18, Seconds = 90, RolePasswords = true,
        Bucket = bucket ? new(1, size, 1, 0, 0, size, []) : null,
        Facts = bucket ? null : new()
        {
            ServerVersion = "18.1", ServerMajor = 18, Superuser = "postgres", Owner = "postgres", Encoding = "UTF8", LocaleProvider = "libc", Collate = "C", Ctype = "C", Size = size, Tables = 1,
            Extensions = [], Roles = [], Settings = [],
        },
        Files = [new(Catalog.DumpFile, size, "")],
    });

    [Fact]
    public void A_backup_is_overdue_once_its_time_and_the_grace_have_passed()
    {
        string State(string now, string? last, bool open = false, bool failed = false) => Reports.StateOf(new("rule", 1, 1), last is null ? null : At(last), failed, Reports.DueAt(Nightly, At(now), open, Vienna));
        Assert.Equal("current", State("2026-05-04T12:00+02:00", "2026-05-04T03:30:07+02:00"));
        Assert.Equal("overdue", State("2026-05-04T12:00+02:00", "2026-05-03T03:30:07+02:00"));
        // It began a moment ago, or still waits for others.
        Assert.Equal("current", State("2026-05-04T03:40+02:00", "2026-05-03T03:30:07+02:00"));
        Assert.Equal("current", State("2026-05-04T12:00+02:00", "2026-05-03T03:30:07+02:00", open: true));
        Assert.Equal("overdue", State("2026-05-04T12:00+02:00", "2026-05-02T03:30:07+02:00", open: true));
        // One made by hand in between counts.
        Assert.Equal("current", State("2026-05-04T12:00+02:00", "2026-05-04T09:00+02:00"));
        Assert.Equal("waiting", State("2026-05-04T12:00+02:00", null));
        Assert.Equal("failed", State("2026-05-04T12:00+02:00", "2026-05-04T03:30:07+02:00", failed: true));
        Assert.Equal("excluded", Reports.StateOf(new("excluded", null, null), null, true, null));
    }

    [Fact]
    public void What_is_due_follows_the_zone_when_the_clock_changes()
    {
        Assert.Equal(At("2026-03-29T03:30+02:00"), Reports.DueAt(Nightly, At("2026-03-29T12:00+02:00"), false, Vienna));
        Assert.Equal(At("2026-03-28T03:30+01:00"), Reports.DueAt(Nightly, At("2026-03-29T12:00+02:00"), true, Vienna));
        Assert.Equal(At("2026-02-28T04:00+01:00"), Reports.DueAt(new("monthly", At: ["04:00"], MonthDays: [32]), At("2026-03-15T00:00+01:00"), false, Vienna));
    }

    [Fact]
    public void A_run_counts_for_the_day_of_the_zone_on_which_it_began()
    {
        Run[] runs = [Backup("2026-06-30T21:59:59Z"), Backup("2026-06-30T22:00:00Z"), Backup("2026-07-01T21:59:00Z", seconds: 600), Backup("2026-07-01T22:00:00Z", "failed", bytes: 0), Backup("2026-07-01T10:00:00Z", kind: "probe")];
        var days = Reports.PerDay(runs, [], Day("2026-06-30"), Day("2026-07-02"), null, Vienna);
        Assert.Equal([(1, 0), (2, 0), (0, 1)], days.Select(d => (d.Ok, d.Failed)));
        Assert.Equal([60, 660, 0], days.Select(d => d.Seconds));
        Assert.Equal([100, 200, 0], days.Select(d => d.Bytes));
        // The day on which the clock changes has 25 hours.
        Assert.Equal(3, Reports.PerDay([Backup("2026-10-24T22:00Z"), Backup("2026-10-25T12:00Z"), Backup("2026-10-25T22:59Z"), Backup("2026-10-25T23:00Z")], [], Day("2026-10-25"), Day("2026-10-25"), null, Vienna)[0].Ok);
    }

    [Fact]
    public void Days_without_a_snapshot_had_no_backups_or_are_unknown()
    {
        Snapshot[] snapshots = [new(Day("2026-05-02"), "a", "x", "postgres", 1, 10), new(Day("2026-05-02"), "a", "y", "postgres", 2, 20), new(Day("2026-05-02"), "b", "z", "s3", 1, 5)];
        var days = Reports.PerDay([], snapshots, Day("2026-05-01"), Day("2026-05-04"), (Day("2026-05-02"), Day("2026-05-03")), Vienna);
        Assert.Null(days[0].Storage);
        Assert.Equal(new Dictionary<string, long> { ["postgres"] = 30, ["s3"] = 5 }, days[1].Storage);
        Assert.Empty(days[2].Storage!);
        Assert.Null(days[3].Storage);
    }

    [Fact]
    public void The_days_of_a_schedule_are_those_of_what_it_secures()
    {
        static Source Secured(string database, long? schedule) => new(1, "Quelle", "postgres", database, schedule is null ? "none" : "current", schedule, null, null, null, null, null);
        Run[] runs =
        [
            Backup("2026-05-02T01:30Z", database: "a") with { ServerId = null }, Backup("2026-05-02T01:30Z", "failed", "b"), Backup("2026-05-03T01:30Z", database: "a"), Backup("2026-05-03T01:30Z", "failed", "c"),
            Backup("2026-05-03T01:30Z", "failed", "lose"), Backup("2026-05-03T01:30Z", "failed", "a") with { ServerId = 2 },
        ];
        var groups = Reports.Protections([Secured("a", 1), Secured("b", 1), Secured("c", 2), Secured("lose", null)], runs, Day("2026-05-01"), Day("2026-05-03"), Vienna);
        Assert.Equal([1, 2], groups.Select(g => g.ScheduleId));
        Assert.Equal([(0, 0), (1, 1), (1, 0)], groups[0].Days.Select(d => (d.Ok, d.Failed)));
        Assert.Equal([(0, 0), (0, 0), (0, 1)], groups[1].Days.Select(d => (d.Ok, d.Failed)));
    }

    [Fact]
    public void The_timeline_joins_what_was_queued_together()
    {
        Run[] runs =
        [
            Backup("2026-05-03T09:00Z"), Backup("2026-05-04T01:30:00Z", database: "a"), Backup("2026-05-04T01:30:01Z", "failed", "b", 300), Backup("2026-05-04T01:30:01Z", database: "c", schedule: "2"),
            Backup("2026-05-04T05:00Z", database: "a", schedule: null), Backup("2026-05-04T09:59Z", "running", "a"),
        ];
        var batches = Reports.Timeline(runs, At("2026-05-04T10:00Z"), id => $"Plan {id}");
        Assert.Equal([("Plan 1", 2), ("Plan 2", 1), (null, 1), ("Plan 1", 1)], batches.Select(b => (b.Schedule, b.Databases.Length)));
        Assert.Equal(["b"], batches[0].Failed);
        Assert.Equal(At("2026-05-04T01:35:01Z"), batches[0].End);
        Assert.Null(batches[3].End);
    }

    [Fact]
    public void The_timeline_tells_a_lost_schedule_from_a_backup_made_by_hand()
    {
        Run[] runs = [Backup("2026-05-04T05:00:00Z", schedule: null), Backup("2026-05-04T05:00:01Z", schedule: null) with { Trigger = "manual" }];
        Assert.Equal([(null, "schedule"), (null, "manual")], Reports.Timeline(runs, At("2026-05-04T10:00Z"), _ => null).Select(b => (b.Schedule, b.Trigger)));
    }

    [Fact]
    public void A_failure_is_open_until_a_backup_succeeds()
    {
        var problems = Reports.Problems([Backup("2026-05-01T01:00Z", "failed", "a", message: "weg"), Backup("2026-05-02T01:00Z", database: "a"), Backup("2026-05-01T01:00Z", database: "b"), Backup("2026-05-02T01:00Z", "failed", "b"), Backup("2026-05-01T01:00Z")]);
        Assert.Equal([("b", 1, true), ("a", 1, false)], problems.Select(p => (p.Database, p.Count, p.Open)));
        Assert.Equal("weg", problems[1].Message);
    }

    [Fact]
    public void A_report_goes_back_to_the_first_data_but_at_least_a_week()
    {
        var today = Day("2026-05-20");
        Assert.Equal((Day("2026-04-21"), today), Reports.Range(30, null, today, Day("2025-01-01")));
        Assert.Equal((Day("2026-05-03"), today), Reports.Range(30, null, today, Day("2026-05-03")));
        Assert.Equal((Day("2026-05-14"), today), Reports.Range(30, null, today, today));
        Assert.Equal((Day("2026-02-01"), Day("2026-02-28")), Reports.Range(null, "2026-02", today, today));
        Assert.Equal((Day("2026-05-01"), today), Reports.Range(null, "2026-05", today, today));
        foreach (var month in new[] { "2026-06", "2026-13", "kaputt" }) Assert.Throws<UserError>(() => Reports.Range(null, month, today, today));
        Assert.Throws<UserError>(() => Reports.Range(0, null, today, today));
    }

    [Theory]
    [InlineData("shop", "shop")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("sagt \"nein\"\n", "\"sagt \"\"nein\"\"\n\"")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("-", "'-")]
    public void A_field_of_the_table_stays_text(string value, string field) => Assert.Equal(field, Reports.Field(value));

    [Fact]
    public async Task Snapshots_fill_the_past_once_and_keep_what_was_removed_later()
    {
        await using var world = new World();
        world.Db.AddServer(new(0, "speicher", "Speicher", "192.0.2.10", 443, "x", "", 1, null, null, Server.S3));
        await Store(world, "2026-05-01T22:30Z", size: 10);
        await Store(world, "2026-05-03T01:30Z", size: 20);
        await Store(world, "2026-05-03T02:00Z", "bilder", 1000, "speicher", bucket: true);
        var snapshots = world.Get<Snapshots>();
        // What a bucket takes today is measured, see BucketTests.
        long[] Total(string from, string to) => world.Db.Snapshots(Day(from), Day(to)).Where(s => s.Kind == Server.Postgres).GroupBy(s => s.Day).Select(g => g.Sum(s => s.Bytes)).ToArray();

        // 22:30 in UTC is already the 2nd in Vienna.
        snapshots.Take(At("2026-05-04T10:00Z"));
        Assert.Equal((Day("2026-05-02"), Day("2026-05-04")), world.Db.NotedDays());
        Assert.Equal([10, 30, 30], Total("2026-05-01", "2026-05-04"));
        Assert.Equal(Day("2026-05-04"), world.Db.SnapshotsSince);
        Assert.Equal(["s3", "postgres"], world.Db.Snapshots(Day("2026-05-04"), Day("2026-05-04")).Select(s => s.Kind).OrderDescending());

        // The current day changes, one that is over does not.
        await world.Catalog.Delete(world.Catalog.Of("quelle", "shop").MinBy(b => b.Manifest.CreatedAt)!.Manifest.Id);
        snapshots.Take(At("2026-05-04T21:59Z"));
        world.Db.DeleteServer(world.Db.Servers()[0].Id);
        await Store(world, "2026-05-05T01:30Z", size: 5);
        await world.Restart();
        world.Get<Snapshots>().Take(At("2026-05-07T01:00Z"));
        Assert.Equal([10, 30, 20, 25, 25, 25], Total("2026-05-01", "2026-05-07"));
        Assert.Equal(Day("2026-05-04"), world.Db.SnapshotsSince);
        // The server is gone, its kind is not.
        Assert.Contains(world.Db.Snapshots(Day("2026-05-07"), Day("2026-05-07")), s => s is { Database: "bilder", Kind: "s3" });

        // No more than a year stays.
        world.Get<Snapshots>().Take(At("2027-05-06T12:00Z"));
        Assert.Equal(Day("2026-05-06"), world.Db.NotedDays()!.Value.First);
    }

    [Fact]
    public async Task The_backups_tell_what_was_done_before_the_first_run()
    {
        await using var world = new World();
        await Store(world, "2026-05-01T01:30Z", size: 10);
        await Store(world, "2026-05-02T01:30Z", "=shop", 20);
        var (name, text) = world.Get<Reports>().Csv(30, null, At("2026-05-03T10:00Z"));
        Assert.Equal("backupall-2026-04-27-2026-05-03.csv", name);
        Assert.Equal("2026-05-02 03:30:00;2026-05-02 03:31:30;Backup;Zeitplan;Quelle;'=shop;fertig;90;20;", text.Split("\r\n")[2]);
    }
}
