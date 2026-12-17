using System.Globalization;
using System.Runtime.CompilerServices;
using Shijian.App.Models;

namespace Shijian.App.Services;

/// <summary>Direct port of src/lib/fuzzy.ts so ranking matches the Electron build.</summary>
internal static class Ranker
{
    // Creating this comparer per comparison allocated on every keystroke.
    private static readonly StringComparer TitleComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), true);

    private sealed record Lowered(string Title, string Subtitle, string[] Keywords);

    // Lower-casing is the bulk of the work; each command keeps its copy across queries.
    private static readonly ConditionalWeakTable<LauncherCommand, Lowered> LowerCase = new();

    private static Lowered Lower(LauncherCommand command) => LowerCase.GetValue(
        command,
        item => new Lowered(
            item.Title.ToLowerInvariant(),
            item.Subtitle.ToLowerInvariant(),
            item.Keywords.Select(keyword => keyword.ToLowerInvariant()).ToArray()));

    public static IReadOnlyList<LauncherCommand> Rank(
        IReadOnlyList<LauncherCommand> commands, string query, int limit = int.MaxValue)
    {
        var needle = query.Trim().ToLowerInvariant();
        var terms = needle.Contains(' ') ? needle.Split(' ', StringSplitOptions.RemoveEmptyEntries) : null;

        var scored = new List<(LauncherCommand Command, double Score)>(commands.Count);

        foreach (var command in commands)
        {
            if (needle.Length == 0)
            {
                scored.Add((command, 1));
                continue;
            }

            var score = ScoreCommand(command, needle, terms);

            if (score > 0) scored.Add((command, score));
        }

        return scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Command.Title, TitleComparer)
            .Take(limit)
            .Select(item => item.Command)
            .ToArray();
    }

    private static double ScoreCommand(LauncherCommand command, string needle, string[]? terms)
    {
        var lower = Lower(command);
        var titleWeight = command.IsApp ? 1.8 : 1.2;
        var subtitleWeight = command.IsApp ? 0.2 : 0.1;
        if (terms is null) return ScoreTerm(needle);

        double total = 0;
        foreach (var term in terms)
        {
            var score = ScoreTerm(term);
            if (score <= 0) return 0;
            total += score;
        }
        return Math.Max(ScoreTerm(needle), total / terms.Length);

        double ScoreTerm(string term) =>
            ScoreText(lower.Title, term) * titleWeight +
            ScoreText(lower.Subtitle, term, false) * subtitleWeight +
            ScoreKeywords(lower.Keywords, term);
    }

    private static double ScoreText(string haystack, string needle, bool allowLoose = true)
    {
        if (needle.Length == 0) return 1;

        if (haystack == needle) return 100;
        if (haystack.StartsWith(needle, StringComparison.Ordinal)) return 80;
        if (haystack.Contains(needle, StringComparison.Ordinal)) return 55;
        if (!allowLoose) return 0;

        double score = 0;
        var lastIndex = -1;

        foreach (var character in needle)
        {
            var index = haystack.IndexOf(character, lastIndex + 1);
            if (index == -1) return 0;
            score += index == lastIndex + 1 ? 8 : 3;
            lastIndex = index;
        }

        return score;
    }

    private static double ScoreKeywords(string[] keywords, string query)
    {
        var best = 0d;
        foreach (var keyword in keywords)
        {
            var score = ScoreText(keyword, query, false);
            if (score > best) best = score;
        }

        return best;
    }
}
