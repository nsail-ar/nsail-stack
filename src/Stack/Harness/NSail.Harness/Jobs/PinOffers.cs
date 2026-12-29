// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// When the PR that moves the default repository's pin (PinOptions.Branch) is opened, and what it ends. A release
// of the pinned repository offers it (Open) and closes the older open ones in its favour, but leaves one that is
// under a verdict (Stands): its whole run under way — its lock, LockOf, held — or its head green, or its red
// tests gone to a story, whose work is on the pin's branch from then on. That release opens nothing. One that
// only waits for its window is superseded.
// A pass then offers what those releases did not (Keep): the pinned repository's newest version, when no pin PR
// is open or each open one is held on a story nobody is building (Built); and, over any open one, the version
// that carries a failed release's fix it lacks. A pass offers a version once: one that ever had a PR, whatever
// became of it, is not offered again, so a red closed on its build, or one a person closed, stays closed. A PR
// open onto the branch of a pin that is gone would land where nothing lands from: the pass moves it onto the
// newest open pin's. What was merged into a superseded pin's branch beyond its own pin commit goes with the pin
// that supersedes it, whose branch starts there; a pin whose merged work the new one does not carry stays open.
public static class PinOffers
{
    // The fleet-wide lock a pin PR's whole run holds (HarnessLoop.CutOf).
    internal static string LockOf(int pr)
    {
        return $"pin-{pr.ToString(CultureInfo.InvariantCulture)}";
    }

    // What an offer came to, in the words its caller logs. Failed: the pin could not be read off its file.
    public sealed record Offer(int? Pr, string Said, bool Failed = false);

    // Why a release leaves an older open pin PR alone, null when it supersedes it. A pin a story was sent to is
    // left whatever its head says since: whether it gives way is the pass's to say, which reads the story.
    internal static async Task<string?> Stands(JobContext ctx, OpenPr pr, CancellationToken ct)
    {
        if (ctx.Locks is { } locks && (await locks.Named(ct)).ContainsKey(LockOf(pr.Number))) return "is under test";
        var said = ctx.Markers.Bodies(await ctx.Repo.Thread(pr.Number, ct), await ctx.Repo.Login(ct)).ToList();
        if (Markers.PinHeldSince(said) is not null) return "was held on its red tests, a story's to settle";
        return PinBumps.Standing(ctx.Options, Markers.GateAt(said, pr.Sha), said, pr.Sha) == CiState.Green ? "stands green" : null;
    }

    // The PR that moves the pin to this version of the pinned repository, naming the story it came from when
    // there is one (the story PinBumps sends a red pin's adaptation from, and a failed release's fix by which it
    // goes at once). Nothing is opened where the pin stands at or past the version, a PR at or past it is open,
    // an older one stays (`stays` says why, null when it gives way), or — `once` — the version ever had a PR.
    // An older one whose branch holds more than its pin commit — a story's PR merged there — hands that on: the
    // new branch is cut at its head, the newest such one's, and the pin's commit goes on top. One whose merged
    // work is not carried — another's branch was chosen, or its own moved while this was sent — is not closed,
    // and is told.
    internal static async Task<Offer> Open(RepositorySet repos, IRepository pinned, string version, int? story, Func<OpenPr, Task<string?>> stays, HarnessTexts texts, string key, CancellationToken ct,
        bool once = false)
    {
        var home = repos.Default;
        var options = repos.OptionsOf(pinned);
        if (options.Pin is not { Branch: { } head } pin) return new Offer(null, $"{pinned.Name} moves no pin by a PR");
        if (await home.FileAt(pin.File, home.DefaultBranch, ct) is not { } text) return new Offer(null, $"the pin's file {pin.File} is not on {home.DefaultBranch}", Failed: true);
        if (Regex.Match(text, pin.Pattern) is not { Success: true } m) return new Offer(null, $"{pin.File} holds no pin matching {pin.Pattern}", Failed: true);
        var at = m.Groups[1].Value;
        if (PinBumps.AtOrPast(at, version)) return new Offer(null, $"the pin stands at {at}: no PR for {version}");
        var open = (await home.OpenPrs(ct)).Select(p => (Pr: p, Bump: repos.BumpOf(p.Head))).Where(p => p.Bump is { } b && b.Repository == pinned.Name).Select(p => (p.Pr, p.Bump!.Value.Version)).ToList();
        if (open.FirstOrDefault(p => PinBumps.AtOrPast(p.Version, version)) is { Pr: { } newer } ahead)
        {
            return new Offer(null, $"pin PR #{newer.Number} (to {ahead.Version}) is open: no PR for {version}");
        }
        foreach (var (older, its) in open)
        {
            if (await stays(older) is { } why) return new Offer(null, $"pin PR #{older.Number} (to {its}) {why}: no PR for {version}");
        }
        var branch = head.Replace("{version}", version, StringComparison.Ordinal);
        if (once)
        {
            if ((await home.PrsFrom(branch, ct)) is { Count: > 0 } earlier) return new Offer(null, $"{version} had its PR already (#{earlier[0]}): it is not offered again");
            // Commit refuses a branch that is there: one left with no PR would be refused on every pass.
            if ((await home.Branches(branch, ct)).Contains(branch)) return new Offer(null, $"the branch {branch} is there with no PR: {version} is not offered", Failed: true);
        }
        var reference = pin.Ref.Replace("{version}", version, StringComparison.Ordinal);
        var olders = new List<(OpenPr Pr, string Version, PullRequest Read)>();
        foreach (var (older, its) in open) olders.Add((older, its, await home.Pr(older.Number, ct)));
        var worked = olders.Where(o => o.Read.Commits > 1).OrderByDescending(o => Version.TryParse(o.Version, out var v) ? v : new Version()).Select(o => (PullRequest?)o.Read).FirstOrDefault();
        var basis = worked is null ? (Text: text, At: m) : await PinAt(worked.HeadSha);
        if (basis is not { } on) return new Offer(null, $"{pin.File} on {worked!.HeadRef} (#{worked.Number}) holds no pin matching {pin.Pattern}: its merged work is not carried, no PR for {version}", Failed: true);
        var moved = on.Text[..on.At.Groups[1].Index] + version + on.Text[(on.At.Groups[1].Index + on.At.Groups[1].Length)..];
        await home.Commit(branch, pin.File, moved, $"{options.BranchPrefix}: {reference}", ct, worked?.HeadSha);
        var body = HarnessTexts.Fill(texts.PinPr, ("repo", pinned.Name), ("ref", reference), ("from", at), ("version", version));
        if (worked is not null) body += " " + HarnessTexts.Fill(texts.PinCarries, ("branch", worked.HeadRef), ("pr", worked.Number));
        if (story is { } s) body += "\n\n" + HarnessTexts.Fill(texts.PinStory, ("story", $"{key}#{s}"));
        var pr = await home.CreatePr(branch, $"{options.BranchPrefix}: {reference}", $"{body}\n\n{texts.Signature}", ct);
        var kept = new List<int>();
        foreach (var (older, _, read) in olders)
        {
            // A merge into its branch since the read, or work another's branch was chosen over, is not in the new pin.
            if ((await home.Pr(older.Number, ct)).HeadSha != read.HeadSha || read.Commits > 1 && read.Number != worked!.Number)
            {
                kept.Add(older.Number);
                await home.Comment(older.Number, $"{HarnessTexts.Fill(texts.PinKept, ("ref", reference), ("pr", pr.ToString(CultureInfo.InvariantCulture)))} {texts.Signature}");
                continue;
            }
            await home.ClosePr(older.Number, $"{HarnessTexts.Fill(texts.PinSuperseded, ("ref", reference), ("pr", pr.ToString(CultureInfo.InvariantCulture)))} {texts.Signature}", ct);
        }
        return new Offer(pr, $"opened PR #{pr}: the pin from {at} to {version}"
            + (worked is null ? "" : $", on what was merged into {worked.HeadRef} (#{worked.Number})")
            + (kept.Count == 0 ? "" : $"; {string.Join(", ", kept.Select(k => $"#{k}"))} stays open, its merged work not carried"));

        async Task<(string Text, Match At)?> PinAt(string sha)
        {
            return await home.FileAt(pin.File, sha, ct) is { } there && Regex.Match(there, pin.Pattern) is { Success: true } found ? (there, found) : null;
        }
    }

    // Once a pass, by whichever harness of the fleet gets there first (Lock). `open`: the pin PRs the pass read.
    // `orphans`: the open PRs onto the branch of a pin PR that is gone. `issues`: the board's stories. `lit`: the
    // stories of a failed release. `asked`: what this harness already asked or sent while the open pin PRs stood
    // as they stand, so a pass where nothing changed sends nothing: with no pin PR open the newest version is
    // asked for once, and again only after one was open. While each open one is held on a story nobody is
    // building it is asked for on every pass, a newer release being what that pin waits for; while a held one's
    // story is being built, nothing is asked. A fix is asked after on every pass only from its merge to its
    // release. A read the code host refuses is tried on the next pass; a PR it refuses to move is not sent again.
    public static async Task Keep(RepositorySet repos, IStoryLock locks, LockHolder holder, IReadOnlyList<PinBump> open, IReadOnlyList<(int Pr, string Repository)> orphans, IReadOnlyList<Issue> issues,
        IReadOnlySet<int> lit, HashSet<string> asked, HarnessTexts texts, string key, ILogger log, CancellationToken ct)
    {
        foreach (var pinned in repos.All.Where(r => !repos.IsDefault(r.Name) && repos.OptionsOf(r).Pin is { Branch: not null }).ToList())
        {
            var pin = repos.OptionsOf(pinned).Pin!;
            var mine = open.Where(b => b.Repository == pinned.Name).ToList();
            var versions = mine.Select(b => b.Version).ToList();
            var standing = $"{pinned.Name}\n{string.Join(' ', mine.Select(b => $"{b.Number}@{b.Sha}{(b.Held is null ? "" : Built(b, issues) ? "+" : "!")}"))}\n";
            asked.RemoveWhere(k => k.StartsWith($"{pinned.Name}\n", StringComparison.Ordinal) && !k.StartsWith(standing, StringComparison.Ordinal));
            try
            {
                if (mine.MaxBy(b => Version.TryParse(b.Version, out var v) ? v : new Version()) is { } newestOpen)
                {
                    var onto = pin.Branch!.Replace("{version}", newestOpen.Version, StringComparison.Ordinal);
                    foreach (var orphan in orphans.Where(o => o.Repository == pinned.Name && !asked.Contains($"{standing}onto {o.Pr}")).ToList())
                    {
                        if (!await Under(() =>
                            {
                                asked.Add($"{standing}onto {orphan.Pr}");
                                return repos.Default.Retarget(orphan.Pr, onto, ct);
                            })) continue;
                        log.LogInformation("{Repo}: PR #{Pr} merged into the branch of a pin that is gone — moved onto {Branch}", pinned.Name, orphan.Pr, onto);
                    }
                }
                if (mine.All(b => b.Held is not null && !Built(b, issues)))
                {
                    if (mine.Count == 0 && asked.Contains(standing)) continue;
                    var newest = await Newest(pinned, pin, ct);
                    if (newest is not null && !mine.Any(b => PinBumps.AtOrPast(b.Version, newest)) && !asked.Contains(standing + newest))
                    {
                        if (!await Offered(pinned, newest, await Carried(repos, pinned, pin, lit, newest, ct), mine)) continue;
                        asked.Add(standing + newest);
                    }
                    asked.Add(standing);
                    continue;
                }
                foreach (var story in lit.Order())
                {
                    if (await pinned.MergeOf(story, ct) is not { } merge || asked.Contains($"{standing}{story}@{merge.Sha}")) continue;
                    if (await repos.PinHolds(pinned, merge, ct) || await Holds(pinned, pin, versions, merge, ct))
                    {
                        asked.Add($"{standing}{story}@{merge.Sha}");
                        continue;
                    }
                    if (await Newest(pinned, pin, ct) is not { } fixedAt || !await Holds(pinned, pin, [fixedAt], merge, ct)) continue;
                    if (await Offered(pinned, fixedAt, story, mine)) asked.Add($"{standing}{story}@{merge.Sha}");
                    break;
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("{Repo}: its pin's PRs were not kept: {Error}", pinned.Name, e.Message);
            }
        }

        // The offer over the pin PRs the pass read: false when another harness holds the lock.
        async Task<bool> Offered(IRepository pinned, string version, int? story, IReadOnlyList<PinBump> over)
        {
            return await Under(async () =>
            {
                var offer = await Open(repos, pinned, version, story, Read, texts, key, ct, once: true);
                if (offer.Failed) log.LogWarning("{Repo}: the pin to {Version} was not offered: {Said}", pinned.Name, version, offer.Said);
                else log.LogInformation("{Repo}: {Said}", pinned.Name, offer.Said);
            });

            Task<string?> Read(OpenPr pr)
            {
                return Task.FromResult(over.Any(b => b.Number == pr.Number && b.Sha == pr.Sha) ? null : "opened or moved since the pass read the pins");
            }
        }

        // What the pass writes, under the lock: false when another harness holds it.
        async Task<bool> Under(Func<Task> write)
        {
            if (!await locks.TryAcquire(Lock, holder, ct)) return false;
            try
            {
                await write();
                return true;
            }
            finally
            {
                await locks.Release(Lock, holder, ct);
            }
        }
    }

    // Whether the story a held pin's red tests went to is being built: an open PR merges into the pin's branch,
    // a job holds the story, or it stands where stories are built with nothing it waits for.
    internal static bool Built(PinBump pin, IReadOnlyList<Issue> issues)
    {
        if (pin.Based) return true;
        if (issues.FirstOrDefault(i => i.Number == pin.Held) is not { } story) return false;
        return story.Has(Labels.Claimed) || Stages.Building(story.Stage) && story.OpenBlockers.Count == 0 && !story.Labels.Overlaps(Waiting);
    }

    static readonly string[] Waiting = [Labels.Blocked, Labels.Ruling, Labels.Stalled];

    // The lock the pass's offers are made under.
    internal const string Lock = "pins";

    // The newest version of the pinned repository, off its newest tag named as the pin's ref; null with none.
    static async Task<string?> Newest(IRepository pinned, PinOptions pin, CancellationToken ct)
    {
        var at = pin.Ref.IndexOf("{version}", StringComparison.Ordinal);
        if (at < 0) return null;
        var (prefix, suffix) = (pin.Ref[..at], pin.Ref[(at + "{version}".Length)..]);
        if (await pinned.NewestTag(prefix, ct) is not { } tag || !tag.EndsWith(suffix, StringComparison.Ordinal) || tag.Length <= prefix.Length + suffix.Length) return null;
        return tag[prefix.Length..^suffix.Length];
    }

    // The first story of a failed release whose merge in the pinned repository this version holds and the default
    // branch's pin does not; null with none.
    static async Task<int?> Carried(RepositorySet repos, IRepository pinned, PinOptions pin, IReadOnlySet<int> lit, string version, CancellationToken ct)
    {
        foreach (var story in lit.Order())
        {
            if (await pinned.MergeOf(story, ct) is not { } merge || await repos.PinHolds(pinned, merge, ct)) continue;
            if (await Holds(pinned, pin, [version], merge, ct)) return story;
        }
        return null;
    }

    static async Task<bool> Holds(IRepository pinned, PinOptions pin, IReadOnlyList<string> versions, Merge merge, CancellationToken ct)
    {
        foreach (var version in versions)
        {
            if (await pinned.Holds(pin.Ref.Replace("{version}", version, StringComparison.Ordinal), merge.Sha, ct)) return true;
        }
        return false;
    }
}
