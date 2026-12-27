// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Workers;

namespace NSail.Harness.Planning;

// The release andon. A product whose cut failed has an open red story (the one the Release worker
// files when its suite is red); until that story ships, the release's work (the red story's
// analysis, build and PR work, a red main's, main's gate and the product's own cut) takes the first
// turn. It holds no merge: the red is fixed on the release branch the cut failed on (DevJob builds a
// red story there, its PR's base is that branch), the cut is made from it, and the fix goes back to
// the default branch by the merge-back PR (MergeBack), so the line never waits on a release. A
// rehearsal's red (Labels.Rehearsal) lights it the same way and is fixed on main, where nothing was
// cut. A hand lifts it by closing the story or moving it to Released; a cut's red lifts too when its
// product published a release after the fix merged (ShippedFixes), a rehearsal's when the fix's run
// on main's head closes it. A release of another repository (WorkerOptions.Repository) lights
// none: its red is no concern of the default branch's line.
public static class ReleaseAndon
{
    // The tier above `bug`: the most urgent turn there is.
    public const string Tier = "andon";

    // How long an andon stands before the harness, with no fix merged on the release branch, reverts
    // the culprit and cuts: one test of one story holds every story the cut carries. It waits past them
    // for an open PR of the red's own that is not red (SnapshotReader.AwaitedOf);
    // a fix merged since the plan was read is cut as one (ReleaseJob.MergedFix).
    public static readonly TimeSpan Cap = TimeSpan.FromHours(2);

    // A story out of these has shipped (or is past it): its red no longer holds the line.
    static readonly string[] Shipped = [Stages.Released, Stages.Qa, Stages.Closed];

    // The products lit now, one per product a Release worker names (here or on another machine of
    // the fleet) that has an open red story that has not shipped. Lit: when each red story's newest red
    // was reported (BoardSnapshot.RedsLit), which its two hours run from. Awaited: the PR of its own each
    // waits for past them (BoardSnapshot.RedsAwaited).
    public static IReadOnlyList<Andon> Read(IReadOnlyList<Issue> issues, IReadOnlySet<int> shipped, IReadOnlyList<Worker> workers, PlannerOptions options, IReadOnlyDictionary<int, DateTimeOffset>? lit = null,
        IReadOnlyDictionary<int, string>? awaited = null)
    {
        var andons = new List<Andon>();
        foreach (var product in workers.Where(w => w.Kind == WorkKind.Release && w.Options.Product is not null && w.Options.Repository is null).Select(w => w.Options.Product!)
            .Concat(options.ReleaseProducts).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var title = options.SuiteRedTitleOf(product);
            if (issues.Where(i => i.Title == title && !Shipped.Contains(i.Stage) && !shipped.Contains(i.Number)).OrderBy(i => i.Number).FirstOrDefault() is { } story)
            {
                andons.Add(Of(product, story, lit is not null && lit.TryGetValue(story.Number, out var at) ? at : null, awaited?.GetValueOrDefault(story.Number)));
            }
        }
        return andons;
    }

    // The stories whose work is the release's: each lit product's red story and a red main's, which
    // may be what keeps the product's suite red.
    public static IReadOnlySet<int> Stories(IReadOnlyList<Issue> issues, IReadOnlyList<Andon> lit, PlannerOptions options)
    {
        var stories = lit.Select(a => a.Story).ToHashSet();
        foreach (var i in issues.Where(i => i.Title.StartsWith(options.MainRedPrefix, StringComparison.Ordinal))) stories.Add(i.Number);
        return stories;
    }

    // Whether work on its own (a cut, a walk, main's gate) belongs to the release: main's gate always
    // (it judges the fix's merge); a cut or a walk only of a lit product; anything else never.
    public static bool Owns(WorkItem item, IReadOnlyList<Andon> lit)
    {
        return item.Kind switch
        {
            WorkKind.Main => true,
            WorkKind.Release or WorkKind.Ship => lit.Any(a => string.Equals(a.Product, item.Product, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    // The product's andon, its wait read off where its red story stands: a hold label first, then its
    // stage. Its cap counts down from its newest red (lit) while no fix is merged; unread, it says none.
    internal static Andon Of(string product, Issue story, DateTimeOffset? lit = null, string? awaited = null)
    {
        var andon = new Andon(product, story.Number, story.CreatedAt, "", story.Title, Stage: story.Stage,
            RevertsAt: lit is { } at && story.Stage != Stages.Merged ? at + Cap : null, AwaitsPr: story.Stage != Stages.Merged ? awaited : null);
        foreach (var hold in new[] { Labels.Ruling, Labels.Hand, Labels.Blocked, Labels.Stalled, Labels.Unwalkable })
        {
            if (story.Has(hold)) return andon with { Waits = $"a hand: #{story.Number} wears `{hold}`", Wait = Andon.Hand, Hold = hold };
        }
        if (story.Has(Labels.Halving)) return andon with { Waits = $"the cut: it halves the commits it carries for #{story.Number}'s culprit", Wait = Andon.Cut };
        return story.Stage switch
        {
            Stages.Merged => andon with { Waits = $"the cut: the fix of #{story.Number} merged", Wait = Andon.Cut },
            Stages.InProgress or Stages.Review => andon with { Waits = $"the fix of #{story.Number}: its PR, then its merge", Wait = Andon.Fix },
            Stages.Ready => andon with { Waits = $"a builder for the fix of #{story.Number}", Wait = Andon.Builder },
            _ => andon with { Waits = $"the analysis of #{story.Number} ({story.Stage})", Wait = Andon.Analysis },
        };
    }
}
