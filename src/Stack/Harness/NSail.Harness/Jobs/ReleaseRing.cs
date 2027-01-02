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
        if (product.Ring is not { Mode: RingMode.Own } || story.Has(Labels.WalkOnTest) || !LiveBuilds.Names(LabelsOf(issues, story, options), product, options)) return null;
        return issues.ReleaseOf(story) is { } release && product.Labels.Any(release.Has) ? release : null;
    }

    // The labels a story is walked by. One that names no product, or several, is walked for the product of the version that
    // places it — its release issue's, else the one its milestone names —, which is where its work is published; any other
    // by what it wears.
    public static IReadOnlySet<string> LabelsOf(ReleaseIssues issues, Issue story, HarnessOptions options)
    {
        var products = ReleaseIssues.Products(options);
        if (ReleaseIssues.ProductOf(story.Labels, products) is not null) return story.Labels;
        var release = issues.ReleaseOf(story);
        var product = release is null ? issues.VersionOf(issues.PlacedIn(story))?.Product : ReleaseIssues.ProductOf(release.Labels, products);
        if (product is null || !products.TryGetValue(product, out var own)) return story.Labels;
        return story.Labels.Except(products.Values.SelectMany(l => l)).Concat(release is null ? own : own.Where(release.Has)).ToHashSet();
    }

    // The ring as this harness's own login last said it on the issue, at an address its product allows (RingOptions.Allows); null with none, one
    // said gone since, or one that runs another build than the newest of what the issue asks for: it is being taken to
    // that one, or removed, and no walk starts there.
    public static async Task<ReleaseRing?> Read(JobContext ctx, Issue release, ProductOptions product, CancellationToken ct)
    {
        var name = ReleaseIssues.ProductOf(release.Labels, ReleaseIssues.Products(ctx.Options));
        if (name is null || product.Ring is not { } allowed) return null;
        var run = ReleaseRun.Read(await ctx.Board.Comments(release.Number, ct), ctx.Markers, await ctx.Repo.Login(ct)).For(release.Number, release.Milestone, name, ctx.Options);
        return run.Address is { } ring && ring.Tag == run.Last?.Tag && allowed.Allows(ring.Url) ? new ReleaseRing(release.Number, ring.Url, ring.Tag) : null;
    }

    // The labels a story is walked by (LabelsOf), and the ring it is walked on for each product that has one for it, off
    // the board as it stands. `labels`: the ones it wears.
    public static async Task<(IReadOnlySet<string> Labels, IReadOnlyDictionary<ProductOptions, ReleaseRing> Rings)> Of(JobContext ctx, int story, IReadOnlySet<string> labels, CancellationToken ct)
    {
        var rings = new Dictionary<ProductOptions, ReleaseRing>();
        if (await ReleaseIssues.Around(ctx.Board, ctx.Repo, ctx.Options, story, ct) is not var (issues, issue)) return (labels, rings);
        foreach (var p in ctx.Options.Products.Values)
        {
            if (WalkedOn(issues, issue, p, ctx.Options) is { } release && await Read(ctx, release, p, ct) is { } ring) rings[p] = ring;
        }
        return (LabelsOf(issues, issue, ctx.Options), rings);
    }
}

// Where one product is walked: its test tenant, or a release's ring.
internal sealed record WalkTarget(ProductOptions Product, ReleaseRing? Ring)
{
    // The product as it is asked and walked there.
    public ProductOptions At { get; } = Ring is null ? Product : Product.At(Ring.Url);
}
