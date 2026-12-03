// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Workers;

namespace NSail.Harness.Planning;

// The release andon. A product whose cut failed has an open red story (the one the Release worker
// files when its suite is red); until that story ships, the release holds the merges to the default
// branch: a clean read is approved and waits, so the branch a broken release is fixed on moves only
// by its fix (the red story's own merge and a red main's; a green Stack pin's PR also passes, since a
// Stack fix reaches the product only by a pin and holding it would lock the andon on its own fix). The line itself runs on, and the
// release's work (the red story's analysis, build and PR work, a red main's, main's gate and the
// product's own cut) takes the first turn. A hand lifts it by closing the story or moving it to
// Released, or its product published a release after the fix merged (ShippedFixes). A release of
// another repository (WorkerOptions.Repository) lights none: its red holds nothing of the default
// branch, which takes its work only through a pin's PR.
public static class ReleaseAndon
{
    // The tier above `bug`: the most urgent turn there is.
    public const string Tier = "andon";

    // A story out of these has shipped (or is past it): its red no longer holds the line.
    static readonly string[] Shipped = [Stages.Released, Stages.Qa, Stages.Closed];

    // The products lit now, one per product a Release worker names (here or on another machine of
    // the fleet) that has an open red story that has not shipped.
    public static IReadOnlyList<Andon> Read(IReadOnlyList<Issue> issues, IReadOnlySet<int> shipped, IReadOnlyList<Worker> workers, PlannerOptions options)
    {
        var lit = new List<Andon>();
        foreach (var product in workers.Where(w => w.Kind == WorkKind.Release && w.Options.Product is not null && w.Options.Repository is null).Select(w => w.Options.Product!)
            .Concat(options.ReleaseProducts).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var title = options.SuiteRedTitleOf(product);
            if (issues.Where(i => i.Title == title && !Shipped.Contains(i.Stage) && !shipped.Contains(i.Number)).OrderBy(i => i.Number).FirstOrDefault() is { } story)
            {
                lit.Add(new Andon(product, story.Number, story.CreatedAt, WaitsFor(story)));
            }
        }
        return lit;
    }

    // The product whose red release holds this story's merge, read off the board as it stands now
    // (a read takes long enough for an andon to light or lift under it); null when nothing holds it:
    // no release is red, or the story is the release's own. A fix its product already published
    // holds a little longer than the planner says, until the walk moves its story.
    public static async Task<string?> HoldsMerge(IBoard board, HarnessOptions options, int? story, CancellationToken ct = default)
    {
        var texts = options.Texts;
        var slot = texts.SuiteRedTitle.IndexOf("{product}", StringComparison.Ordinal);
        var red = await board.OpenTitled(slot < 0 ? texts.SuiteRedTitle : texts.SuiteRedTitle[..slot], ct);
        if (red.Count == 0) return null;
        if (story is { } own && (red.Any(r => r.Number == own) || texts.IsRed((await board.Story(own, ct)).Title))) return null;
        var products = options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Product is not null && w.Repository is null)
            .Select(w => w.Product!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var r in red.OrderBy(r => r.Number))
        {
            if (products.FirstOrDefault(p => r.Title == HarnessTexts.Fill(texts.SuiteRedTitle, ("product", p))) is not { } product) continue;
            var stage = await board.StageOf(r.Number, ct);
            if (!Shipped.Contains(stage)) return product;
        }
        return null;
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

    // What the release waits for, read off where its red story stands.
    internal static string WaitsFor(Issue story)
    {
        foreach (var hold in new[] { Labels.Ruling, Labels.Hand, Labels.Blocked, Labels.Stalled, Labels.Unwalkable })
        {
            if (story.Has(hold)) return $"a hand: #{story.Number} wears `{hold}`";
        }
        return story.Stage switch
        {
            Stages.Merged => $"the cut: the fix of #{story.Number} merged",
            Stages.InProgress => $"the fix of #{story.Number}: its PR, then its merge",
            Stages.Ready => $"a builder for the fix of #{story.Number}",
            _ => $"the analysis of #{story.Number} ({story.Stage})",
        };
    }
}
