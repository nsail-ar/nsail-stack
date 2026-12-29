// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace NSail.Harness.Repositories;

// The repositories a story may be built in (HarnessOptions.Repositories), each with its options: the
// default one, and any an area label routes a story to.
public sealed class RepositorySet(IReadOnlyList<(IRepository Repository, RepositoryOptions Options)> repositories)
{
    public IRepository Default { get; } = repositories.Single(r => r.Options.Label is null).Repository;

    // Whether the default repository has work on a line's branch (ReleaseJob.LineBranch), as far as this harness
    // has seen: the board's last read held an open issue placed in a fix's milestone, or a job's checkout a line's branch. Until then
    // no story is built on a line and none owes the default branch a carry, so what asks for either is answered
    // with no call.
    public bool Lined => _fixes || _lines;

    volatile bool _fixes;
    volatile bool _lines;

    // The board as a pass read it: whether an open issue wears the milestone of a fix of a line, or hangs from one that does.
    public void Fixes(bool open)
    {
        _fixes = open;
    }

    // A line's branch was seen on the remote: it stays there.
    public void Lines()
    {
        _lines = true;
    }

    // The merges into a line's branch found settled, by their PR, each with its story, that branch and the merge
    // commit of the carry that settled it on the default branch — none where the harness's word waived it. They
    // stay so: none is asked for again.
    public ConcurrentDictionary<int, (int Story, string Line, string? Carry)> Settled { get; } = new();

    // Every repository, the default first.
    public IEnumerable<IRepository> All => repositories.OrderBy(r => r.Options.Label is null ? 0 : 1).Select(r => r.Repository);

    public IRepository Of(string name)
    {
        return repositories.FirstOrDefault(r => r.Repository.Name == name).Repository ?? Default;
    }

    public bool IsDefault(string name)
    {
        return Default.Name == name;
    }

    // Whether the harness's gate judges, its reviewer reads and it lands this repository's story PRs
    // (RepositoryOptions.Gated), given a Verify worker over PRs in the
    // settings, enabled on this machine or not (HarnessOptions.Gate).
    public bool Gates(string name)
    {
        return IsDefault(name) || repositories.Any(r => r.Repository.Name == name && r.Options.Gated);
    }

    public RepositoryOptions OptionsOf(IRepository repository)
    {
        return repositories.Single(r => r.Repository == repository).Options;
    }

    // Where a new story is built. Its only area label routes it to that label's repository. A story
    // whose area labels name a routed repository beside other areas has two halves, the routed one
    // first: it builds there until a PR of it merged there (`landedIn`), then in the default repository.
    public IRepository RoutedBy(IEnumerable<string> labels, IReadOnlySet<string>? landedIn = null)
    {
        var areas = labels.Where(l => l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal)).ToList();
        var routed = repositories.Where(r => r.Options.Label is { } l && areas.Contains(l)).Select(r => r.Repository).ToList();
        if (routed.Count == 0) return Default;
        if (areas.Count == 1) return routed[0];
        return routed.FirstOrDefault(r => landedIn is null || !landedIn.Contains(r.Name)) ?? Default;
    }

    // RoutedBy, reading which routed repositories already hold a merge of the story.
    public async Task<IRepository> RoutedBy(int story, IEnumerable<string> labels, CancellationToken ct = default)
    {
        var areas = labels.ToList();
        var landed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (repository, options) in repositories)
        {
            if (options.Label is null || !areas.Contains(options.Label)) continue;
            if ((await repository.PrsOf(story, "merged", ct)).Count > 0) landed.Add(repository.Name);
        }
        return RoutedBy(areas, landed);
    }

    // The story's PRs in this state across every repository, the default first.
    public async Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default)
    {
        var all = new List<PrRef>();
        foreach (var repo in All) all.AddRange(await repo.PrsOf(story, state, ct));
        return all;
    }

    // Where a pinned repository's merge reached the default branch never moves once found.
    readonly ConcurrentDictionary<(string Repo, string Sha), Merge> _landed = new();

    // The story's newest merge as the default branch holds it: its merge there, and for a merge in a
    // pinned repository the oldest commit of the default branch whose pin names a version that holds
    // it. Null with no merge, and while a pinned merge waits for its pin: the default branch does not
    // hold the story's work yet.
    public async Task<Merge?> LandingOf(int story, CancellationToken ct = default)
    {
        var landing = await Default.MergeOf(story, ct);
        foreach (var (repository, options) in repositories)
        {
            if (options.Label is null || options.Pin is not { } pin) continue;
            if (await repository.MergeOf(story, ct) is not { } merge) continue;
            if (await Pinned(repository, pin, merge, ct) is not { } bump) return null;
            if (landing is null || bump.At > landing.At) landing = bump;
        }
        return landing;
    }

    // The story's newest merge into each line's branch of the default repository (ReleaseJob.LineBranch), oldest
    // first: its work as that line's patches hold it. A story worked again merges there again, and what holds only
    // an earlier merge does not hold its work. The default branch holds it as another commit, the carry's. A story
    // worked again on the default branch — a merge there that is no carry — after a merge into a line is not held
    // by that one either: none older than it is given.
    public async Task<IReadOnlyList<string>> OnLines(int story, StoryNames names, CancellationToken ct = default)
    {
        if (!Lined) return [];
        var merged = (await Default.PrsOf(story, "merged", ct)).Where(pr => pr.MergeSha is not null).ToList();
        var again = merged.Where(pr => pr.OntoDefault(Default.DefaultBranch) && !names.IsCarry(pr.Head)).Max(pr => pr.MergedAt);
        return [.. merged.Where(pr => Jobs.ReleaseJob.IsLineBranch(pr.Base) && !(pr.MergedAt < again))
            .GroupBy(pr => pr.Base).Select(line => line.MaxBy(pr => pr.MergedAt)!).OrderBy(pr => pr.MergedAt).Select(pr => pr.MergeSha!)];
    }

    // The pin a PR headed so moves, and the version it moves it to: null for any other head.
    public (PinOptions Pin, string Repository, string Version)? BumpOf(string head)
    {
        foreach (var (repository, options) in repositories)
        {
            if (options.Pin is not { Branch: { } branch } pin) continue;
            var at = branch.IndexOf("{version}", StringComparison.Ordinal);
            if (at < 0) continue;
            var m = Regex.Match(head, $"^{Regex.Escape(branch[..at])}(.+){Regex.Escape(branch[(at + "{version}".Length)..])}$");
            if (m.Success) return (pin, repository.Name, m.Groups[1].Value);
        }
        return null;
    }

    // A story routed to a pinned repository: its merge there reaches the default branch through the pin.
    public bool IsPinned(IEnumerable<string> labels)
    {
        return repositories.Any(r => r.Options is { Label: { } label, Pin: not null } && labels.Contains(label));
    }

    // A merge of the story in a pinned repository that the default branch's pin does not hold yet:
    // what depends on it cannot be built there. False with no merge in one — nothing waits.
    public async Task<bool> AwaitsPin(int story, CancellationToken ct = default)
    {
        foreach (var (repository, options) in repositories)
        {
            if (options.Label is null || options.Pin is not { } pin) continue;
            if (await repository.MergeOf(story, ct) is not { } merge) continue;
            if (await Pinned(repository, pin, merge, ct) is null) return true;
        }
        return false;
    }

    // Whether the default branch's pin holds this merge of a pinned repository.
    public async Task<bool> PinHolds(IRepository repository, Merge merge, CancellationToken ct = default)
    {
        return OptionsOf(repository).Pin is not { } pin || await Pinned(repository, pin, merge, ct) is not null;
    }

    // A merge of the story in a pinned repository that no release of it holds yet: the newest tag
    // named like the pin's ref does not hold it. What depends on it can move the pin once one does.
    // False with no merge in one — nothing waits.
    public async Task<bool> AwaitsRelease(int story, CancellationToken ct = default)
    {
        foreach (var (repository, options) in repositories)
        {
            if (options.Label is null || options.Pin is not { } pin) continue;
            if (await repository.MergeOf(story, ct) is not { } merge) continue;
            if (_released.ContainsKey((repository.Name, merge.Sha))) continue;
            var prefix = pin.Ref.Split("{version}")[0];
            if (await repository.NewestTag(prefix, ct) is not { } tag || !await repository.Holds(tag, merge.Sha, ct)) return true;
            _released[(repository.Name, merge.Sha)] = tag;
        }
        return false;
    }

    // A release that holds a merge holds it for good.
    readonly ConcurrentDictionary<(string Repo, string Sha), string> _released = new();

    async Task<Merge?> Pinned(IRepository repository, PinOptions pin, Merge merge, CancellationToken ct)
    {
        if (_landed.TryGetValue((repository.Name, merge.Sha), out var found)) return found;
        foreach (var change in await Default.Changes(pin.File, merge.At, ct))
        {
            if (await Default.FileAt(pin.File, change.Sha, ct) is not { } text) continue;
            if (Regex.Match(text, pin.Pattern) is not { Success: true } version) continue;
            if (!await repository.Holds(pin.Ref.Replace("{version}", version.Groups[1].Value, StringComparison.Ordinal), merge.Sha, ct)) continue;
            _landed[(repository.Name, merge.Sha)] = change;
            return change;
        }
        return null;
    }
}
