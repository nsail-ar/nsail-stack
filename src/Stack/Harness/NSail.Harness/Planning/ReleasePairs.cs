// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// A version's milestone and its release issue, kept in step once a pass by whichever harness of the
// fleet gets there first: under a lock named for the milestone, the board asked again before it writes.
// The harness files no release issue: an open milestone that reads as a version and that no open one
// wears is still being filled, and a person creates the issue that sends it. One created in no column
// (`columnless`) is put where its analysis takes it, the board asked again before the write — as the stories
// a sent fix still has in Backlog are (`Start`) —, and one that
// wears no product's label takes the label of the product its milestone names (`unlabelled`).
// A milestone is closed with the release issue that published its version — `closed`: the milestones of
// the release issues this pass closed, which close unless an open release issue wears them, whatever
// their own issue wears since its cut; the rest on the pass that finds a published one closed by a hand
// (`published`: whether a closed release issue says its cut published). A release issue closed with
// nothing published gives its version back: the milestone stays open, for the next one a person creates.
// A milestone asked about with nothing to do is not asked about again (`settled`) until an open release
// issue wears it, and one this harness closed is not while the pass's list of the open ones still names it.
// The harness opens no milestone a person plans with and removes none.
public static class ReleasePairs
{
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

    // How long a release's scope stands the same before the stories that joined it send it back to its
    // analysis: a few added in a row cost one.
    public static readonly TimeSpan Still = TimeSpan.FromMinutes(10);

    // An armed release in Ready whose scope took stories its analysis did not read (ReleaseIssues.Regrown)
    // goes back to Analyze, said with their numbers, once this harness has read that same set for
    // Still (`seen`: per release, the set last read and since when). Under the lock named for the issue,
    // the board asked again: one a person moved meanwhile, or whose cut began, is left where it stands,
    // and so is one already sent back for these stories. It is moved before the word is said: the word
    // counts its stories as read (ReleaseIssues.Counted), and must not stand on an issue still in Ready.
    public static async Task Return(IBoard board, IStoryLock locks, LockHolder holder, Markers markers, Func<CancellationToken, Task<string>> login, IReadOnlyList<(int Release, IReadOnlyList<int> Joined)> grown,
        HarnessTexts texts, IDictionary<int, (string Joined, DateTimeOffset Since)> seen, DateTimeOffset now, ILogger log, CancellationToken ct)
    {
        foreach (var gone in seen.Keys.Where(k => !grown.Any(g => g.Release == k)).ToList()) seen.Remove(gone);
        foreach (var (release, joined) in grown)
        {
            var set = string.Join(", ", joined.Select(j => $"#{j}"));
            if (!seen.TryGetValue(release, out var read) || read.Joined != set)
            {
                seen[release] = (set, now);
                continue;
            }
            if (now - read.Since < Still) continue;
            var name = $"release-{release}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    seen.Remove(release);
                    if (await board.StageOf(release, ct) != Stages.Ready) continue;
                    if (ReleaseIssues.Counted(await board.Comments(release, ct), markers, await login(ct)) is not { } counted || joined.All(counted.Contains)) continue;
                    await board.SetStage(release, Stages.Analyze, ct);
                    await board.Comment(release, $"{HarnessTexts.Fill(texts.ReleaseJoined, ("stories", set))} {texts.Signature}\n{Markers.ReleaseJoined(joined)}");
                    log.LogInformation("release #{Release}: {Joined} joined its scope after its analysis — back to {Stage}", release, set, Stages.Analyze);
                }
                finally
                {
                    await locks.Release(name, holder, ct);
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} took stories its analysis did not read and was not sent back to it: {Error}", release, e.Message);
            }
        }
    }

    // The stories a sent fix still has in Backlog (ReleaseIssues.Unstarted) go to Analyze, the board asked again before
    // each write: one a person moved or held meanwhile is left where it stands.
    public static async Task Start(IBoard board, IReadOnlyList<(int Release, int Story)> unstarted, ILogger log, CancellationToken ct)
    {
        foreach (var (release, story) in unstarted)
        {
            try
            {
                if (await board.StageOf(story, ct) != Stages.Backlog) continue;
                var worn = await board.Labels(story, ct);
                if (Labels.Held.Any(worn.Contains)) continue;
                await board.SetStage(story, Stages.Analyze, ct);
                log.LogInformation("#{Story} stood in {From} and the fix it belongs to is sent (release #{Release}) — put in {Stage}", story, Stages.Backlog, release, Stages.Analyze);
            }
            catch (ProviderException e)
            {
                log.LogWarning("#{Story} belongs to the sent fix of release #{Release} and was not put in {Stage}: {Error}", story, release, Stages.Analyze, e.Message);
            }
        }
    }

    // The stories whose carry landed after the fix that ships them was walked (ReleaseIssues.Carried) are Released, as
    // that walk would have left them: where the version's tag holds their merge into its line. One worked again since
    // is in no such tag, and waits for the next version's walk. `asked`: the ones found so, not asked again until
    // something touches them.
    public static async Task Release(IBoard board, RepositorySet repos, StoryNames names, IReadOnlyList<(int Release, int Story, string Tag, int? Milestone)> carried, IReadOnlyList<Issue> issues, ISet<string> asked,
        ILogger log, CancellationToken ct)
    {
        foreach (var (release, story, tag, milestone) in carried)
        {
            var key = $"{story} {tag} {issues.First(i => i.Number == story).TouchedAt:O}";
            if (asked.Contains(key)) continue;
            try
            {
                var held = false;
                foreach (var merge in await repos.OnLines(story, names, ct)) held |= await repos.Default.Holds(tag, merge, ct);
                if (!held)
                {
                    asked.Add(key);
                    continue;
                }
                if (await board.StageOf(story, ct) != Stages.Merged) continue;
                if (milestone is { } stamp && await board.MilestoneOf(story, ct) is null) await board.SetMilestone(story, stamp, ct);
                await board.SetStage(story, Stages.Released, ct);
                log.LogInformation("#{Story} shipped in {Tag} (release #{Release}) and its carry landed — put in {Stage}", story, tag, release, Stages.Released);
            }
            catch (ProviderException e)
            {
                log.LogWarning("#{Story} shipped in {Tag} (release #{Release}) and was not put in {Stage}: {Error}", story, tag, release, Stages.Released, e.Message);
            }
        }
    }

    public static async Task Keep(IBoard board, IStoryLock locks, LockHolder holder, IReadOnlyList<(Milestone Milestone, string Product, bool Published)> unfiled, IReadOnlyList<Milestone> closed, string label,
        ISet<int> settled, ILogger log, CancellationToken ct, IReadOnlyList<int>? columnless = null, IReadOnlyList<(int Release, string Label)>? unlabelled = null,
        Func<int, CancellationToken, Task<bool>>? published = null)
    {
        foreach (var (release, product) in unlabelled ?? [])
        {
            try
            {
                await board.AddLabels(release, product);
                log.LogInformation("release #{Release} wore no product's label — given {Label}, its milestone's", release, product);
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} wears no product's label and was not given {Label}: {Error}", release, product, e.Message);
            }
        }
        foreach (var release in columnless ?? [])
        {
            try
            {
                if (!Stages.None(await board.StageOf(release, ct))) continue;
                await board.SetStage(release, Stages.Analyze, ct);
                log.LogInformation("release #{Release} stood in no column — put in {Stage}", release, Stages.Analyze);
            }
            catch (ProviderException e)
            {
                log.LogWarning("release #{Release} stands in no column and was not put in {Stage}: {Error}", release, Stages.Analyze, e.Message);
            }
        }
        settled.IntersectWith(unfiled.Select(u => u.Milestone.Number).ToHashSet());
        var owed = closed.Select(m => (Milestone: m, Unfiled: false, Published: false))
            .Concat(unfiled.Where(u => !settled.Contains(u.Milestone.Number)).Select(u => (u.Milestone, true, u.Published)));
        foreach (var (milestone, bare, passed) in owed)
        {
            var name = $"milestone-{milestone.Number}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    var releases = await board.Wearing(milestone.Number, label, ct);
                    if (releases.Any(r => r.Open)) continue;
                    if (!bare || releases.Count > 0 && (passed || await Any(releases, published, ct)))
                    {
                        await board.CloseMilestone(milestone.Number, ct);
                        log.LogInformation("milestone {Milestone}: the release issue that published it is closed — closed with it", milestone.Title);
                    }
                    // Settled once the board answered: a call it failed is made again next pass.
                    settled.Add(milestone.Number);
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

    static async Task<bool> Any(IReadOnlyList<FamilyStory> releases, Func<int, CancellationToken, Task<bool>>? published, CancellationToken ct)
    {
        foreach (var release in releases)
        {
            if (published is not null && await published(release.Number, ct)) return true;
        }
        return false;
    }
}
