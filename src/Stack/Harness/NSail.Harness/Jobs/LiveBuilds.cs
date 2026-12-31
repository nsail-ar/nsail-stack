// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// Which build each product's test tenant runs, read once per pass for every walk the plan holds, and
// which of those walks wait for a build: a walk is started only on a build that holds its story on every
// product it names (QaJob.Behind), and not again on the builds a walker already found it not live on.
// A story of a release that has a ring is read at the ring (ReleaseRing), a tenant like any other here.
// A pass reads the tenants side by side, each within TenantBuild's own limit; one that does not answer
// holds its product's walks alone.
public sealed class LiveBuilds(JobContext ctx, JobHistory history, HttpMessageHandler? tenants = null)
{
    // The sign-in's variables, resolved at most once in this span: a `${vars:…}` is a call to the code host.
    static readonly TimeSpan VariablesAge = TimeSpan.FromHours(1);

    readonly Dictionary<int, (DateTimeOffset? Touched, DateTimeOffset? Cut, string? Merge, IReadOnlyList<string> Lines)> _landings = [];
    readonly Dictionary<string, (DateTimeOffset At, IReadOnlyDictionary<string, string> Values)> _variables = [];
    readonly Dictionary<int, (DateTimeOffset? Touched, string? Milestone, ReleaseRing? Ring)> _rings = [];
    Answers _answers = new("");

    // What git answered of the products' tags. A tag holds what it holds for good, so an answer stands until
    // one of them is cut or moved: each costs a walk of the history, and a late tenant asks it every pass.
    sealed record Answers(string Tags)
    {
        public Dictionary<(string Merge, string Tag), string> Live { get; } = [];
        public Dictionary<(string Merge, string Prefix, bool Ring), string?> First { get; } = [];
    }

    // What the tenants are asked through, by the pass and by the walk it starts; null, the network.
    internal HttpMessageHandler? Handler => tenants;

    // How many answers were read from git's history rather than remembered.
    internal int HistoryReads { get; private set; }

    // The walks that wait (by story), the plan's notes that say why, and per product the build they wait for.
    // Said: those of Held that a build some tenant answered holds back, not a tenant's silence.
    public sealed record Read(IReadOnlySet<int> Held, IReadOnlySet<int> Said, IReadOnlyList<string> Notes, IReadOnlyList<AwaitedBuild> Awaited)
    {
        public static readonly Read None = new(new HashSet<int>(), new HashSet<int>(), [], []);
    }

    // The stories the plan would walk, each with the Test worker that walks it, and the newest cut's time;
    // releases are the code host's newest published ones, read by the pass, and issues the board's release
    // issues as it read them, where some product's releases are walked before their version.
    public async Task<Read> Of(IReadOnlyList<(Issue Story, string Worker)> walks, IReadOnlyList<Release> releases, DateTimeOffset? lastCut, DateTimeOffset now, CancellationToken ct, ReleaseIssues? issues = null)
    {
        if (walks.Count == 0 || ctx.Options.Products.Count == 0) return Read.None;
        if (issues is not null) walks = [.. walks.Select(w => (w.Story with { Labels = ReleaseRing.LabelsOf(issues, w.Story, ctx.Options) }, w.Worker))];
        var stories = walks.Select(w => w.Story).ToList();
        foreach (var gone in _landings.Keys.Except(stories.Select(s => s.Number)).ToList()) _landings.Remove(gone);
        var products = ctx.Options.Products.Values.ToList();
        string dir;
        try
        {
            dir = await ctx.Workspace.Tags();
            await ReleaseJob.Sight(ctx.Repos, dir);
            await Remember(dir, products);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new Read(stories.Select(s => s.Number).ToHashSet(), new HashSet<int>(), [$"{stories.Count} walk(s) wait: the mirror's tags could not be read ({e.Message})"], []);
        }
        // Every product at its tenant, then each ring some story is walked on.
        var targets = products.Select(p => new WalkTarget(p, null)).ToList();
        var ringed = new Dictionary<(int Story, ProductOptions Product), WalkTarget>();
        foreach (var story in stories)
        {
            foreach (var p in products)
            {
                if (issues is null || ReleaseRing.WalkedOn(issues, story, p, ctx.Options) is not { } release || await RingOf(release, p, ct) is not { } ring) continue;
                if (targets.FirstOrDefault(t => t.Product == p && t.Ring == ring) is not { } there) targets.Add(there = new WalkTarget(p, ring));
                ringed[(story.Number, p)] = there;
            }
        }
        // A product is asked with the sign-in of a worker that walks it: another's may not carry it.
        var envs = new List<IReadOnlyDictionary<string, string>>();
        foreach (var t in targets) envs.Add(await Variables(walks.OrderByDescending(w => !Names(w.Story, t.Product) ? 0 : TargetOf(w.Story, t.Product) == t ? 2 : 1).First().Worker, now, ct));
        var reads = await Task.WhenAll(targets.Select((t, i) => Tag(dir, t, envs[i], tenants, ct)));
        var runs = targets.Select((t, i) => (Target: t, reads[i].Tag, reads[i].Why)).ToList();

        var held = new HashSet<int>();
        var said = new HashSet<int>();
        var notes = new List<string>();
        var waiting = targets.ToDictionary(t => t, _ => new List<string?>());
        foreach (var story in stories)
        {
            if (QaJob.ProductOf(story.Labels, ctx.Options.Products) is null) continue;
            var (merge, lines) = await MergeOf(story, lastCut, ct);
            var answers = new List<(ProductOptions Product, string Answer)>();
            foreach (var p in products.Where(p => Names(story, p)))
            {
                answers.Add((p, await Live(dir, merge, RunBy(TargetOf(story, p)), lines)));
            }
            var builds = Builds(ctx.Options, p => RunBy(TargetOf(story, p)));
            var lacking = answers.Where(a => QaJob.Behind([a], a.Product, story.Labels) is not null).Select(a => a.Product).ToList();
            if (lacking.Count > 0)
            {
                held.Add(story.Number);
                if (lacking.Any(p => RunBy(TargetOf(story, p)) is not null)) said.Add(story.Number);
                foreach (var t in lacking.Select(p => TargetOf(story, p))) waiting[t].Add(merge is null ? null : await First(dir, merge, t.Product.Live.Tag, t.Ring is not null));
            }
            else if (QaJob.StoodNotLive(history.Jobs(), story.Number, builds))
            {
                held.Add(story.Number);
                said.Add(story.Number);
                notes.Add($"#{story.Number}: a walker found it not live on these builds ({builds}) — no walk until one changes");
            }
        }

        var awaited = new List<AwaitedBuild>();
        foreach (var (t, needs) in waiting.Where(w => w.Value.Count > 0))
        {
            var run = runs.First(r => r.Target == t);
            var known = needs.OfType<string>().Distinct().ToList();
            var newest = known.Count == 0 ? null : (await Sorted(dir, known))[^1];
            var published = (await Task.WhenAll(known.Select(t => Published(dir, t, releases)))).OfType<DateTimeOffset>().ToList();
            var item = new AwaitedBuild(t.Product.Name, Host(t.At.Tenant), run.Tag, run.Tag is null ? run.Why ?? "it answered none" : null, newest,
                published.Count == 0 ? null : published.Min(), needs.Count, needs.Count(n => n is null));
            awaited.Add(item);
            notes.Add(Line(item, now));
        }
        return new Read(held, said, notes, awaited);

        WalkTarget TargetOf(Issue story, ProductOptions p)
        {
            return ringed.GetValueOrDefault((story.Number, p)) ?? targets.First(t => t.Product == p && t.Ring is null);
        }

        string? RunBy(WalkTarget target)
        {
            return runs.First(r => r.Target == target).Tag;
        }
    }

    // The ring a release issue names, asked again only once something touched the issue or its milestone was renamed.
    async Task<ReleaseRing?> RingOf(Issue release, ProductOptions product, CancellationToken ct)
    {
        if (release.TouchedAt is not null && _rings.TryGetValue(release.Number, out var known) && known.Touched == release.TouchedAt && known.Milestone == release.Milestone?.Title) return known.Ring;
        var ring = await ReleaseRing.Read(ctx, release, product, ct);
        _rings[release.Number] = (release.TouchedAt, release.Milestone?.Title, ring);
        return ring;
    }

    // The builds the products' tenants run, as a walk's outcome records them and a pass compares them.
    internal static string Builds(HarnessOptions o, Func<ProductOptions, string?> tag)
    {
        return string.Join(' ', o.Products.Values.Select(p => tag(p) ?? Unsaid));
    }

    // In Builds, a tenant that said none.
    internal const string Unsaid = "-";

    bool Names(Issue story, ProductOptions p)
    {
        return Names(story.Labels, p, ctx.Options);
    }

    // Whether a story's walk is made on the product: the one the board names, or another it wears the label of.
    internal static bool Names(IReadOnlySet<string> labels, ProductOptions p, HarnessOptions options)
    {
        return p == QaJob.ProductOf(labels, options.Products) || p.Labels.Any(labels.Contains);
    }

    // The answers of the pass before stand while the products' tags are the same.
    async Task Remember(string dir, IEnumerable<ProductOptions> products)
    {
        var tags = await Shell.GitOut(dir, ["for-each-ref", "--format=%(objectname) %(refname)", .. products.Select(p => $"refs/tags/{p.Live.Tag}*")]);
        if (tags != _answers.Tags) _answers = new Answers(tags);
    }

    async Task<string> Live(string dir, string? merge, string? tag, IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (await Live(dir, line, tag) == "yes") return "yes";
        }
        return await Live(dir, merge, tag);
    }

    // A ref git does not know yet ("unknown") is asked again.
    async Task<string> Live(string dir, string? merge, string? tag)
    {
        if (merge is null || tag is null) return "unknown";
        if (_answers.Live.TryGetValue((merge, tag), out var known)) return known;
        HistoryReads++;
        var answer = await LiveIn(dir, merge, tag);
        if (answer != "unknown") _answers.Live[(merge, tag)] = answer;
        return answer;
    }

    async Task<string?> First(string dir, string merge, string prefix, bool ring)
    {
        if (_answers.First.TryGetValue((merge, prefix, ring), out var known)) return known;
        HistoryReads++;
        return _answers.First[(merge, prefix, ring)] = await FirstHolding(dir, merge, prefix, ring);
    }

    // A product's line: how many walks wait, the tenant, what it runs and what they need; since when, past a day.
    internal static string Line(AwaitedBuild b, DateTimeOffset now)
    {
        var count = b.Stories == 1 ? "1 story waits" : $"{b.Stories} stories wait";
        var runs = b.Runs is { } tag ? $"runs `{tag}`" : $"says no build ({b.Why})";
        var need = b.Needs is null ? "no release holds them yet"
            : b.Unreleased > 0 ? $"they need `{b.Needs}` ({b.Unreleased} in no release yet)"
            : $"they need `{b.Needs}`";
        var since = b.IsLate(now) ? $" — not taken since {b.Since!.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC" : "";
        return $"{b.Product}: {count}, `{b.Tenant}` {runs}, {need}{since}";
    }

    static string Host(string tenant)
    {
        return Uri.TryCreate(tenant, UriKind.Absolute, out var u) ? u.Host : tenant;
    }

    // Where a story's work reached the default branch, and its merges into a line's branch, asked again only
    // once the story or the newest cut moved.
    async Task<(string? Merge, IReadOnlyList<string> Lines)> MergeOf(Issue story, DateTimeOffset? lastCut, CancellationToken ct)
    {
        if (_landings.TryGetValue(story.Number, out var known) && known.Touched == story.TouchedAt && known.Cut == lastCut) return (known.Merge, known.Lines);
        var merge = (await ctx.LandingOf(story.Number, ct))?.Sha;
        var lines = await ctx.Repos.OnLines(story.Number, ctx.Names, ct);
        _landings[story.Number] = (story.TouchedAt, lastCut, merge, lines);
        return (merge, lines);
    }

    async Task<IReadOnlyDictionary<string, string>> Variables(string worker, DateTimeOffset now, CancellationToken ct)
    {
        if (_variables.TryGetValue(worker, out var v) && now - v.At < VariablesAge) return v.Values;
        var step = ctx.StepOf(new WorkItem(WorkKind.Qa, null, null, "qa", "live", Worker: worker));
        var values = await ctx.Variables(step, ct);
        _variables[worker] = (now, values);
        return values;
    }

    // The tag naming the build a tenant runs: the one its header names (what it serves), else, a
    // product declared tag-only, the newest of its prefix, or the build its ring was given; with none, why the
    // tenant said none.
    internal static async Task<(string? Tag, string? Why)> Tag(string dir, WalkTarget target, IReadOnlyDictionary<string, string> env, HttpMessageHandler? handler, CancellationToken ct)
    {
        var p = target.At;
        if (p.Live.TagOnly)
        {
            if (target.Ring is { } ring) return (ring.Tag, null);
            var tags = await Shell.Run("git", ["tag", "-l", $"{p.Live.Tag}*", "--sort=-v:refname"], dir, ct: ct);
            return (Versions(tags.Output).FirstOrDefault(), null);
        }
        var (build, why) = await TenantBuild.Read(p, env, handler, ct);
        return build is null ? (null, why) : QaJob.BuildRef(build, p.Live.Tag) is { } tag ? (tag, null) : (null, $"it serves a local build ({build})");
    }

    // "yes" when the story's last merge is inside the tag, or carried into it by a cherry-pick naming it (a cut
    // from a release branch); "no" when neither; "unknown" when either is missing (no merge the default branch
    // holds: a pinned repository's merge waits for its pin). A story fixed on a line's branch is live in a build
    // that holds its merge there (`lines`) too: the line's patch holds that one, and not its carry to the default branch.
    internal static async Task<string> LiveIn(string dir, string? merge, string? tag, IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (await LiveIn(dir, line, tag) == "yes") return "yes";
        }
        return await LiveIn(dir, merge, tag);
    }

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
    // release branch's cut that carries a cherry-pick naming it. Null: none yet. `ring`: a pre-release counts too,
    // since a release's ring takes its builds.
    internal static async Task<string?> FirstHolding(string dir, string merge, string prefix, bool ring = false)
    {
        var found = new List<string>();
        var picks = await Shell.Run("git", ["log", "--all", "--format=%H", "-F", $"--grep=cherry picked from commit {merge}"], dir, stdoutOnly: true);
        var commits = picks.ExitCode == 0 ? picks.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        foreach (var commit in commits.Prepend(merge))
        {
            var tags = await Shell.Run("git", ["tag", "-l", $"{prefix}*", "--contains", commit, "--sort=v:refname"], dir, stdoutOnly: true);
            if (tags.ExitCode == 0 && Versions(tags.Output, ring).FirstOrDefault() is { } first) found.Add(first);
        }
        return found.Count == 0 ? null : (await Sorted(dir, found))[0];
    }

    // The tags git listed that name a version: a pre-release's is none a test tenant takes.
    static IEnumerable<string> Versions(string listed, bool preReleases = false)
    {
        return listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => preReleases || !ReleaseVersion.PreRelease(t));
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
