namespace Backupall.Tests;

public sealed class RulesTests
{
    private static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");
    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("modgud_*", "modgud_system", true)]
    [InlineData("modgud_*", "modgud", false)]
    [InlineData("modgud*", "modgud", true)]
    [InlineData("modgud_*", "modgudXsystem", false)]
    [InlineData("*_prod", "shop_prod", true)]
    [InlineData("*_prod", "shop_prod2", false)]
    [InlineData("a.c", "abc", false)]
    [InlineData("a?c", "abc", true)]
    [InlineData("*", "irgendwas mit [Klammern]", true)]
    public void A_pattern_matches_as_written(string pattern, string database, bool matches) => Assert.Equal(matches, Selection.Matches(pattern, database));

    [Fact]
    public void What_was_chosen_by_hand_goes_before_the_rules_and_the_first_rule_before_the_others()
    {
        Rule[] rules = [new(2, 1, 1, "*", 20, false), new(1, 1, 0, "modgud_*", 10, false), new(3, 1, 2, "x*", 30, true)];
        Assert.Equal(new Assignment("rule", 10, 1), Selection.Resolve("modgud_neu", rules, null));
        Assert.Equal(new Assignment("rule", 20, 2), Selection.Resolve("shelf", rules, null));
        Assert.Equal("excluded", Selection.Resolve("modgud_test", rules, new(1, "modgud_test", "exclude", null, false)).State);
        Assert.Equal(new Assignment("manual", 30, null), Selection.Resolve("modgud_neu", rules, new(1, "modgud_neu", "include", 30, false)));
        Assert.Equal("paused", Selection.Resolve("modgud_neu", rules, new(1, "modgud_neu", "auto", null, true)).State);
        Assert.Equal("paused", Selection.Resolve("xy", rules[2..], null).State);
        Assert.Equal("none", Selection.Resolve("shelf", rules[1..2], null).State);
    }

    [Fact]
    public void Times_follow_the_zone_also_when_the_clock_changes()
    {
        var daily = new Times("daily", At: ["03:30", "15:00"]);
        Assert.Equal([At("2026-01-10T03:30+01:00"), At("2026-01-10T15:00+01:00"), At("2026-01-11T03:30+01:00")], daily.NextRuns(At("2026-01-10T00:00+01:00"), Vienna, 3));
        // 02:30 does not exist on 29 March 2026 and exists twice on 25 October 2026.
        var night = new Times("daily", At: ["02:30"]);
        Assert.Equal(At("2026-03-29T03:00+02:00"), night.Next(At("2026-03-29T00:00+01:00"), Vienna));
        Assert.Equal([At("2026-10-25T02:30+02:00"), At("2026-10-26T02:30+01:00")], night.NextRuns(At("2026-10-25T00:00+02:00"), Vienna, 2));
    }

    [Fact]
    public void Every_kind_of_schedule_has_its_runs()
    {
        var from = At("2026-02-26T12:00+01:00");
        Assert.Equal(At("2026-02-26T16:15+01:00"), new Times("hourly", 4, ["00:15"]).Next(At("2026-02-26T12:20+01:00"), Vienna));
        Assert.Equal(At("2026-03-01T04:00+01:00"), new Times("weekly", At: ["04:00"], Weekdays: [0, 3]).Next(from, Vienna));
        Assert.Equal([At("2026-02-28T04:00+01:00"), At("2026-03-15T04:00+01:00")], new Times("monthly", At: ["04:00"], MonthDays: [15, 32]).NextRuns(from, Vienna, 2));
        Assert.Equal(At("2026-02-27T05:05+01:00"), new Times("cron", Cron: "5 5 * * 5").Next(from, Vienna));
    }

    [Fact]
    public void A_schedule_that_cannot_run_is_refused()
    {
        Assert.Throws<UserError>(() => new Times("daily", At: []).Check());
        Assert.Throws<UserError>(() => new Times("daily", At: ["25:00"]).Check());
        Assert.Throws<UserError>(() => new Times("weekly", At: ["03:00"], Weekdays: []).Check());
        Assert.Throws<UserError>(() => new Times("cron", Cron: "kaputt").Check());
        Assert.Throws<UserError>(() => new Times("cron", Cron: "0 0 30 2 *").Check());
        Assert.Throws<UserError>(() => new Times("hourly", 0, ["00:00"]).Check());
    }

    [Fact]
    public void Retention_keeps_the_newest_of_each_period_and_never_drops_the_newest_of_all()
    {
        var all = Enumerable.Range(0, 60).SelectMany(d => new[] { At("2026-03-31T03:00+02:00").AddDays(-d), At("2026-03-31T15:00+02:00").AddDays(-d) }).ToList();
        var kept = all.Except(new Retention(1, 3, 2, 2).Expired(all, d => d, Vienna)).Order().ToList();
        // Days: 31, 30, 29. Weeks: the one of the 30th and the one before, which ended on the 29th. Months: March and February.
        Assert.Equal([At("2026-02-28T15:00+02:00"), At("2026-03-29T15:00+02:00"), At("2026-03-30T15:00+02:00"), At("2026-03-31T15:00+02:00")], kept);
        Assert.Empty(new Retention(0, 0, 0, 1).Expired([all[0]], d => d, Vienna));
    }

    [Theory]
    [InlineData("a b", "a%20b")]
    [InlineData("../x", "%2E.%2Fx")]
    [InlineData("..", "%2E.")]
    [InlineData("devorbs_first-test", "devorbs_first-test")]
    public void The_folder_of_a_database_cannot_leave_its_place(string database, string folder) => Assert.Equal(folder, Catalog.FolderOf(database));
}
