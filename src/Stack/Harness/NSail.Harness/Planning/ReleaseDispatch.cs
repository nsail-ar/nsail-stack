// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// The press of a workflow a release issue last said (Markers.ReleaseDispatched) and has not published
// from: the commit, the version asked of the workflow (none where the workflow numbers the cut), the
// release the product stood at, when it was said, whether the issue said since that nothing came of it
// (Markers.ReleaseOverdue), and the release it came out as, once the code host shows one.
public sealed record ReleaseDispatch(string Sha, string? Version, string? Before, DateTimeOffset At, bool Said = false, string? Tag = null)
{
    // The milestone the issue wore when it said the press (Markers.ReleaseMilestone); none for a preview.
    public int? Milestone { get; init; }

    // Null for an issue that pressed nothing, or published since — its version, or the build it pressed for.
    public static ReleaseDispatch? Last(IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        ReleaseDispatch? last = null;
        foreach (var c in comments.Where(c => markers.Wrote(c, login)))
        {
            if (Markers.ReleaseDispatchedOf(c.Body) is { } pressed) last = new ReleaseDispatch(pressed.Sha, pressed.Version, pressed.Before, c.At) { Milestone = Markers.ReleaseMilestoneOf(c.Body) };
            else if (markers.Says(c, Markers.ReleasePublished, login) || Markers.ReleaseBuiltOf(c.Body) is not null) last = null;
            else if (last is not null && markers.Says(c, Markers.ReleaseOverdue(last.Sha), login)) last = last with { Said = true };
        }
        return last;
    }

    // The releases that may be what the press brought out: the one tagged as the version asked for; with
    // none asked, each release of the product since the press, oldest first — its own is the first whose
    // tag holds the commit.
    public IEnumerable<string> Candidates(string prefix, IEnumerable<Release> releases)
    {
        var start = $"{prefix}v";
        return Version is not null
            ? releases.Where(r => r.Tag == start + Version).Select(r => r.Tag).Take(1)
            : releases.Where(r => r.Tag.StartsWith(start, StringComparison.Ordinal) && r.PublishedAt >= At).OrderBy(r => r.PublishedAt).Select(r => r.Tag);
    }
}
