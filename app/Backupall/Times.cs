using Cronos;

namespace Backupall;

/// <summary>When a schedule runs. <see cref="Kind"/>: hourly, daily, weekly, monthly or cron.</summary>
/// <param name="At">Times such as 03:00. For hourly only the minute counts.</param>
/// <param name="Weekdays">0 is Sunday.</param>
/// <param name="MonthDays">32 is the last day of the month.</param>
public sealed record Times(string Kind, int EveryHours = 1, string[]? At = null, int[]? Weekdays = null, int[]? MonthDays = null, string? Cron = null)
{
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone) =>
        Expressions().Select(e => e.GetNextOccurrence(after, zone)).Where(n => n is not null).Min();

    public DateTimeOffset? Previous(DateTimeOffset before, TimeZoneInfo zone) =>
        Expressions().Select(e => e.GetPreviousOccurrence(before, zone)).Where(p => p is not null).Max();

    public IReadOnlyList<DateTimeOffset> NextRuns(DateTimeOffset after, TimeZoneInfo zone, int count)
    {
        var runs = new List<DateTimeOffset>();
        while (runs.Count < count && Next(runs.Count == 0 ? after : runs[^1], zone) is { } next) runs.Add(next);
        return runs;
    }

    public void Check()
    {
        if (Next(DateTimeOffset.UtcNow, TimeZoneInfo.Utc) is null) throw new UserError("Dieser Zeitplan würde nie laufen.");
    }

    private IEnumerable<CronExpression> Expressions()
    {
        if (Kind == "cron")
        {
            if (string.IsNullOrWhiteSpace(Cron)) throw new UserError("Der Cron-Ausdruck fehlt.");
            try { return [CronExpression.Parse(Cron.Trim())]; }
            catch (CronFormatException e) { throw new UserError($"Der Cron-Ausdruck ist ungültig: {e.Message}"); }
        }
        if (At is not { Length: > 0 }) throw new UserError("Es fehlt eine Uhrzeit.");
        var times = At.Select(a => TimeOnly.TryParseExact(a, "HH:mm", out var t) ? t : throw new UserError($"„{a}“ ist keine Uhrzeit.")).ToList();
        IEnumerable<string> lines = Kind switch
        {
            "hourly" when EveryHours is >= 1 and <= 23 => times.Take(1).Select(t => $"{t.Minute} */{EveryHours} * * *"),
            "hourly" => throw new UserError("Der Abstand muss zwischen 1 und 23 Stunden liegen."),
            "daily" => times.Select(t => $"{t.Minute} {t.Hour} * * *"),
            "weekly" => times.Select(t => $"{t.Minute} {t.Hour} * * {Join(Weekdays, 0, 6, "Wochentag")}"),
            "monthly" => times.SelectMany(t => MonthLines(t)),
            _ => throw new UserError("Unbekannte Art von Zeitplan."),
        };
        return lines.Select(l => CronExpression.Parse(l)).ToList();
    }

    private IEnumerable<string> MonthLines(TimeOnly t)
    {
        var days = (MonthDays ?? []).Distinct().ToArray();
        if (days.Contains(32)) yield return $"{t.Minute} {t.Hour} L * *";
        var fixedDays = days.Where(d => d != 32).ToArray();
        if (fixedDays.Length > 0 || days.Length == 0) yield return $"{t.Minute} {t.Hour} {Join(fixedDays, 1, 31, "Tag")} * *";
    }

    private static string Join(int[]? values, int min, int max, string what)
    {
        if (values is not { Length: > 0 }) throw new UserError($"Es fehlt mindestens ein {what}.");
        if (values.Any(v => v < min || v > max)) throw new UserError($"Ungültiger {what}.");
        return string.Join(',', values.Distinct().Order());
    }
}

/// <summary>How many states stay: the newest ones, and the newest one of each day, week and month that has any.</summary>
public sealed record Retention(int Last, int Daily, int Weekly, int Monthly)
{
    public void Check()
    {
        if (new[] { Last, Daily, Weekly, Monthly }.Any(n => n is < 0 or > 1000)) throw new UserError("Die Aufbewahrung muss zwischen 0 und 1000 liegen.");
        if (Last + Daily + Weekly + Monthly == 0) throw new UserError("Die Aufbewahrung muss mindestens einen Stand behalten.");
    }

    public IReadOnlyList<T> Expired<T>(IEnumerable<T> all, Func<T, DateTimeOffset> at, TimeZoneInfo zone) where T : notnull
    {
        var newestFirst = all.OrderByDescending(at).ToList();
        var keep = new HashSet<T>(newestFirst.Take(Math.Max(Last, 1)));
        Keep(Daily, d => d);
        Keep(Weekly, d => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)));
        Keep(Monthly, d => new DateOnly(d.Year, d.Month, 1));
        return newestFirst.Where(b => !keep.Contains(b)).ToList();

        void Keep(int count, Func<DateOnly, DateOnly> period)
        {
            var groups = newestFirst.GroupBy(b => period(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at(b), zone).DateTime)));
            foreach (var group in groups.Take(count)) keep.Add(group.First());
        }
    }
}
