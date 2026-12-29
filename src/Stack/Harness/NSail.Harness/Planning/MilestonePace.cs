// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Dates;
using NSail.Harness.Board;
using NSail.Harness.Jobs;

namespace NSail.Harness.Planning;

// The order new work is taken in while versions' milestones are open: the stories of the milestone
// furthest from arriving at its date go first (WorkerPlanner.Ordered). A milestone is as far behind as the
// share of its time that went by is over the share of its stories that landed (MilestoneProgress), so a big
// one weighs no more than a small one; between two as far behind, the one with more stories left a day.
// One past its date with stories left goes before every other, the furthest past first; one with no date
// after the dated ones; and a story no such milestone places after them all, however near done its epic is.
// The days are counted as the standup counts them (StandupJob.Due).
// A milestone counts while it is open and reads as a version not yet published, with the stories
// ReleaseIssues places in it: never a release issue or a suite's red, and of an issue with stories of
// its own, those stories.
public sealed class MilestonePace
{
    readonly Dictionary<int, int> _rank = [];

    // The order in one line, for the plan's notes; null where fewer than two milestones have stories left.
    public string? Note { get; }

    public MilestonePace(IReadOnlyList<Issue> issues, ReleaseIssues released, Func<Issue, bool> red, DateTimeOffset now, TimeZoneInfo zone)
    {
        var published = released.Unfiled().Where(u => u.Published).Select(u => u.Milestone.Number).ToHashSet();
        var placed = issues.Where(i => !red(i)).Select(i => (Issue: i, In: released.PlacedIn(i)))
            .Where(p => p.In is { Open: true } m && released.VersionOf(m) is not null && !published.Contains(m.Number) && !(released.ReleaseOf(p.Issue) is { } release && released.Published.Contains(release.Number)))
            .ToLookup(p => p.In!.Number);
        // The board's own list says when a milestone was opened and how many issues wear it; the one a story wears may not.
        var order = placed
            .Select(g => (Milestone: released.Milestones.FirstOrDefault(m => m.Number == g.Key) ?? g.First().In!, Stories: g.Select(p => p.Issue)))
            .Select(m => (m.Milestone, Progress: MilestoneProgress.Of(m.Milestone, issues, m.Stories), StandupJob.Due(m.Milestone.Due, now, zone).Days))
            .Where(m => m.Progress.Landed < m.Progress.Stories)
            .Select(m => (m.Milestone, m.Progress, m.Days, Spent: m.Progress.Spent(now, zone)))
            .OrderBy(m => m.Days is null ? 2 : m.Days < 0 ? 0 : 1)
            .ThenBy(m => m.Days < 0 ? m.Days : 0)
            .ThenByDescending(m => (m.Spent ?? 0) - m.Progress.Done)
            .ThenByDescending(m => m.Days >= 0 ? (double)(m.Progress.Stories - m.Progress.Landed) / (m.Days.Value + 1) : 0)
            .ThenBy(m => m.Days ?? 0)
            .ThenBy(m => m.Milestone.Number)
            .ToList();
        for (var at = 0; at < order.Count; at++)
        {
            foreach (var p in placed[order[at].Milestone.Number]) _rank[p.Issue.Number] = at;
        }
        if (order.Count > 1) Note = "milestones, the furthest behind first: " + string.Join(", ", order.Select(m => $"{m.Milestone.Title} ({Time(m.Days, m.Spent)}, {m.Progress.Landed} of {m.Progress.Stories} landed)"));
    }

    // The zone the fleet's schedules are read in, for today's date: the standup's, which counts the same
    // days, else the first worker's by name that has a schedule, else UTC. Enabled on this machine or not:
    // every harness orders alike.
    public static TimeZoneInfo ZoneOf(HarnessOptions options)
    {
        var scheduled = options.Workers.Where(w => w.Value.When.Schedule is not null).OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => w.Value).ToList();
        var by = scheduled.FirstOrDefault(w => string.Equals(w.Type, "Standup", StringComparison.OrdinalIgnoreCase)) ?? scheduled.FirstOrDefault();
        return Zones.Find(by?.When.Schedule?.TimeZone ?? "UTC");
    }

    // Where the story's milestone stands in the order, the first at zero; past every milestone with none.
    public int Rank(Issue story)
    {
        return _rank.GetValueOrDefault(story.Number, int.MaxValue);
    }

    static string Time(int? days, int? spent)
    {
        return days switch
        {
            null => "no date",
            < 0 => string.Create(CultureInfo.InvariantCulture, $"{-days} {(days == -1 ? "day" : "days")} late"),
            _ when spent is { } share => string.Create(CultureInfo.InvariantCulture, $"{share}% of its time"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{days + 1} {(days == 0 ? "day" : "days")} left"),
        };
    }
}
