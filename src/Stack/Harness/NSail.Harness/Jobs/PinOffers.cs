// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// When the PR that moves the default repository's pin (PinOptions.Branch) is opened, and what it ends. A release
// of the pinned repository offers it (Open) and closes the older open ones in its favour, but one whose whole run
// is under way — its lock, LockOf, held — is never ended by a newer version: that release opens nothing, and the
// run reaches its verdict. One that waits with no run (outside its window, held on its red tests) is superseded.
// A pass then offers what those releases did not (Keep): the pinned repository's newest version, when no pin PR
// is open or each open one is held; and, over any open one, the version that carries a failed release's fix it
// lacks. A pass offers a version once: one that ever had a PR, whatever became of it, is not offered again, so a
// red closed on its build, or one a person closed, stays closed.
public static class PinOffers
{
    // The fleet-wide lock a pin PR's whole run holds (HarnessLoop.CutOf).
    internal static string LockOf(int pr)
    {
        return $"pin-{pr.ToString(CultureInfo.InvariantCulture)}";
    }

    // What an offer came to, in the words its caller logs. Failed: the pin could not be read off its file.
    public sealed record Offer(int? Pr, string Said, bool Failed = false);

    // The PR that moves the pin to this version of the pinned repository, naming the story it came from when
    // there is one (the story PinBumps sends a red pin's adaptation from, and a failed release's fix by which it
    // goes at once). Nothing is opened where the pin stands at or past the version, a PR at or past it is open,
    // one under test is older (unless `ahead`), or — `once` — the version ever had a PR.
    internal static async Task<Offer> Open(RepositorySet repos, IRepository pinned, string version, int? story, IStoryLock? locks, HarnessTexts texts, string key, CancellationToken ct,
        bool ahead = false, bool once = false)
    {
        var home = repos.Default;
        var options = repos.OptionsOf(pinned);
        if (options.Pin is not { Branch: { } head } pin) return new Offer(null, $"{pinned.Name} moves no pin by a PR");
        if (await home.FileAt(pin.File, home.DefaultBranch, ct) is not { } text) return new Offer(null, $"the pin's file {pin.File} is not on {home.DefaultBranch}", Failed: true);
        if (Regex.Match(text, pin.Pattern) is not { Success: true } m) return new Offer(null, $"{pin.File} holds no pin matching {pin.Pattern}", Failed: true);
        var at = m.Groups[1].Value;
        if (PinBumps.AtOrPast(at, version)) return new Offer(null, $"the pin stands at {at}: no PR for {version}");
        var open = (await home.OpenPrs(ct)).Select(p => (p.Number, Bump: repos.BumpOf(p.Head))).Where(p => p.Bump is { } b && b.Repository == pinned.Name)
            .Select(p => (p.Number, p.Bump!.Value.Version)).ToList();
        if (open.FirstOrDefault(p => PinBumps.AtOrPast(p.Version, version)) is { Number: > 0 } newer)
        {
            return new Offer(null, $"pin PR #{newer.Number} (to {newer.Version}) is open: no PR for {version}");
        }
        if (!ahead && open.Count > 0 && locks is not null)
        {
            var held = await locks.Named(ct);
            if (open.FirstOrDefault(p => held.ContainsKey(LockOf(p.Number))) is { Number: > 0 } tested)
            {
                return new Offer(null, $"pin PR #{tested.Number} (to {tested.Version}) is under test: no PR for {version} — the newest version is offered once its verdict is in");
            }
        }
        var branch = head.Replace("{version}", version, StringComparison.Ordinal);
        if (once)
        {
            if ((await home.PrsFrom(branch, ct)) is { Count: > 0 } earlier) return new Offer(null, $"{version} had its PR already (#{earlier[0]}): it is not offered again");
            // Commit refuses a branch that is there: one left with no PR would be refused on every pass.
            if ((await home.Branches(branch, ct)).Contains(branch)) return new Offer(null, $"the branch {branch} is there with no PR: {version} is not offered", Failed: true);
        }
        var reference = pin.Ref.Replace("{version}", version, StringComparison.Ordinal);
        var moved = text[..m.Groups[1].Index] + version + text[(m.Groups[1].Index + m.Groups[1].Length)..];
        await home.Commit(branch, pin.File, moved, $"{options.BranchPrefix}: {reference}", ct);
        var body = HarnessTexts.Fill(texts.PinPr, ("repo", pinned.Name), ("ref", reference), ("from", at), ("version", version));
        if (story is { } s) body += "\n\n" + HarnessTexts.Fill(texts.PinStory, ("story", $"{key}#{s}"));
        var pr = await home.CreatePr(branch, $"{options.BranchPrefix}: {reference}", $"{body}\n\n{texts.Signature}", ct);
        foreach (var older in open)
        {
            await home.ClosePr(older.Number, $"{HarnessTexts.Fill(texts.PinSuperseded, ("ref", reference), ("pr", pr.ToString(CultureInfo.InvariantCulture)))} {texts.Signature}", ct);
        }
        return new Offer(pr, $"opened PR #{pr}: the pin from {at} to {version}");
    }

    // Once a pass, by whichever harness of the fleet gets there first (Lock). `open`: the pin PRs the pass read.
    // `lit`: the stories of a failed release. `asked`: what this harness already asked while the open pin PRs
    // stood as they stand, so a pass where nothing changed sends nothing: the newest version is asked for once
    // when the last pin PR is gone or held, and again only after those PRs changed. A fix is asked after on every
    // pass only from its merge to its release. What the code host refuses is tried on the next pass.
    public static async Task Keep(RepositorySet repos, IStoryLock locks, LockHolder holder, IReadOnlyList<PinBump> open, IReadOnlySet<int> lit, HashSet<string> asked, HarnessTexts texts, string key,
        ILogger log, CancellationToken ct)
    {
        foreach (var pinned in repos.All.Where(r => !repos.IsDefault(r.Name) && repos.OptionsOf(r).Pin is { Branch: not null }).ToList())
        {
            var pin = repos.OptionsOf(pinned).Pin!;
            var mine = open.Where(b => b.Repository == pinned.Name).ToList();
            var versions = mine.Select(b => b.Version).ToList();
            var standing = $"{pinned.Name}\n{string.Join(' ', mine.Select(b => $"{b.Number}@{b.Sha}{(b.Held is null ? "" : "!")}"))}\n";
            asked.RemoveWhere(k => k.StartsWith($"{pinned.Name}\n", StringComparison.Ordinal) && !k.StartsWith(standing, StringComparison.Ordinal));
            try
            {
                if (mine.All(b => b.Held is not null))
                {
                    if (asked.Contains(standing)) continue;
                    var newest = await Newest(pinned, pin, ct);
                    if (newest is null || await Offered(pinned, newest, await Carried(repos, pinned, pin, lit, newest, ct), ahead: false)) asked.Add(standing);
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
                    if (await Offered(pinned, fixedAt, story, ahead: true)) asked.Add($"{standing}{story}@{merge.Sha}");
                    break;
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("{Repo}: its pin's PR was not offered: {Error}", pinned.Name, e.Message);
            }
        }

        // The offer, made under the lock: false when another harness holds it.
        async Task<bool> Offered(IRepository pinned, string version, int? story, bool ahead)
        {
            if (!await locks.TryAcquire(Lock, holder, ct)) return false;
            try
            {
                var offer = await Open(repos, pinned, version, story, locks, texts, key, ct, ahead, once: true);
                if (offer.Failed) log.LogWarning("{Repo}: the pin to {Version} was not offered: {Said}", pinned.Name, version, offer.Said);
                else log.LogInformation("{Repo}: {Said}", pinned.Name, offer.Said);
                return true;
            }
            finally
            {
                await locks.Release(Lock, holder, ct);
            }
        }
    }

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
