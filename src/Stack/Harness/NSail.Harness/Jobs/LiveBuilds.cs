// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// Which build each product's test tenant runs, read once per pass for every walk the plan holds, and
// which of those walks wait for a build: a walk is started only on a build that holds its story on every
// product it names (QaJob.Behind), and not again on the builds a walker already found it not live on.
// A pass reads the tenants side by side, each within TenantBuild's own limit; one that does not answer
// holds its product's walks alone.
public sealed class LiveBuilds(JobContext ctx, JobHistory history, HttpMessageHandler? tenants = null)
{
    // How long a tenant may lack a published build before the status page says so.
    public static readonly TimeSpan Late = TimeSpan.FromDays(1);

    // The sign-in's variables, resolved at most once in this span: a `${vars:…}` is a call to the code host.
    static readonly TimeSpan VariablesAge = TimeSpan.FromHours(1);

    readonly ConcurrentDictionary<int, (DateTimeOffset? Touched, DateTimeOffset? Cut, string? Merge)> _landings = new();
    (DateTimeOffset At, IReadOnlyDictionary<string, string> Values)? _variables;

    // The walks that wait (by story), the plan's notes that say why, and per product the build they wait for.
    public sealed record Read(IReadOnlySet<int> Held, IReadOnlyList<string> Notes, IReadOnlyList<AwaitedBuild> Awaited)
    {
        public static readonly Read None = new(new HashSet<int>(), [], []);
    }

    // The stories the plan would walk, with the Test worker whose step walks them and the newest cut's time;
    // releases are the code host's newest published ones, read by the pass.
    public async Task<Read> Of(IReadOnlyList<Issue> stories, string worker, IReadOnlyList<Release> releases, DateTimeOffset? lastCut, DateTimeOffset now, CancellationToken ct)
    {
        if (stories.Count == 0 || ctx.Options.Products.Count == 0) return Read.None;
        var products = ctx.Options.Products.Values.ToList();
        string dir;
        try
        {
            dir = await ctx.Workspace.Tags();
        }
        catch (Exception e) when (e is SharedStepException or WorkspaceFault or InvalidOperationException or IOException)
        {
            return new Read(stories.Select(s => s.Number).ToHashSet(), [$"{stories.Count} walk(s) wait: the mirror's tags could not be read ({e.Message})"], []);
        }
        var env = await Variables(worker, now, ct);
        var reads = await Task.WhenAll(products.Select(p => Tag(dir, p, env, tenants, ct)));
        var runs = products.Select((p, i) => (Product: p, reads[i].Tag, reads[i].Why)).ToList();
        var builds = string.Join(' ', runs.Select(r => r.Tag ?? "-"));

        var held = new HashSet<int>();
        var notes = new List<string>();
        var waiting = products.ToDictionary(p => p, _ => new List<string?>());
        foreach (var story in stories)
        {
            if (QaJob.ProductOf(story.Labels, ctx.Options.Products) is not { } product) continue;
            var merge = await MergeOf(story, lastCut, ct);
            var answers = new List<(ProductOptions Product, string Answer)>();
            foreach (var r in runs.Where(r => r.Product == product || r.Product.Labels.Any(story.Labels.Contains)))
            {
                answers.Add((r.Product, await LiveIn(dir, merge, r.Tag)));
            }
            var lacking = answers.Where(a => QaJob.Behind([a], a.Product, story.Labels) is not null).Select(a => a.Product).ToList();
            if (lacking.Count > 0)
            {
                held.Add(story.Number);
                foreach (var p in lacking) waiting[p].Add(merge is null ? null : await FirstHolding(dir, merge, p.Live.Tag));
            }
            else if (QaJob.StoodNotLive(history.Jobs(), story.Number, builds))
            {
                held.Add(story.Number);
                notes.Add($"#{story.Number}: a walker found it not live on these builds ({builds}) — no walk until one changes");
            }
        }

        var awaited = new List<AwaitedBuild>();
        foreach (var (p, needs) in waiting.Where(w => w.Value.Count > 0))
        {
            var run = runs.First(r => r.Product == p);
            var known = needs.OfType<string>().Distinct().ToList();
            var newest = known.Count == 0 ? null : (await Sorted(dir, known))[^1];
            var published = (await Task.WhenAll(known.Select(t => Published(dir, t, releases)))).OfType<DateTimeOffset>().ToList();
            var item = new AwaitedBuild(p.Name, Host(p.Tenant), run.Tag, run.Tag is null ? run.Why ?? "it answered none" : null, newest,
                published.Count == 0 ? null : published.Min(), needs.Count, needs.Count(n => n is null));
            awaited.Add(item);
            notes.Add(Line(item, now));
        }
        return new Read(held, notes, awaited);
    }

    // A product's line: how many walks wait, the tenant, what it runs and what they need; since when, past a day.
    internal static string Line(AwaitedBuild b, DateTimeOffset now)
    {
        var count = b.Stories == 1 ? "1 story waits" : $"{b.Stories} stories wait";
        var runs = b.Runs is { } tag ? $"runs `{tag}`" : $"says no build ({b.Why})";
        var need = b.Needs is null ? "no release holds them yet"
            : b.Unreleased > 0 ? $"they need `{b.Needs}` ({b.Unreleased} in no release yet)"
            : $"they need `{b.Needs}`";
        var since = b.Since is { } at && now - at > Late ? $" — not taken since {at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC" : "";
        return $"{b.Product}: {count}, `{b.Tenant}` {runs}, {need}{since}";
    }

    static string Host(string tenant)
    {
        return Uri.TryCreate(tenant, UriKind.Absolute, out var u) ? u.Host : tenant;
    }

    // Where a story's work reached the default branch, asked again only once the story or the newest cut moved.
    async Task<string?> MergeOf(Issue story, DateTimeOffset? lastCut, CancellationToken ct)
    {
        if (_landings.TryGetValue(story.Number, out var known) && known.Touched == story.TouchedAt && known.Cut == lastCut) return known.Merge;
        var merge = (await ctx.LandingOf(story.Number, ct))?.Sha;
        _landings[story.Number] = (story.TouchedAt, lastCut, merge);
        return merge;
    }

    async Task<IReadOnlyDictionary<string, string>> Variables(string worker, DateTimeOffset now, CancellationToken ct)
    {
        if (_variables is { } v && now - v.At < VariablesAge) return v.Values;
        var step = ctx.StepOf(new WorkItem(WorkKind.Qa, null, null, "qa", "live", Worker: worker));
        var values = await ctx.Variables(step, ct);
        _variables = (now, values);
        return values;
    }

    // The tag naming the build a tenant runs: the one its header names (what it serves), else, a
    // product declared tag-only, the newest of its prefix; with none, why the tenant said none.
    internal static async Task<(string? Tag, string? Why)> Tag(string dir, ProductOptions p, IReadOnlyDictionary<string, string> env, HttpMessageHandler? handler, CancellationToken ct)
    {
        if (p.Live.TagOnly)
        {
            var tags = await Shell.Run("git", ["tag", "-l", $"{p.Live.Tag}*", "--sort=-v:refname"], dir, ct: ct);
            return (tags.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(), null);
        }
        var (build, why) = await TenantBuild.Read(p, env, handler, ct);
        return build is null ? (null, why) : QaJob.BuildRef(build, p.Live.Tag) is { } tag ? (tag, null) : (null, $"it serves a local build ({build})");
    }

    // "yes" when the story's last merge is inside the tag, or carried into it by a cherry-pick naming it (a cut
    // from a release branch); "no" when neither; "unknown" when either is missing (no merge the default branch
    // holds: a pinned repository's merge waits for its pin).
    internal static async Task<string> LiveIn(string dir, string? merge, string? tag)
    {
        if (merge is null || tag is null) return "unknown";
        var r = await Shell.Run("git", ["merge-base", "--is-ancestor", merge, $"{tag}^{{commit}}"], dir);
        return r.ExitCode switch { 0 => "yes", 1 => await PickedIn(dir, merge, tag), _ => "unknown" };
    }

    // Only the build's commits past the merge are read: the history it shares with main cannot hold the pick.
    static async Task<string> PickedIn(string dir, string merge, string tag)
    {
        var picks = await Shell.Run("git", ["log", "-1", "--format=%H", "-F", $"--grep=cherry picked from commit {merge}", $"{merge}..{tag}^{{commit}}"], dir, stdoutOnly: true);
        return picks.ExitCode != 0 ? "unknown" : picks.Output.Trim().Length > 0 ? "yes" : "no";
    }

    // The product's first release that holds the merge, by version: one whose history holds it, or a
    // release branch's cut that carries a cherry-pick naming it. Null: none yet.
    internal static async Task<string?> FirstHolding(string dir, string merge, string prefix)
    {
        var found = new List<string>();
        var picks = await Shell.Run("git", ["log", "--all", "--format=%H", "-F", $"--grep=cherry picked from commit {merge}"], dir, stdoutOnly: true);
        var commits = picks.ExitCode == 0 ? picks.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        foreach (var commit in commits.Prepend(merge))
        {
            var tags = await Shell.Run("git", ["tag", "-l", $"{prefix}*", "--contains", commit, "--sort=v:refname"], dir, stdoutOnly: true);
            if (tags.ExitCode == 0 && tags.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() is { } first) found.Add(first);
        }
        return found.Count == 0 ? null : (await Sorted(dir, found))[0];
    }

    // Tags by version, oldest first.
    static async Task<IReadOnlyList<string>> Sorted(string dir, IReadOnlyList<string> tags)
    {
        if (tags.Count == 1) return tags;
        var r = await Shell.Run("git", ["tag", "-l", "--sort=v:refname", .. tags], dir, stdoutOnly: true);
        var sorted = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return r.ExitCode == 0 && sorted.Length > 0 ? sorted : tags;
    }

    // When a release was published: the code host's word, else, a release older than its page, its tag's date.
    static async Task<DateTimeOffset?> Published(string dir, string tag, IReadOnlyList<Release> releases)
    {
        if (releases.FirstOrDefault(r => r.Tag == tag) is { } release) return release.PublishedAt;
        var r = await Shell.Run("git", ["for-each-ref", "--format=%(creatordate:iso-strict)", $"refs/tags/{tag}"], dir, stdoutOnly: true);
        return r.ExitCode == 0 && DateTimeOffset.TryParse(r.Output.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at) ? at : null;
    }
}
