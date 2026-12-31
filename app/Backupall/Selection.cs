using System.Text.RegularExpressions;

namespace Backupall;

/// <param name="State">rule, manual, excluded, paused or none.</param>
public sealed record Assignment(string State, long? ScheduleId, long? RuleId)
{
    public bool Active => State is "rule" or "manual";
}

/// <summary>Decides which schedule secures a database: what was chosen by hand first, then the first rule that matches.</summary>
public static class Selection
{
    public static Assignment Resolve(string database, IEnumerable<Rule> rules, Choice? choice)
    {
        if (choice?.Mode == "exclude") return new("excluded", null, null);
        if (choice is { Mode: "include", ScheduleId: { } own }) return new(choice.Paused ? "paused" : "manual", own, null);
        var rule = rules.OrderBy(r => r.Position).FirstOrDefault(r => Matches(r.Pattern, database));
        if (rule is null) return new("none", null, null);
        return new(rule.Paused || choice?.Paused == true ? "paused" : "rule", rule.ScheduleId, rule.Id);
    }

    /// <summary><c>*</c> stands for any text, <c>?</c> for one character. Everything else is meant as written.</summary>
    public static bool Matches(string pattern, string database) =>
        Regex.IsMatch(database, "\\A" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "\\z",
            RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
}
