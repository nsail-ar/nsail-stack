// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// Where the fix of a suite's red stands, for the plan that sends its release job and for the job itself.
// Fix: the red's landing on the default branch (StoryLanding), or the commit there whose pin holds every
// part its analysis filed in another repository, newer than the red's newest failure: a product's reds
// share one story, and an older landing fixed an earlier one, or did not fix this one. Waits: the fix is
// another repository's and the default branch's pin does not hold it yet, so nothing is done here for it.
// Astray: with no fix and no pin to wait for, the red's newest PR merged since that failure into another
// branch than the default one: with no PR of the red open, no merge of it is coming there, which the job
// says (ReleaseJob.Astray).
// The red of a product another repository releases (WorkerOptions.Repository, `home`) is fixed there, and
// its landing is that repository's merge.
public sealed record RedLanding(Merge? Fix, bool Waits, PrRef? Astray = null)
{
    public static async Task<RedLanding> Of(RepositorySet repos, IBoard board, Markers markers, int story, IReadOnlyList<StoryComment> comments, DateTimeOffset lit, string login, CancellationToken ct = default, IRepository? home = null)
    {
        if (home is not null && !repos.IsDefault(home.Name))
        {
            return await home.MergeOf(story, ct) is { } there && there.At > lit ? new(there, false) : new(null, false, await Off(home, story, lit, ct));
        }
        if (await StoryLanding.Of(repos, board, markers, story, ct) is { } own && own.At > lit) return new(own, false);
        var parts = comments.Where(c => c.At >= lit && markers.Says(c, Markers.Elsewhere, login))
            .SelectMany(c => Markers.ElsewherePartsOf(c.Body)).Where(p => p != story).Distinct().ToList();
        if (parts.Count == 0) return await repos.AwaitsPin(story, ct) ? new(null, true) : new(null, false, await Off(repos.Default, story, lit, ct));
        Merge? newest = null;
        foreach (var part in parts)
        {
            if (await repos.LandingOf(part, ct) is not { } landed) return new(null, true);
            if (newest is null || landed.At > newest.At) newest = landed;
        }
        return new(newest, false);
    }

    static async Task<PrRef?> Off(IRepository repository, int story, DateTimeOffset lit, CancellationToken ct)
    {
        return (await repository.PrsOf(story, "merged", ct)).Where(pr => pr.MergedAt > lit && !pr.OntoDefault(repository.DefaultBranch)).MaxBy(pr => pr.MergedAt);
    }
}
