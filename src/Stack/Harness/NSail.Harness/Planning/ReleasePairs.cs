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
// Under the lock, before it files, the code host is asked again (`asked`) whether the product has
// published the milestone's version or passed it: the stamp of a tag just published gets no issue.
// A release issue of a version's milestone that stands in no column (`columnless`) — one filed here whose
// column write failed — is put in the first stage, the board asked again before the write.
// The harness opens no milestone a person plans with and removes none.
public static class ReleasePairs
{
    // Whether the product's newest release, as the code host says it now, is the milestone's version or one past it.
    public static async Task<bool> Published(IRepository repo, IReadOnlyDictionary<string, string> prefixes, Milestone milestone, string product, CancellationToken ct)
    {
        if (prefixes.FirstOrDefault(p => p.Key.Equals(product, StringComparison.OrdinalIgnoreCase)).Value is not { } prefix) return false;
        if (Jobs.ReleaseVersion.Titled(prefix, milestone.Title) is not { } version) return false;
        var start = $"{prefix}v";
        return await repo.LatestRelease(start, ct) is { } last && Jobs.ReleaseVersion.Read(last.Tag[start.Length..]) is { } newest && Jobs.ReleaseVersion.Compare(newest, version) >= 0;
    }

    public static async Task Keep(IBoard board, IStoryLock locks, LockHolder holder, IReadOnlyList<(Milestone Milestone, string Product, bool Published)> unfiled, IReadOnlyList<Milestone> closed, string label,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, HarnessTexts texts, ISet<int> settled, ILogger log, CancellationToken ct, IReadOnlyList<int>? columnless = null,
        Func<Milestone, string, CancellationToken, Task<bool>>? asked = null)
    {
        foreach (var release in columnless ?? [])
        {
            try
            {
                if ((await board.StageOf(release, ct)).Length > 0) continue;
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
                    await board.SetStage(filed, Stages.Backlog, ct);
                    log.LogInformation("milestone {Milestone}: no release issue wore it — filed #{Release}", milestone.Title, filed);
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
