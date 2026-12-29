// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Dates;
using NSail.Harness.Board;
using NSail.Harness.Jobs;

namespace NSail.Harness.Planning;

// The order new work is taken in while versions' milestones are open: the stories of the milestone
// furthest from arriving at its date go first (WorkerPlanner.Ordered). The pace a milestone needs is its
// stories not yet landed over the days left to its date, today and the due day both counted; the day is
// the board's and today the schedules' zone's, as the standup counts them (StandupJob.Due). One past its
// date with stories left goes before every other, the furthest past first; one with no date after the dated
// ones; and a story no such milestone places after them all, however near done its epic is.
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
        var order = placed
            .Select(g => (Milestone: g.First().In!, Left: g.Count(p => p.Issue.SubIssues == 0 && !Stages.Landed.Contains(p.Issue.Stage))))
            .Where(m => m.Left > 0)
            .Select(m => (m.Milestone, m.Left, StandupJob.Due(m.Milestone.Due, now, zone).Days))
            .OrderBy(m => m.Days is null ? 2 : m.Days < 0 ? 0 : 1)
            .ThenBy(m => m.Days < 0 ? m.Days : 0)
            .ThenByDescending(m => m.Days >= 0 ? (double)m.Left / (m.Days.Value + 1) : 0)
            .ThenBy(m => m.Days ?? 0)
            .ThenBy(m => m.Milestone.Number)
            .ToList();
        for (var at = 0; at < order.Count; at++)
        {
            foreach (var p in placed[order[at].Milestone.Number]) _rank[p.Issue.Number] = at;
        }
        if (order.Count > 1) Note = "milestones by the pace they need: " + string.Join(", ", order.Select(m => $"{m.Milestone.Title} ({m.Left} left, {Days(m.Days)})"));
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

    static string Days(int? left)
    {
        return left switch
        {
            null => "no date",
            < 0 => string.Create(CultureInfo.InvariantCulture, $"{-left} {(left == -1 ? "day" : "days")} late"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{left + 1} {(left == 0 ? "day" : "days")}"),
        };
    }
}
