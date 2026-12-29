// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;

namespace NSail.Harness.Planning;

// How a version's milestone is doing: the share of its stories that landed against the share of its time
// that went by, from the day it was opened to the end of the day it is due. The order new work is taken in
// (MilestonePace) and the standup's mail read the same one.
public sealed record MilestoneProgress(int Landed, int Stories, DateTimeOffset? Since, DateTimeOffset? Due)
{
    // The stories closed, counted by the board, and the open ones the milestone places: an epic by the
    // stories under it, never itself. `issues`: every open issue; `placed`: the ones ReleaseIssues places there.
    public static MilestoneProgress Of(Milestone milestone, IReadOnlyList<Issue> issues, IEnumerable<Issue> placed)
    {
        var closed = Math.Max(0, milestone.Issues - issues.Count(i => i.Milestone?.Number == milestone.Number));
        var open = placed.Where(i => i.SubIssues == 0).ToList();
        return new MilestoneProgress(closed + open.Count(i => Stages.Landed.Contains(i.Stage)), closed + open.Count, milestone.Since, milestone.Due);
    }

    // In whole points, so two milestones that run alike tie instead of trading places every pass.
    public int Done => Stories == 0 ? 0 : Landed * 100 / Stories;

    // Null with no date, or where the board does not say when it was opened. The due day is the date as the
    // board keeps it, and it ends in `zone` (StandupJob.Due reads the same day).
    public int? Spent(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (Due is not { } due || Since is not { } since) return null;
        var night = DateOnly.FromDateTime(due.UtcDateTime).AddDays(1).ToDateTime(TimeOnly.MinValue);
        var end = new DateTimeOffset(night, zone.GetUtcOffset(night));
        if (now >= end) return 100;
        return now <= since ? 0 : (int)(100 * (now - since) / (end - since));
    }
}
