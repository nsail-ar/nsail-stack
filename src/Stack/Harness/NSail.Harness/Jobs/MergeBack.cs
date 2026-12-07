// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A release branch's way back to the default branch. When a red release's fix lands on its branch
// (ReviewJob), the branch gets one open PR onto the default branch, and later fixes ride it. The gate
// judges it like a pin's: green lands with no read, nothing of it is a builder's, and main's own gate
// judges main after it. Red, or a conflict, is closed and becomes a p1 story in Ready that carries the
// fix to the default branch by hand, one per branch: the red story's own work is the release's.
public sealed class MergeBack(JobContext ctx)
{
    const string HeldMarker = "<!-- harness:merge-back:held -->";

    // The branch's merge-back PR, opened unless one is open; its body names the red story.
    public async Task<int?> Ensure(string branch, int story, CancellationToken ct)
    {
        if ((await ctx.Repo.OpenPrs(ct)).Any(p => p.Head == branch)) return null;
        var body = $"{HarnessTexts.Fill(ctx.Texts.MergeBackBody, ("branch", branch), ("story", ctx.Names.Ref(story)))}\n\n{ctx.Texts.Signature}";
        return await ctx.Repo.CreatePr(branch, HarnessTexts.Fill(ctx.Texts.MergeBackTitle, ("branch", branch)), body, ct);
    }

    public async Task<JobOutcome> Land(PullRequest pr, CiState verdict, IReadOnlyList<string> bodies, ILogger log, CancellationToken ct)
    {
        if (verdict != CiState.Green) return await Red(pr, PinBumps.FailedOf(bodies, pr.HeadSha), ct);
        // The merge would take the release branch with it, and its later fixes would cut from an older one.
        if (await ctx.Repo.DeletesMergedHeads(ct))
        {
            log.LogError("merge-back PR #{Pr} green and not merged: {Repo} deletes head branches on merge, and {Branch} must outlive it", pr.Number, ctx.Repo.Name, pr.HeadRef);
            if (!bodies.Any(b => b.Contains(HeldMarker, StringComparison.Ordinal)))
            {
                var held = HarnessTexts.Fill(ctx.Texts.MergeBackHeld, ("branch", pr.HeadRef));
                await ctx.Repo.Comment(pr.Number, $"{held}\n\n{ctx.Texts.Signature}\n{HeldMarker}");
                if (PinBumps.StoryOf(pr.Body, ctx.Names.Key) is { } red) await ctx.Board.Comment(red, $"PR #{pr.Number}: {held}\n\n{ctx.Texts.Signature}");
            }
            return new JobOutcome($"merge-back of {pr.HeadRef} green, not merged: the repository deletes head branches on merge", Idle: true);
        }
        try
        {
            await ctx.Repo.Merge(pr.Number, pr.HeadSha, ct);
        }
        catch (ProviderException e)
        {
            log.LogWarning("merge-back PR #{Pr} green and not merged: {Error}", pr.Number, e.Message);
            return new JobOutcome($"merge-back of {pr.HeadRef} green, not merged: {e.Message}", Idle: true);
        }
        return new JobOutcome($"merge-back of {pr.HeadRef} landed");
    }

    // What does not reach the default branch by itself: closed, and carried by a story of its own.
    public async Task<JobOutcome> Red(PullRequest pr, string failed, CancellationToken ct)
    {
        var title = HarnessTexts.Fill(ctx.Texts.MergeBackRedTitle, ("branch", pr.HeadRef));
        var red = PinBumps.StoryOf(pr.Body, ctx.Names.Key);
        var story = await ctx.Board.FindOpen(title, [], ct: ct);
        if (story is null)
        {
            story = await ctx.Board.CreateStory(title, HarnessTexts.Fill(ctx.Texts.MergeBackRedStory, ("branch", pr.HeadRef), ("story", red is { } r ? ctx.Names.Ref(r) : "the release")), [Labels.P1], ct);
            await ctx.Board.SetStage(story.Value, Stages.Ready, ct);
        }
        var said = HarnessTexts.Fill(ctx.Texts.MergeBackRed, ("branch", pr.HeadRef), ("pr", pr.Number), ("failed", failed.Length > 0 ? failed : ctx.Texts.MergeBackConflict));
        await ctx.Board.Comment(story.Value, $"{said}\n\n{ctx.Texts.Signature}");
        if (red is { } own) await ctx.Board.Comment(own, $"{HarnessTexts.Fill(ctx.Texts.MergeBackRedOn, ("pr", pr.Number), ("story", ctx.Names.Ref(story.Value)))}\n\n{ctx.Texts.Signature}");
        await ctx.Repo.ClosePr(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.MergeBackClosed, ("story", ctx.Names.Ref(story.Value)))}\n\n{ctx.Texts.Signature}", ct);
        return new JobOutcome($"merge-back of {pr.HeadRef} red — closed, to #{story}", Failed: true);
    }
}
