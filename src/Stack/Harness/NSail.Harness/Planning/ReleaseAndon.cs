// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Workers;

namespace NSail.Harness.Planning;

// The release andon. A product whose cut failed has an open red story (the one the Release worker
// files when its suite is red); until that story ships, the release's work (the product's own release
// job, which takes the red from its analysis to its cut, a red main's work and main's gate) takes the
// first turn. It holds no merge: the fix lands on main and the release job carries it to the branch the
// cut failed on (ReleaseJob.Mend), so the line never waits on a release. A hand lifts it by closing the
// story or moving it to Released; it lifts too when the product published a release after the fix merged
// (ShippedFixes), or when the fix's green on main closes a red no branch holds. A release of another repository (WorkerOptions.Repository) lights
// none: its red is no concern of the default branch's line.
public static class ReleaseAndon
{
    // The tier above `bug`: the most urgent turn there is.
    public const string Tier = "andon";

    // How long an andon stands before the release job, with no fix on main, reverts the culprit there: one
    // test of one story holds every story the cut carries. A PR of the red's own that is open and not red
    // is proved first (SnapshotReader.AwaitedOf).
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
        if (story.Has(Labels.Halving)) return andon with { Waits = $"the release job: it halves the commits of the tree that went red for #{story.Number}'s culprit", Wait = Andon.Cut };
        return story.Stage switch
        {
            Stages.Merged => andon with { Waits = $"the cut: the fix of #{story.Number} merged", Wait = Andon.Cut },
            Stages.InProgress or Stages.Review => andon with { Waits = $"the fix of #{story.Number}: its PR, then its merge", Wait = Andon.Fix },
            Stages.Ready => andon with { Waits = $"a builder for the fix of #{story.Number}", Wait = Andon.Builder },
            _ => andon with { Waits = $"the analysis of #{story.Number} ({story.Stage})", Wait = Andon.Analysis },
        };
    }
}
