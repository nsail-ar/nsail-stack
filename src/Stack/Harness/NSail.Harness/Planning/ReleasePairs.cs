// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// A version's milestone and its release issue, kept in step once a pass by whichever harness of the
// fleet gets there first: under a lock named for the milestone, the board asked again before it writes.
// An open milestone that reads as a version of a product a Release worker cuts (ReleaseIssues.Unfiled)
// and that no release issue wears, open or closed, is owed one: it is filed in the board's first stage,
// wearing the release label, the product's and the milestone. One whose release issue is closed is closed
// with it — `closed`: the milestones of the release issues this pass closed, which close unless an open
// release issue wears them, whatever their own issue wears since its cut; the rest on the pass that
// finds their issue closed by a hand. One of a version the product already published, with no issue, is
// the stamp of a cut already made: it is left as it is, and not asked for again (`settled`), as one this
// harness closed is not while the pass's list of the open ones still names it.
// The lock is kept after the filing until the milestone's list shows the new issue, asked for a bounded
// number of times (`pause` between two): a machine whose read is older finds it there and files none.
// Under the lock, before it files, the code host is asked again (`asked`) whether the product has
// published the milestone's version or passed it: the stamp of a tag just published gets no issue.
// A release issue of a version's milestone that stands in no column (`columnless`) — one filed here whose
// column write failed — is put in the first stage, the board asked again before the write.
// The harness opens no milestone a person plans with and removes none.
public static class ReleasePairs
{
    // Whether the product's newest release, as the code host says it now, is the milestone's version or one past
    // it. A fix (`X.Y.Z`, Z above 0) under it is measured within its line where the line is there: against its
    // newest tag, and still to be made where the line has its branch and no version (ReleaseIssues.Passed).
    public static async Task<bool> Published(IRepository repo, IReadOnlyDictionary<string, string> prefixes, Milestone milestone, string product, CancellationToken ct)
    {
        if (prefixes.FirstOrDefault(p => p.Key.Equals(product, StringComparison.OrdinalIgnoreCase)).Value is not { } prefix) return false;
        if (Jobs.ReleaseVersion.Titled(prefix, milestone.Title) is not { } version) return false;
        var start = $"{prefix}v";
        if (await repo.LatestRelease(start, ct) is not { } last || Jobs.ReleaseVersion.Read(last.Tag[start.Length..]) is not { } newest || Jobs.ReleaseVersion.Compare(newest, version) < 0) return false;
        if (Jobs.ReleaseVersion.OpensLine(version)) return true;
        if (await repo.NewestTag($"{start}{Jobs.ReleaseVersion.LineOf(version)}.", ct) is { } tag && Jobs.ReleaseVersion.Read(tag[start.Length..]) is { } ofLine)
        {
            return Jobs.ReleaseVersion.Compare(ofLine, version) >= 0;
        }
        try
        {
            await repo.Head(Jobs.ReleaseJob.LineBranch(product.ToLowerInvariant(), version), ct);
            return false;
        }
        catch (ProviderException e) when (e.Status == 404)
        {
            return true;
        }
    }

    // A pair no release job can cut is said once on its armed issue, as a release job's refusal is — `hand`
    // first, then the word unless the issue carries it — under a lock named for the issue, so the fleet
    // says it once. The pair is a person's to fix and the label theirs to lift.
    public static async Task Refuse(IBoard board, IStoryLock locks, LockHolder holder, Markers markers, Func<CancellationToken, Task<string>> login, IReadOnlyList<(int Release, string Why)> refusals,
        HarnessTexts texts, ILogger log, CancellationToken ct)
    {
        foreach (var (release, why) in refusals)
        {
            var name = $"release-{release}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    var marker = Markers.ReleaseRefused(why);
                    var me = await login(ct);
                    await board.AddLabels(release, Labels.Hand);
                    if ((await board.Comments(release, ct)).Any(c => markers.Says(c, marker, me))) continue;
                    await board.Comment(release, $"{HarnessTexts.Fill(texts.ReleaseRefused, ("why", why))} {texts.Signature}\n{marker}");
                    log.LogInformation("release #{Release} is not cut: {Why} — said, a hand's", release, why);
                }
                finally
                {
                    await locks.Release(name, holder, ct);
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} is no pair a job can cut and was not told so: {Error}", release, e.Message);
            }
        }
    }

    // A word the pass owes a release issue, said once: under a lock named for the issue, the issue's comments
    // read before it is written. `told` keeps the ones this harness found said, each with its issue, so no later pass reads for them.
    public static async Task Tell(IBoard board, IStoryLock locks, LockHolder holder, Markers markers, Func<CancellationToken, Task<string>> login, IReadOnlyList<(int Release, string Marker, string Text)> words,
        HarnessTexts texts, ISet<string> told, ILogger log, CancellationToken ct)
    {
        foreach (var (release, marker, text) in words.Where(w => !told.Contains($"{w.Release} {w.Marker}")))
        {
            var name = $"release-{release}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    var me = await login(ct);
                    if (!(await board.Comments(release, ct)).Any(c => markers.Says(c, marker, me)))
                    {
                        await board.Comment(release, $"{text} {texts.Signature}\n{marker}");
                        log.LogInformation("release #{Release} was told: {Text}", release, text);
                    }
                    told.Add($"{release} {marker}");
                }
                finally
                {
                    await locks.Release(name, holder, ct);
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} was not told what the pass owes it: {Error}", release, e.Message);
            }
        }
    }

    // How many times the milestone's list is asked for an issue just filed before its lock is let go.
    public const int ShownAsks = 5;

    static async Task Shown(IBoard board, int milestone, string label, int filed, Func<CancellationToken, Task> pause, CancellationToken ct)
    {
        for (var asks = 1; asks <= ShownAsks; asks++)
        {
            if ((await board.Wearing(milestone, label, ct)).Any(r => r.Number == filed)) return;
            if (asks < ShownAsks) await pause(ct);
        }
    }

    public static async Task Keep(IBoard board, IStoryLock locks, LockHolder holder, IReadOnlyList<(Milestone Milestone, string Product, bool Published)> unfiled, IReadOnlyList<Milestone> closed, string label,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, HarnessTexts texts, ISet<int> settled, ILogger log, CancellationToken ct, IReadOnlyList<int>? columnless = null,
        Func<Milestone, string, CancellationToken, Task<bool>>? asked = null, Func<CancellationToken, Task>? pause = null)
    {
        foreach (var release in columnless ?? [])
        {
            try
            {
                if (!Stages.None(await board.StageOf(release, ct))) continue;
                await board.SetStage(release, Stages.Backlog, ct);
                log.LogInformation("release #{Release} stood in no column — put in {Stage}", release, Stages.Backlog);
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} stands in no column and was not put in {Stage}: {Error}", release, Stages.Backlog, e.Message);
            }
        }
        var owed = closed.Select(m => (Milestone: m, Product: (string?)null, Published: false))
            .Concat(unfiled.Where(u => !settled.Contains(u.Milestone.Number)).Select(u => (u.Milestone, (string?)u.Product, u.Published)));
        foreach (var (milestone, product, published) in owed)
        {
            var name = $"milestone-{milestone.Number}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    var releases = await board.Wearing(milestone.Number, label, ct);
                    if (releases.Any(r => r.Open)) continue;
                    if (releases.Count > 0 || product is null)
                    {
                        await board.CloseMilestone(milestone.Number, ct);
                        settled.Add(milestone.Number);
                        log.LogInformation("milestone {Milestone}: its release issue is closed — closed with it", milestone.Title);
                        continue;
                    }
                    if (published || asked is not null && await asked(milestone, product, ct))
                    {
                        settled.Add(milestone.Number);
                        continue;
                    }
                    if (!products.TryGetValue(product, out var named) || named.FirstOrDefault() is not { } area) continue;
                    var filed = await board.CreateStory(HarnessTexts.Fill(texts.ReleaseFiledTitle, ("milestone", milestone.Title)),
                        HarnessTexts.Fill(texts.ReleaseFiled, ("product", product), ("milestone", milestone.Title)), [label, area], milestone.Number, ct);
                    try
                    {
                        await board.SetStage(filed, Stages.Backlog, ct);
                        log.LogInformation("milestone {Milestone}: no release issue wore it — filed #{Release}", milestone.Title, filed);
                    }
                    finally
                    {
                        await Shown(board, milestone.Number, label, filed, pause ?? (stop => Task.Delay(TimeSpan.FromSeconds(2), stop)), ct);
                    }
                }
                finally
                {
                    await locks.Release(name, holder, ct);
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("milestone {Milestone} and its release issue were not put in step: {Error}", milestone.Title, e.Message);
            }
        }
    }
}
