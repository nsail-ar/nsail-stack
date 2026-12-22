// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A pin's PR (PinOptions.Branch) once the gate has judged its head, every product's browser suite
// included (GateJob). Green lands with no read: it moves one line, and nothing of it is a builder's. A red
// with failed tests waits open (Hold): they go to the one story built on the pin's branch, which sorts
// each one — a test the release made stale is fixed there, a rule it breaks goes to the pinned
// repository — and the head is not sent again until it moves. Any other red is closed and goes to the
// story that owns the adaptation, whose PR moves the pin together with it: the open stories the released
// story blocks; else the ones an earlier red pin went to, still being built; else a new p1 in Ready. A green is of
// the main its gate merged and is not checked for a lapse before it lands: the pin reaches every
// project, so any later merge would lapse it, and main's own gate judges main after it.
public sealed class PinBumps(JobContext ctx)
{
    // The stages a story is still built in: a story past them is no owner of a new red.
    static readonly string[] Building = [Stages.Backlog, Stages.Analyze, Stages.Ready, Stages.InProgress, Stages.Review];

    // The version main pins, when it is at or past this one: nothing left to move.
    public async Task<string?> PinnedAt(PinOptions pin, string version, CancellationToken ct)
    {
        if (await ctx.Repo.FileAt(pin.File, ctx.Repo.DefaultBranch, ct) is not { } text) return null;
        if (Regex.Match(text, pin.Pattern) is not { Success: true } m) return null;
        var at = m.Groups[1].Value;
        return AtOrPast(at, version) ? at : null;
    }

    internal static bool AtOrPast(string at, string version)
    {
        if (Version.TryParse(at, out var a) && Version.TryParse(version, out var v)) return a >= v;
        return at == version;
    }

    public async Task<JobOutcome> Close(PullRequest pr, string text, string summary, CancellationToken ct)
    {
        await ctx.Repo.ClosePr(pr.Number, $"{text}\n\n{ctx.Texts.Signature}", ct);
        return new JobOutcome($"pin PR #{pr.Number} closed — {summary}", Idle: true);
    }

    public async Task<JobOutcome> Land(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, CiState verdict, IReadOnlyList<string> bodies, ILogger log, CancellationToken ct)
    {
        if (verdict == CiState.Green)
        {
            try
            {
                await ctx.Repo.Merge(pr.Number, pr.HeadSha, ct);
            }
            catch (ProviderException e)
            {
                log.LogWarning("pin PR #{Pr} green and not merged: {Error}", pr.Number, e.Message);
                return new JobOutcome($"pin to {bump.Version} green, not merged: {e.Message}", Idle: true);
            }
            return new JobOutcome($"pin to {bump.Version} landed");
        }

        var repo = bump.Repository.Split('/')[^1];
        var reference = bump.Pin.Ref.Replace("{version}", bump.Version, StringComparison.Ordinal);
        if (TestsOf(bodies, pr.HeadSha) is { Count: > 0 } tests) return await Hold(pr, repo, reference, tests, bodies, ct);
        var title = HarnessTexts.Fill(ctx.Texts.BumpRedTitle, ("repo", repo), ("ref", reference));
        var owners = await Owners(StoryOf(pr.Body, ctx.Names.Key), TitlePrefix(ctx.Texts.BumpRedTitle, repo), ct);
        if (owners.Count == 0)
        {
            var story = await ctx.Board.CreateStory(title, HarnessTexts.Fill(ctx.Texts.BumpRedStory, ("repo", repo)), [Labels.P1], ct);
            await ctx.Board.SetStage(story, Stages.Ready, ct);
            owners = [story];
        }
        var said = HarnessTexts.Fill(ctx.Texts.BumpRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("owns", ctx.Texts.BumpOwns),
            ("file", bump.Pin.File), ("failed", FailedOf(bodies, pr.HeadSha)));
        foreach (var owner in owners) await ctx.Board.Comment(owner, $"{said}\n\n{ctx.Texts.Signature}");
        var list = string.Join(", ", owners.Select(o => $"#{o}"));
        await ctx.Repo.ClosePr(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpRedClosed, ("sha", pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)]), ("owners", list))}\n\n{ctx.Texts.Signature}", ct);
        return new JobOutcome($"pin to {bump.Version} red — closed, to {list}", Failed: true);
    }

    // A red whose failures are tests: the PR stays open, and the tests go to the story built on its
    // branch, open and still being built, else a new p1 in Ready. Once per head.
    async Task<JobOutcome> Hold(PullRequest pr, string repo, string reference, IReadOnlySet<string> tests, IReadOnlyList<string> bodies, CancellationToken ct)
    {
        var sha = pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)];
        if (Markers.PinHeldAt(bodies, pr.HeadSha) is { } held) return new JobOutcome($"pin PR #{pr.Number} red at {sha}, with #{held} already", Idle: true);
        var title = HarnessTexts.Fill(ctx.Texts.BumpTestsRedTitle, ("repo", repo));
        var ids = (await ctx.Board.Stories(ct)).Where(i => Building.Contains(i.Stage)).Select(i => i.Number).ToHashSet();
        var story = (await ctx.Board.OpenTitled(title, ct)).Where(o => o.Title == title && ids.Contains(o.Number)).Select(o => (int?)o.Number).FirstOrDefault();
        if (story is null)
        {
            story = await ctx.Board.CreateStory(title, HarnessTexts.Fill(ctx.Texts.BumpTestsRedStory, ("repo", repo)), [Labels.P1], ct);
            await ctx.Board.SetStage(story.Value, Stages.Ready, ct);
        }
        var failed = string.Join('\n', tests.Order(StringComparer.Ordinal));
        var said = HarnessTexts.Fill(ctx.Texts.BumpTestsRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("branch", pr.HeadRef), ("sha", sha), ("failed", failed));
        await ctx.Board.Comment(story.Value, $"{said}\n\n{ctx.Texts.Signature}");
        await ctx.Repo.Comment(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpHeld, ("sha", sha), ("story", story.Value))}\n\n{ctx.Texts.Signature}\n{Markers.PinHeld(pr.HeadSha, story.Value, DateTimeOffset.UtcNow)}");
        return new JobOutcome($"pin to {reference} red — held open, its tests to #{story}", Failed: true);
    }

    // The failed tests the red verdict at the head packed (Markers.GateFailed); none for a build's red.
    internal static IReadOnlySet<string> TestsOf(IReadOnlyList<string> bodies, string sha)
    {
        return Markers.FailedAt(bodies, sha) is { } red ? red.Failed.Where(f => f.StartsWith("Failed ", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
    }

    // The branch the pin's red story is built on (DevJob): the head of the newest open pin PR of the
    // pinned repository whose title the story bears. Null for any other story.
    internal static async Task<string?> RedBranch(JobContext ctx, string title, CancellationToken ct)
    {
        foreach (var (repo, pin) in ctx.Options.Repositories.Where(r => r.Pin is { Branch: not null }).Select(r => (r.Name, r.Pin!)))
        {
            if (title != HarnessTexts.Fill(ctx.Texts.BumpTestsRedTitle, ("repo", repo.Split('/')[^1]))) continue;
            return (await ctx.Repo.OpenPrs(ct))
                .Select(p => (p.Head, Bump: ctx.Repos.BumpOf(p.Head)))
                .Where(p => p.Bump is { } b && b.Repository == repo)
                .OrderByDescending(p => Version.TryParse(p.Bump!.Value.Version, out var v) ? v : new Version())
                .Select(p => p.Head).FirstOrDefault();
        }
        return null;
    }

    // The owners, in the order the class comment gives, among the stories still being built.
    internal async Task<List<int>> Owners(int? released, string titlePrefix, CancellationToken ct)
    {
        var building = (await ctx.Board.Stories(ct)).Where(i => Building.Contains(i.Stage) && !ctx.Repos.IsPinned(i.Labels)).ToList();
        var ids = building.Select(i => i.Number).ToHashSet();
        if (released is { } s && building.Where(i => i.OpenBlockers.Contains(s)).Select(i => i.Number).ToList() is { Count: > 0 } blocked) return blocked;
        if ((await ctx.Board.OpenSaying(ctx.Texts.BumpOwns, ct)).Select(o => o.Number).Where(ids.Contains).Take(5).ToList() is { Count: > 0 } earlier) return earlier;
        return [.. (await ctx.Board.OpenTitled(titlePrefix, ct)).Select(o => o.Number).Where(ids.Contains)];
    }

    // The story the release came from, as the PR's body names it (`{key}#{n}`).
    internal static int? StoryOf(string body, string key)
    {
        var m = Regex.Match(body, $@"(?<![\w/]){Regex.Escape(key)}#(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }

    // What the red verdict at the head listed, or its own words when it listed nothing.
    internal static string FailedOf(IReadOnlyList<string> bodies, string sha)
    {
        var verdict = bodies.LastOrDefault(b => b.Contains($"harness:gate:red:{sha}", StringComparison.Ordinal));
        if (verdict is null) return "";
        var block = Regex.Match(verdict, "```\\r?\\n(.*?)\\r?\\n```", RegexOptions.Singleline);
        return block.Success ? block.Groups[1].Value : verdict.Split('\n')[0].Trim();
    }

    static string TitlePrefix(string template, string repo)
    {
        var at = template.IndexOf("{ref}", StringComparison.Ordinal);
        return HarnessTexts.Fill(at < 0 ? template : template[..at], ("repo", repo));
    }
}
