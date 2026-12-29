// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// The ring of a release, a clone of its product's test environment, as its issue names it
// (Markers.ReleaseRing): where the release's stories are walked while it is open. The pass that plans a walk
// (LiveBuilds) and the job that makes it (QaJob) ask here, so both read the same tenant.
internal sealed record ReleaseRing(int Release, string Url, string Tag)
{
    // The release issue whose ring this story is walked on for the product, once it names one; null where the
    // story is walked on the product's test tenant.
    public static Issue? WalkedOn(ReleaseIssues issues, Issue story, ProductOptions product, HarnessOptions options)
    {
        if (product.Ring is not { Mode: RingMode.Own } || story.Has(Labels.WalkOnTest) || !LiveBuilds.Names(story.Labels, product, options)) return null;
        return issues.ReleaseOf(story) is { } release && product.Labels.Any(release.Has) ? release : null;
    }

    // The ring the issue's newest word names; null with none, one said gone since, or one that runs a build before the
    // newest: it is being taken to that one, and no walk starts there until it runs it.
    public static async Task<ReleaseRing?> Read(JobContext ctx, int release, CancellationToken ct)
    {
        return ReleaseRun.Read(await ctx.Board.Comments(release, ct), ctx.Markers, await ctx.Repo.Login(ct)) is { Ring: { } ring } run && (run.Last is null || run.Last.Tag == ring.Tag) ? new ReleaseRing(release, ring.Url, ring.Tag) : null;
    }

    // The ring a story is walked on for each product that has one for it, off the board as it stands.
    public static async Task<IReadOnlyDictionary<ProductOptions, ReleaseRing>> Of(JobContext ctx, int story, CancellationToken ct)
    {
        var rings = new Dictionary<ProductOptions, ReleaseRing>();
        if (!ctx.Options.HasRings || await ReleaseIssues.Around(ctx.Board, ctx.Repo, ctx.Options, story, ct) is not var (issues, issue)) return rings;
        foreach (var p in ctx.Options.Products.Values)
        {
            if (WalkedOn(issues, issue, p, ctx.Options) is { } release && await Read(ctx, release.Number, ct) is { } ring) rings[p] = ring;
        }
        return rings;
    }
}

// Where one product is walked: its test tenant, or a release's ring.
internal sealed record WalkTarget(ProductOptions Product, ReleaseRing? Ring)
{
    // The product as it is asked and walked there.
    public ProductOptions At { get; } = Ring is null ? Product : Product.At(Ring.Url);
}
