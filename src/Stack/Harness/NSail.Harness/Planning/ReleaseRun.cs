// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;

namespace NSail.Harness.Planning;

// A build a release published before its version (`vX.Y.Z-rc.N`, a preview's `-preview.{issue}`): its tag, its commit
// and when the issue said it. Shipped: the stories its ship moved or stamped, null until the ship said its word.
public sealed record ReleaseBuild(string Tag, string Sha, DateTimeOffset At)
{
    public IReadOnlyList<int>? Shipped { get; init; }
    public DateTimeOffset? ShippedAt { get; init; }
}

// Where a release stands between its first build and its version, read from the crew's words on its issue and from
// nothing else: a harness that starts now reads what the one that died wrote.
public sealed record ReleaseRun
{
    public static readonly ReleaseRun None = new();

    // The builds, in the order the issue said them.
    public IReadOnlyList<ReleaseBuild> Builds { get; init; } = [];

    public ReleaseBuild? Last => Builds.Count == 0 ? null : Builds[^1];

    // The newest build, where it is one of something else than the issue asks for now (For).
    public ReleaseBuild? Other { get; init; }

    // The ring as last said up, since the last one said gone.
    public (string Url, string Tag, DateTimeOffset At)? Ring { get; init; }

    // When the ring was first asked for, since the last one said gone: its age is counted from here.
    public DateTimeOffset? Since { get; init; }

    // The ask for the ring that has not been answered done, failed nor held: the build and when it was said.
    public (string Tag, DateTimeOffset At)? Asked { get; init; }

    // The build whose ring failed once, and when that was said: the next failure at it is a hand's.
    public (string Tag, DateTimeOffset At)? Failed { get; init; }

    // When the ring was said to be on its way out to be made anew, until it is asked for again.
    public DateTimeOffset? Anew { get; init; }

    // When a build or its ring last moved, by the issue's words: how long a ring is not up is counted from here.
    public DateTimeOffset? Moved { get; init; }

    // The issue said what the ring waits for, since it was last up.
    public bool Waits { get; init; }

    // A hand was asked for the ring and nothing was asked of it since.
    public bool Held { get; init; }

    // The ring was said gone after the last build: what that build brought was walked there.
    public bool Left { get; init; }

    public bool Published { get; init; }

    // Whether the issue says that a build of it was published for its walk, or that one was pressed.
    public static bool Walked(IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        return comments.Any(c => markers.Wrote(c, login) && Markers.ReleaseBuiltOf(c.Body) is not null) || ReleaseDispatch.Last(comments, markers, login) is { Version: { } version } && ReleaseVersion.PreRelease($"v{version}");
    }

    public static ReleaseRun Read(IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        var run = None;
        foreach (var c in comments.Where(c => markers.Wrote(c, login)).OrderBy(c => c.At))
        {
            var before = run;
            if (Markers.ReleaseBuiltOf(c.Body) is { } built && run.Builds.All(b => b.Tag != built.Tag))
            {
                run = run with { Builds = [.. run.Builds, new ReleaseBuild(built.Tag, built.Sha, c.At)], Left = false };
            }
            else if (Markers.BuildShippedOf(c.Body) is { } shipped)
            {
                run = run with { Builds = [.. run.Builds.Select(b => b.Tag == shipped.Tag && b.Shipped is null ? b with { Shipped = shipped.Stories, ShippedAt = c.At } : b)] };
                continue;
            }
            else if (markers.Says(c, Markers.RingWaits, login))
            {
                run = run with { Waits = true };
                continue;
            }
            else if (Markers.RingAskedOf(c.Body) is { } asked)
            {
                run = run with { Asked = (asked, c.At), Since = run.Since ?? c.At, Failed = run.Held ? null : run.Failed, Anew = null, Held = false, Left = false };
            }
            // The walker's user and password go to this address: another login's word of it is not taken, not even the fleet's.
            else if (Markers.ReleaseRingOf(c.Body) is { } up && string.Equals(c.Author, login, StringComparison.OrdinalIgnoreCase))
            {
                run = run with { Ring = (up.Url, up.Tag, c.At), Since = run.Since ?? c.At, Asked = null, Failed = null, Anew = null, Waits = false, Held = false, Left = false };
            }
            else if (Markers.RingFailedOf(c.Body) is { } failed)
            {
                run = run with { Failed = (failed, c.At), Asked = null, Anew = null, Held = false };
            }
            else if (markers.Says(c, Markers.RingAnew, login)) run = run with { Ring = null, Asked = null, Failed = null, Anew = c.At, Held = false, Left = false };
            else if (markers.Says(c, Markers.RingHeld, login))
            {
                // One a person took down is said gone and a hand's in one comment.
                run = markers.Says(c, Markers.RingGone, login) ? run with { Ring = null, Since = null, Asked = null, Failed = null, Held = true } : run with { Asked = null, Held = true };
            }
            else if (markers.Says(c, Markers.RingGone, login)) run = run with { Ring = null, Since = null, Asked = null, Failed = null, Held = false, Left = true };
            else if (markers.Says(c, Markers.ReleasePublished, login)) run = run with { Published = true };
            if (!ReferenceEquals(run, before)) run = run with { Moved = c.At };
        }
        return run;
    }

    // The run of what the issue asks for: the builds of the version its milestone names, a preview's with none. A build
    // of anything else — the milestone was changed since — is none of this release's: nothing is walked nor published by
    // it. Once the version is out the run is that version's, whatever the issue wears since.
    public ReleaseRun For(int release, Milestone? worn, string product, HarnessOptions options)
    {
        if (Published || Builds.Count == 0) return this;
        var prefix = ReleaseJob.TagPrefixOf(options, product);
        var mine = worn is null ? null : ReleaseVersion.Titled(prefix, worn.Title) is { } version ? $"{ReleaseVersion.TagOf(prefix, version)}-rc." : "";
        IReadOnlyList<ReleaseBuild> builds = [.. Builds.Where(b => mine is null ? b.Tag.EndsWith(ReleaseVersion.Preview(release), StringComparison.Ordinal) : mine.Length > 0 && b.Tag.StartsWith(mine, StringComparison.Ordinal))];
        return this with { Builds = builds, Other = builds.Contains(Builds[^1]) ? null : Builds[^1] };
    }

    // The run of each open release issue whose product's releases have rings.
    public static async Task<IReadOnlyDictionary<int, ReleaseRun>> All(IBoard board, HarnessOptions options, Markers markers, Func<CancellationToken, Task<string>> login, IReadOnlyList<Issue> issues, CancellationToken ct)
    {
        var runs = new Dictionary<int, ReleaseRun>();
        foreach (var (i, product) in Ringed(issues, options)) runs[i.Number] = Read(await board.Comments(i.Number, ct), markers, await login(ct)).For(i.Number, i.Milestone, product, options);
        return runs;
    }

    // Each open release issue of a product whose releases have rings, with that product.
    public static IEnumerable<(Issue Release, string Product)> Ringed(IReadOnlyList<Issue> issues, HarnessOptions options)
    {
        if (!options.WalksReleases) return [];
        var products = ReleaseIssues.Products(options);
        return issues.Where(i => ReleaseIssues.Is(i, options.Board.ReleaseLabel)).Select(i => (i, Product: ReleaseIssues.ProductOf(i.Labels, products))).Where(r => r.Product is { } product && options.RingOf(product) is not null).Select(r => (r.i, r.Product!));
    }
}
