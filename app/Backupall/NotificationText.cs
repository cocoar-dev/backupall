using System.Globalization;

namespace Backupall;

/// <summary>Puts what happened into words. A title says the most important on its own, because a phone often shows no more.</summary>
public static class NotificationText
{
    public static Message Problems(IReadOnlyList<Problem> all, bool again, DateTimeOffset now)
    {
        // The folder explains the backups that failed because of it, and so does a server that does not answer.
        var folder = all.Any(p => p.Scope == "folder");
        var away = all.Where(p => p.Scope is not (null or "folder")).Select(p => p.Server).Distinct().ToList();
        var failed = all.Where(p => p.Scope is null && p.Event == "failed").ToList();
        var overdue = all.Where(p => p.Scope is null && p.Event == "overdue").ToList();
        List<string> title = [];
        if (folder) title.Add("Backup-Ordner nicht nutzbar");
        if (away.Count > 0) title.Add(away.Count == 1 ? $"{away[0]} nicht erreichbar" : $"{away.Count} Server nicht erreichbar");
        if (failed.Count == 1) title.Add($"{failed[0].What} fehlgeschlagen: {failed[0].Database} auf {failed[0].Server}");
        else if (failed.Count > 1) title.Add($"{Count(failed.Select(p => p.What).ToList())} fehlgeschlagen{On(failed)}");
        if (overdue.Count == 1) title.Add($"Backup überfällig: {overdue[0].Database} auf {overdue[0].Server}");
        else if (overdue.Count > 1) title.Add($"{overdue.Count} Backups überfällig{On(overdue)}");

        var parts = all.OrderBy(p => p.Scope is null).ThenBy(p => p.Server).GroupBy(p => (p.ServerId, p.Server, p.Event, p.What, Reason: p.Scope ?? p.Reason)).Select(g =>
            g.Key.What == "folder" ? g.First().Reason : $"{g.Key.Server}: {Count(g.Select(p => p.What).ToList())} {(g.Key.Event == "failed" ? "fehlgeschlagen" : "überfällig")}\n{Names(g.Select(p => p.Database))}\n{g.First().Reason}".TrimEnd());
        return new("problem", (again ? "Weiterhin: " : "") + string.Join(", ", title), string.Join("\n\n", parts), now);
    }

    public static Message Recovered(bool folder, IReadOnlyList<(string What, string Server, string Database)> back, DateTimeOffset now)
    {
        List<string> title = [];
        if (folder) title.Add("Backup-Ordner wieder nutzbar");
        if (back.Count == 1) title.Add($"Läuft wieder: {back[0].What} von {back[0].Database} auf {back[0].Server}");
        else if (back.Count > 1) title.Add($"Läuft wieder: {Count(back.Select(b => b.What).ToList())}{(back.Select(b => b.Server).Distinct().Count() == 1 ? $" auf {back[0].Server}" : "")}");
        var parts = back.GroupBy(b => (b.Server, b.What)).Select(g => $"{g.Key.Server}: {Count(g.Select(b => b.What).ToList())} wieder in Ordnung\n{Names(g.Select(b => b.Database))}");
        return new("recovered", string.Join(", ", title), back.Count == 0 ? "Backups sind wieder möglich." : string.Join("\n\n", parts), now);
    }

    public static Message Restored(IReadOnlyList<(string Server, string Database, string Text)> done, DateTimeOffset now) => new("restored",
        done.Count == 1 ? $"Restore fertig: {done[0].Database} auf {done[0].Server}" : $"{done.Count} Restores fertig",
        string.Join("\n\n", done.Select(d => $"{d.Database} auf {d.Server}\n{d.Text}".TrimEnd())), now);

    public static Message Summary(string since, IReadOnlyDictionary<(string Kind, string Status), long> counts, IReadOnlyList<Problem> open, int backups, long? free, DateTimeOffset now)
    {
        List<string> lines = [$"Seit {since}:"];
        foreach (var (kind, name) in new[] { ("backup", "Backups"), ("probe", "Probe-Restores"), ("restore", "Restores") })
        {
            var (ok, failed) = (counts.GetValueOrDefault((kind, "ok")), counts.GetValueOrDefault((kind, "failed")));
            if (ok + failed > 0 || kind == "backup") lines.Add($"{name}: {ok} gelungen, {failed} fehlgeschlagen");
        }
        lines.Add($"Im Backup-Ordner: {backups} {(backups == 1 ? "Backup" : "Backups")}{(free is { } f ? $", {(f / 1e9).ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',')} GB frei" : "")}");
        if (open.Count > 0) lines.Add("\nNoch offen:\n\n" + Problems(open, false, now).Text);
        return new("summary", open.Count == 0 ? "Zusammenfassung: alles in Ordnung" : $"Zusammenfassung: {open.Count} {(open.Count == 1 ? "Problem" : "Probleme")} offen", string.Join('\n', lines), now);
    }

    private static string On(IReadOnlyList<Problem> all) => all.Select(p => p.Server).Distinct().Count() == 1 ? $" auf {all[0].Server}" : "";

    private static string Count(IReadOnlyList<string> whats) =>
        whats.Count == 1 ? $"1 {whats[0]}" : whats.Distinct().Count() == 1 ? $"{whats.Count} {whats[0]}s" : $"{whats.Count} Läufe";

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Distinct().Order());
}
