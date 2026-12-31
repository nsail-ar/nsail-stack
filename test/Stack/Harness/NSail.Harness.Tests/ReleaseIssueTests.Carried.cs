// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// What a build carries is walked before its version, whatever way it got there; and what two harnesses, two logins or a
// changed milestone make of the ring it is walked on.
public partial class ReleaseIssueTests
{
    // The open stories of the product whose work the commit holds, by the files each landed and nothing the crew wrote.
    static async Task<List<int>> OpenIn(RingRig rig, string sha)
    {
        var files = (await Shell.Git(rig.Rig.Remote, "ls-tree", "-r", "--name-only", sha)).Split('\n').Select(f => f.Trim()).ToHashSet();
        return [.. rig.Rig.Board.Cards.Where(c => c.Value.ClosedAt is null && !c.Value.Labels.Contains("release") && (c.Value.Labels.Any(l => l is "area:shop" or "area:tienda") || !c.Value.Labels.Contains("area:clinic")))
            .Select(c => c.Key).Where(n => files.Contains($"shop/{n}.txt") || files.Contains($"shop/fix-{n}.txt")).Order()];
    }

    // The release's jobs, each build brought out and walked over the board: the version pressed, null while none is. Nothing is
    // pressed as a version with an open story of the product in it.
    static async Task<string?> Goes(RingRig rig, int jobs = 4)
    {
        var pressed = rig.Rig.Repo.Dispatched;
        for (var i = 0; i < jobs; i++)
        {
            var before = pressed.Count;
            await rig.Rig.Run(Asked());
            if (pressed.Count == before) continue;
            var version = Markers.ReleaseDispatchedOf(rig.Release.Comments.Last(c => Markers.ReleaseDispatchedOf(c.Body) is not null).Body)!.Value.Version!;
            if (!ReleaseVersion.PreRelease($"v{version}"))
            {
                var open = await OpenIn(rig, Pressed(rig.Release));
                Assert.True(open.Count == 0, $"{version} pressed with {string.Join(", ", open)} open in it");
                return version;
            }
            await Out(rig.Rig, $"shop/v{version}");
            await rig.Ship($"shop/v{version}");
        }
        return null;
    }

    // The work of #44, in `shop/44.txt`, on the default branch by a commit of this message, and its PR where it has one.
    static async Task Comes(RingRig rig, string message, string? head = "story/app-44", string stage = Stages.Merged)
    {
        await rig.Rig.Write("shop/44.txt", "work\n");
        var sha = await rig.Rig.Commit(message);
        if (head is not null) rig.Rig.Repo.Merged.Add(new PrRef(144, message.Split('\n')[0], head, DateTimeOffset.UtcNow, "acme/app", sha));
        Stands(rig, stage);
    }

    static void Closed(RingRig rig, int story)
    {
        rig.Rig.Board.Add(story, "another", labels: ["area:shop"]).ClosedAt = DateTimeOffset.UtcNow;
    }

    static MemoryBoard.Card Stands(RingRig rig, string stage, params string[] labels)
    {
        return rig.Rig.Board.Add(44, "a story", stage: stage, labels: ["area:shop", .. labels]);
    }

    // A merge the harness's reading of a build meets no other way than by its PR.
    static void Pinned(RingRig rig, string stage)
    {
        rig.Rig.Repo.Asked = null;
        rig.Rig.LibRepo.Merged.Add(new PrRef(9, "app#44: the part", "lib/app-44", DateTimeOffset.UtcNow, Lib, Nowhere));
        Stands(rig, stage, "area:lib");
    }

    const string Nowhere = "0123456789012345678901234567890123456789";

    // #44 on the default branch in a way of its own; false for one that comes by its own PR, titled for it.
    static async Task<bool> Enters(RingRig rig, string way)
    {
        const string odd = "fix(shop): a price stands on one line (#144)";
        var stage = way.Split(", ") is [.., var last] && Stages.Open.Contains(last) ? last : Stages.Merged;
        switch (stage == way.Split(", ")[^1] ? way[..way.LastIndexOf(", ", StringComparison.Ordinal)] : way)
        {
            case "a title that names no story":
                await Comes(rig, odd, stage: stage);
                return true;
            case "named in its PR's description alone" or "named by its key in its PR's description alone":
                await Comes(rig, odd, "leo/price", stage);
                rig.Rig.Repo.Bodies[144] = $"The price wrapped.\r\n\r\nStory: {(way.Contains("key", StringComparison.Ordinal) ? "app" : "")}#44\r\n";
                return true;
            case "in doubt: landed, and nothing says by what":
                await Comes(rig, odd, "leo/price", stage);
                return true;
            case "in doubt: mentioned while it is built":
                Closed(rig, 43);
                await Comes(rig, "app#43: both (#143)\n\napp#44 too", null, stage);
                return true;
            case "in doubt: in the last version, and mentioned while it is built again" or "in doubt: in the last version, and merged into a branch of no story":
                await rig.Rig.Write("shop/first.txt", "work\n");
                await rig.Rig.Released("shop/v1.2.0", await rig.Rig.Land("app#44: first", 104, 44));
                Closed(rig, 43);
                await Comes(rig, way.Contains("mentioned", StringComparison.Ordinal) ? "app#43: both (#143)\n\napp#44 too" : "Everything of the week (#150)", null, stage);
                if (!way.Contains("mentioned", StringComparison.Ordinal)) rig.Rig.Repo.Merged.Add(new PrRef(144, "app#44: stacked", "story/app-44", DateTimeOffset.UtcNow, "acme/app", Nowhere, "leo/week"));
                return true;
            case "titled for it with no PR":
                await Comes(rig, "app#44: its first part", null, stage);
                return true;
            case "alone in parentheses":
                await Comes(rig, "fix(shop): a price stands on one line (#44) (#144)", "leo/price", stage);
                return true;
            case "a squash's line":
                await Comes(rig, "Merge back release/shop/1.2 (#144)\n\n* app#44: a price stands on one line", null, stage);
                return true;
            case "a line of its own":
                await Comes(rig, $"{odd}\n\nStory: app#44", null, stage);
                return true;
            case "titled for it since the last version":
                await rig.Rig.Write("shop/first.txt", "work\n");
                await rig.Rig.Released("shop/v1.2.0", await rig.Rig.Land("app#44: first", 104, 44));
                await Comes(rig, "app#44: again, by hand", null, stage);
                return true;
            case "after more than a run of git gives back":
                var file = Path.Combine(rig.Rig.Root, "long");
                await File.WriteAllTextAsync(file, "old work\n\n" + string.Join('\n', Enumerable.Range(0, 30_000).Select(i => $"line {i} of a long history, forty characters")));
                await Shell.Git(rig.Rig.Seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-F", file);
                await Comes(rig, "app#44: by hand", null, stage);
                return true;
            case "merged into another's branch":
                await Shell.Git(rig.Rig.Seed, "checkout", "-q", "-b", "side");
                await rig.Rig.Write("shop/44.txt", "work\n");
                var side = await rig.Rig.Commit("app#44: stacked (#144)", "story/app-43");
                await Shell.Git(rig.Rig.Seed, "checkout", "-q", "main");
                rig.Rig.Repo.Merged.Add(new PrRef(144, "app#44: stacked", "story/app-44", DateTimeOffset.UtcNow, "acme/app", side, "story/app-43"));
                await rig.Rig.Write("shop/44.txt", "work\n");
                await rig.Rig.Land("app#43: both", 143, 43);
                Closed(rig, 43);
                Stands(rig, stage);
                return true;
            case "merged into a branch that a PR of no story took in":
                rig.Rig.Repo.Merged.Add(new PrRef(145, "app#44: stacked", "story/app-44", DateTimeOffset.UtcNow, "acme/app", Nowhere, "leo/week"));
                await Comes(rig, "Everything of the week (#144)", "leo/week", stage);
                return true;
            case "in doubt: merged into a branch of no story":
                await Comes(rig, "Everything of the week (#150)", null, stage);
                rig.Rig.Repo.Merged.Add(new PrRef(144, "app#44: stacked", "story/app-44", DateTimeOffset.UtcNow, "acme/app", Nowhere, "leo/week"));
                return true;
            case "in doubt: a merge git does not read":
                await Comes(rig, odd, null, stage);
                rig.Rig.Repo.Merged.Add(new PrRef(144, "app#44: x", "story/app-44", DateTimeOffset.UtcNow, "acme/app", Nowhere));
                return true;
            case "by the pin" or "by the pin, named in its PR's description alone" or "in doubt: a pin that does not read" or "in doubt: a pin whose file is not there" or "in doubt: a pinned repository that does not know the commit":
                await rig.Rig.Write("shop/44.txt", "work\n");
                await rig.Rig.Write(Pin, way.Contains("not read", StringComparison.Ordinal) ? "<V2>1.0.1</V2>\n" : way.Contains("not there", StringComparison.Ordinal) ? null : "<V>1.0.1</V>\n");
                await rig.Rig.Commit("lib: v1.0.1 (#147)");
                Pinned(rig, stage);
                if (way.Contains("description", StringComparison.Ordinal))
                {
                    rig.Rig.LibRepo.Merged[^1] = rig.Rig.LibRepo.Merged[^1] with { Title = "the part", Head = "leo/part" };
                    rig.Rig.LibRepo.Bodies[9] = "Story: app#44";
                }
                if (way.Contains("does not know", StringComparison.Ordinal)) rig.Rig.LibRepo.Knows = _ => null;
                return true;
            case "reverted since":
                await Lands(rig.Rig, 44);
                await rig.Rig.Write("shop/44.txt", null);
                await rig.Rig.Commit("app#5: revert 12345678 on main (#170)");
                Closed(rig, 5);
                rig.Rig.Board.Cards[44].Stage = stage;
                return true;
            case "a story with a story of its own":
                await Lands(rig.Rig, 44);
                Closed(rig, 48);
                rig.Rig.Board.Cards[44].Children.Add(48);
                return true;
            case "another product's area and this one's label":
                rig.Rig.Options.Products["shop"].Labels = ["area:shop", "area:tienda"];
                await Lands(rig.Rig, 44);
                rig.Rig.Board.Cards[44].Labels = ["area:tienda", "area:clinic"];
                return true;
        }
        return false;
    }

    // No version goes out with an open story of its product in it that nobody walked, whatever way the story got in. One the
    // reading cannot tell of is in doubt: it holds the version too, and the issue says so once.
    [TheoryOn("linux")]
    [InlineData("a title that names no story, Ready", "1.3.0", 44)]
    [InlineData("a title that names no story, In-Progress", "1.3.0", 44)]
    [InlineData("a title that names no story, Analyze", "1.3.0", 44)]
    [InlineData("named in its PR's description alone, In-Progress", "1.3.0", 44)]
    [InlineData("named in its PR's description alone, Merged", "1.3.0", 44)]
    [InlineData("named by its key in its PR's description alone, Backlog", "1.3.0", 44)]
    [InlineData("by the pin, named in its PR's description alone, In-Progress", "1.3.0", 44)]
    [InlineData("merged into a branch that a PR of no story took in, In-Progress", "1.3.0", 44)]
    [InlineData("in doubt: landed, and nothing says by what, Merged", "1.3.0", 44)]
    [InlineData("in doubt: landed, and nothing says by what, Released", "1.3.0", 44)]
    [InlineData("in doubt: landed, and nothing says by what, QA", "1.3.0", 44)]
    [InlineData("in doubt: mentioned while it is built, In-Progress", "1.3.0", 44)]
    [InlineData("in doubt: in the last version, and mentioned while it is built again, In-Progress", "1.3.0", 44)]
    [InlineData("in doubt: in the last version, and merged into a branch of no story, In-Progress", "1.3.0", 44)]
    [InlineData("titled for it with no PR, Backlog", "1.3.0", 44)]
    [InlineData("alone in parentheses, Ready", "1.3.0", 44)]
    [InlineData("a squash's line, Ready", "1.3.0", 44)]
    [InlineData("a line of its own, Ready", "1.3.0", 44)]
    [InlineData("titled for it since the last version, In-Progress", "1.3.0", 44)]
    [InlineData("after more than a run of git gives back, In-Progress", "1.3.0", 44)]
    [InlineData("merged into another's branch, Merged", "1.3.0", 44)]
    [InlineData("in doubt: merged into a branch of no story, Merged", "1.3.0", 44)]
    [InlineData("in doubt: a merge git does not read, Merged", "1.3.0", 44)]
    [InlineData("by the pin, Merged", "1.3.0", 44)]
    [InlineData("by the pin, In-Progress", "1.3.0", 44)]
    [InlineData("in doubt: a pin that does not read, Merged", "1.3.0", 44)]
    [InlineData("in doubt: a pin whose file is not there, Merged", "1.3.0", 44)]
    [InlineData("in doubt: a pinned repository that does not know the commit, Merged", "1.3.0", 44)]
    [InlineData("reverted since, Ready", "1.3.0", 44)]
    [InlineData("a story with a story of its own", "1.3.0", 44)]
    [InlineData("another product's area and this one's label", "1.3.0", 44)]
    [InlineData("milestone changed before a build", "1.4.0", 41)]
    [InlineData("milestone changed after a build", "1.4.0", 41)]
    [InlineData("milestone changed twice", "1.5.0", 41, 45, 46)]
    [InlineData("milestone changed and back", "1.3.0", 41, 44)]
    [InlineData("milestone renamed", "1.4.0", 41)]
    [InlineData("the release's own closed by hand", "1.3.0", 44)]
    [InlineData("no milestone", "1.3.0", 44)]
    [InlineData("a sprint's milestone", "1.3.0", 44)]
    [InlineData("another version's milestone", "1.3.0", 44)]
    [InlineData("a later patch on the line", "1.3.0", 50)]
    [InlineData("landed on the line after the last build", "1.3.0", 50)]
    [InlineData("two products", "1.3.0", 44)]
    [InlineData("no product", "1.3.0", 44)]
    [InlineData("in progress again", "1.3.0", 44)]
    [InlineData("another product's alone", "1.3.0")]
    public async Task NoVersionIsPublishedWithAnOpenStoryNobodyWalkedInIt(string way, string version, params int[] holds)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        var entered = await Enters(rig, way);
        if (!entered) await Lands(rig.Rig, 44);
        var issue = Issue(rig.Rig, M13, scope: 41);
        var fourth = board.Cards[44];
        void Close(int n)
        {
            board.Cards[n].ClosedAt = DateTimeOffset.UtcNow;
        }
        if (entered) Close(41);
        switch (way)
        {
            case "milestone changed before a build":
                Close(44);
                issue.Milestone = fourth.Milestone = board.Titled(M14).Number;
                break;
            case "milestone changed after a build":
                Close(44);
                await rig.Builds(Rc1);
                issue.Milestone = fourth.Milestone = board.Titled(M14).Number;
                break;
            case "milestone changed twice":
                Close(44);
                await rig.Builds(Rc1);
                await Lands(rig.Rig, 45);
                issue.Milestone = board.Cards[45].Milestone = board.Titled(M14).Number;
                Assert.Null(await Goes(rig, 2));
                await Lands(rig.Rig, 46);
                issue.Milestone = board.Cards[46].Milestone = board.Titled("shop/v1.5").Number;
                break;
            case "milestone changed and back":
                await rig.Builds(Rc1);
                var worn = issue.Milestone;
                issue.Milestone = fourth.Milestone = board.Titled(M14).Number;
                Assert.Null(await Goes(rig, 2));
                issue.Milestone = worn;
                break;
            case "milestone renamed":
                Close(44);
                await rig.Builds(Rc1);
                board.Plans[issue.Milestone!.Value] = board.Plans[issue.Milestone.Value] with { Title = M14 };
                break;
            case "the release's own closed by hand" or "no milestone":
                Close(41);
                break;
            case "a sprint's milestone":
                Close(41);
                fourth.Milestone = board.Titled("Sprint 12").Number;
                break;
            case "another version's milestone":
                Close(41);
                fourth.Milestone = board.Titled(M14).Number;
                break;
            case "a later patch on the line" or "landed on the line after the last build":
                Close(44);
                await rig.Builds(Rc1);
                Close(41);
                await FixedOnTheLine(rig.Rig, 50, line: Line13);
                if (way.StartsWith("a later", StringComparison.Ordinal)) board.Cards[50].Milestone = board.Titled("shop/v1.3.1").Number;
                break;
            case "two products":
                Close(41);
                fourth.Labels = ["area:shop", "area:clinic"];
                break;
            case "no product":
                Close(41);
                fourth.Labels = [];
                break;
            case "in progress again":
                Close(41);
                fourth.Stage = Stages.InProgress;
                break;
            case "another product's alone":
                Close(41);
                fourth.Labels = ["area:clinic"];
                break;
        }
        var milestones = holds.ToDictionary(n => n, n => board.Cards[n].Milestone);

        var first = await Goes(rig);

        Assert.Equal(holds.Length == 0 ? version : null, first);
        if (holds.Length == 0) return;
        Assert.False(issue.Labels.Contains(Labels.Hand), issue.Comments[^1].Body);
        var walked = (await rig.Tree()).Unwalked((await board.Stories()).Single(i => i.Number == 7)).Select(s => s.Number).Order();
        var doubt = way.StartsWith("in doubt", StringComparison.Ordinal);
        Assert.Equal(doubt ? [] : holds, walked);
        Assert.Equal(doubt ? 1 : 0, issue.Comments.Count(c => c.Body.Contains(Markers.BuildUnsure(Rc1, [44]), StringComparison.Ordinal)));
        // What was planned for a version keeps its milestone.
        Assert.All(milestones.Where(m => m.Value is not null), m => Assert.Equal(m.Value, board.Cards[m.Key].Milestone));
        foreach (var n in holds) Close(n);
        Assert.Equal(version, await Goes(rig));
    }

    // A story only mentioned and never started holds nothing: a commit names many it is not of.
    [FactOn("linux")]
    public async Task AStoryOnlyMentionedThatNobodyWorksHoldsNoVersion()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        Issue(rig.Rig, M13, scope: 41);
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        Closed(rig, 43);
        await rig.Rig.Commit("app#43: both (#143)\n\nWhat app#44 asks for is not here.");
        Stands(rig, Stages.Backlog);

        Assert.Equal("1.3.0", await Goes(rig));
    }

    // What cannot be read holds the version and is said once with what it was; it is asked again, and goes by what it answers.
    [TheoryOn("linux")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ABuildThatCannotBeReadIsSaidOnceAndAskedAgain(bool down, bool holds)
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        Pinned(rig, down ? Stages.InProgress : Stages.Merged);
        await rig.Rig.Write(Pin, "<V>1.0.1</V>\n");
        await rig.Rig.Commit("lib: v1.0.1 (#147)");
        rig.Rig.LibRepo.Knows = _ => down ? throw new ProviderException("the code host is down", 503) : null;
        await rig.Builds(Rc1);

        var outcomes = new[] { await rig.Rig.Run(Asked()), await rig.Rig.Run(Asked()) };

        Assert.All(outcomes, o => Assert.Contains(down ? "what it carries could not be read" : "it cannot be told whether it carries #44", o.Summary));
        Assert.All(outcomes, o => Assert.True(o is { Idle: true, Failed: false }, o.Summary));
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Contains(down ? "- what it carries could not be read (the code host is down)" : $"- #44: its PR {Lib}#9 comes in by the pin, and {Lib} does not answer for `v1.0.1` and `01234567`", Said(issue));
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.BuildUnsure(Rc1, [down ? 0 : 44]), StringComparison.Ordinal));
        rig.Rig.LibRepo.Knows = at => holds && at == "v1.0.1";
        await rig.Rig.Run(Asked());
        Assert.Equal(holds ? 1 : 2, rig.Rig.Repo.Dispatched.Count);
        if (holds) Assert.Contains(Markers.BuildShipped(Rc1, [44]), Said(issue));
    }

    // A landed story nothing ties to a commit is said with the two things that settle it, and naming its PR is one of them.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALandedStoryNoPrLinksToIsHeldUntilItsCommitIsNamedOrItIsClosed(bool named)
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        await Enters(rig, "in doubt: landed, and nothing says by what");
        var issue = Issue(rig.Rig, M13, scope: 41);
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Builds(Rc1);
        await rig.Rig.Run(Asked());
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Contains("- #44: it stands in Merged, and no merged PR links to it nor did an analysis name its commit. It is held until a person names its commit — its merged PR titled `app#44: …` — or closes it.", Said(issue));

        if (named) rig.Rig.Repo.Merged[^1] = rig.Rig.Repo.Merged[^1] with { Title = "app#44: a price", Head = "story/app-44" };
        else rig.Rig.Board.Cards[44].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Run(Asked());

        Assert.Equal(named ? 1 : 2, rig.Rig.Repo.Dispatched.Count);
        if (named) Assert.Contains(Markers.BuildShipped(Rc1, [44]), Said(issue));
    }

    // A merged PR of the build that nothing places on a story is said once, so a person sees what goes out unwalked, and
    // holds nothing. The number of another PR in a title is no story's.
    [FactOn("linux")]
    public async Task TheMergedPrsOfNoStoryInABuildAreSaidOnceAndHoldNothing()
    {
        using var rig = await RingedRig();
        var repo = rig.Rig.Repo;
        await Lands(rig.Rig, 41);
        Closed(rig, 43);
        async Task Pr(int number, string title, string body = "")
        {
            repo.Merged.Add(new PrRef(number, title, "leo/x", DateTimeOffset.UtcNow, "acme/app", await rig.Rig.Commit($"{title} (#{number})")));
            repo.Bodies[number] = body;
        }
        await Pr(150, "docs(shop): the guide");
        await Pr(151, "fix(shop): a price", "Story: #43");
        await Pr(152, "fix(shop): a price (#43)");
        await Pr(153, "docs(shop): the guide again (#150)");
        repo.Merged.Add(new PrRef(154, "docs(shop): on no branch of the build", "leo/y", DateTimeOffset.UtcNow, "acme/app", Nowhere));
        var issue = Issue(rig.Rig, M13, scope: 41);
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;

        Assert.Equal("1.3.0", await Goes(rig));

        var said = Assert.Single(issue.Comments, c => c.Body.Contains("of no story", StringComparison.Ordinal)).Body;
        Assert.Contains($"In this build, of no story: `{Rc1}` holds these merged PRs", said);
        Assert.Contains("\n\n- acme/app#150\n- acme/app#153\n\n", said);
        Assert.Contains(Markers.BuildStrays([150, 153]), said);
        // The next build says the ones it brings alone.
        PrRef[] strays = [.. repo.Merged.Where(pr => pr.Number is 150 or 153 or 154)];
        await BuildCarries.SayStrays(rig.Rig.Ctx, 7, Rc2, strays, CancellationToken.None);
        await BuildCarries.SayStrays(rig.Rig.Ctx, 7, Rc2, strays, CancellationToken.None);
        Assert.Equal([150, 153, 154], issue.Comments.SelectMany(c => Markers.BuildStraysOf(c.Body)));
    }

    // The line of a PR's description that says whose it is.
    [Theory]
    [InlineData("Story: #44", "44")]
    [InlineData("x\r\nStory: app#44\r\ny", "44")]
    [InlineData("- **Story:** #44", "44")]
    [InlineData("Story: #44, #45 and app#46.", "44 45 46")]
    [InlineData("The story: #44", "")]
    [InlineData("Story: #44 asks for more than this", "")]
    [InlineData("History: #44", "")]
    public void APrsDescriptionSaysItsStoriesOnALineOfItsOwn(string body, string stories)
    {
        Assert.Equal(stories, string.Join(' ', BuildCarries.Told(body, "app", true).Order()));
        Assert.DoesNotContain(45, BuildCarries.Told(body, "app", false));
    }

    // The ship of a build and the job of its version read the same last version, by the prefix the product's tags have.
    [FactOn("linux")]
    public async Task ABuildOfAProductWithAPrefixOfItsOwnCarriesWhatLandedSinceItsLastVersion()
    {
        const string rc = "store/v1.3.0-rc.1";
        using var rig = await RingedRig();
        rig.Rig.Options.Workers["release"].TagPrefix = "store/";
        await rig.Rig.Released("store/v1.2.0", await Lands(rig.Rig, 41));
        rig.Rig.Board.Cards[41].Stage = Stages.Released;
        await Lands(rig.Rig, 45);
        var issue = Issue(rig.Rig, "store/v1.3", scope: 45);

        var said = await rig.Builds(rc);
        Assert.True(Said(issue).Contains(Markers.BuildShipped(rc, [45])), $"{said}; {(await rig.Ship(rc)).Summary}; {Said(issue)}");
        rig.Rig.Board.Cards[45].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Run(Asked());

        Assert.Contains(Markers.BuildShipped(rc, [45]), Said(issue));
        Assert.Contains("version = 1.3.0 }", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // A story its build carries and no worker takes from where it stands is said on the release, once.
    [Theory]
    [InlineData(Stages.Backlog, false, true)]
    [InlineData("-", false, true)]
    [InlineData(Stages.Ready, true, true)]
    [InlineData(Stages.Ready, false, false)]
    [InlineData(Stages.Qa, false, false)]
    public async Task AReleaseHeldByAStoryNobodyTakesSaysItOnce(string stage, bool parent, bool says)
    {
        using var rig = await ToWalk();
        var board = rig.Rig.Board;
        board.Cards[3].Stage = stage;
        if (parent)
        {
            Closed(rig, 48);
            board.Cards[3].Children.Add(48);
        }

        var words = (await rig.Tree()).Words(rig.Rig.Options.Texts);

        Assert.Equal(says ? [(7, Markers.BuildWaits(3))] : [], words.Select(w => (w.Release, w.Marker)));
        if (says) Assert.Contains($"The version waits for #3, which `{Rc1}` carries and which stands in {(stage == "-" ? "no column" : stage)}, where no worker takes it.", words[0].Text);
    }

    // The work of a story that its build carries landed again on the default branch, and the story is planned for another
    // version: leaving a milestone is no way out, and the ones the issue names are.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoryOfAnotherVersionThatLandsAgainOffTheLineIsToldTheWaysOutThereAre(bool merged)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 44);
        var issue = Issue(rig.Rig, M13, scope: 41);
        board.Cards[44].Milestone = board.Titled("shop/v1.4").Number;
        await rig.Builds(Rc1);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Write("shop/44b.txt", "again\n");
        await rig.Rig.Land("app#44: again", 244, 44);
        board.Cards[44].Stage = Stages.Merged;

        var outcome = await rig.Rig.Run(Asked());

        Assert.True(outcome.Failed, outcome.Summary);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains($"`{Line13}` does not hold the work of #44", Said(issue));
        Assert.Contains($"by a PR into `{Line13}` titled `app#44: …`, or, for #44, a person closes it, where what `{Rc1}` carries of it may be published as it is", Said(issue));
        Assert.DoesNotContain("leaves its milestone", Said(issue));
        if (merged) await FixedOnTheLine(rig.Rig, 44, line: Line13);
        else board.Cards[44].ClosedAt = DateTimeOffset.UtcNow;
        issue.Labels.Remove(Labels.Hand);
        await rig.Rig.Run(Asked());
        Assert.Contains($"version = 1.3.0{(merged ? "-rc.2" : "")} }}", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // With no Ring anywhere, a release issue whose thread does not read is left alone for the pass, which goes on.
    [Fact]
    public async Task AReleaseWhoseThreadDoesNotReadIsLeftAloneForThePass()
    {
        using var rig = await Built();
        var (o, board) = (rig.Rig.Options, rig.Rig.Board);
        o.Products["shop"].Ring = null;
        rig.Release.Stage = Stages.Ready;
        Issue(rig.Rig, M14, n: 8);
        var reader = new SnapshotReader(board, new RepositorySet([(rig.Rig.Repo, o.Repositories[0]), (rig.Rig.LibRepo, o.Repositories[1])]), rig.Locks, o);
        var issues = await board.Stories();
        board.Unreadable.Add(8);
        var unread = new List<string>();

        var elsewhere = await reader.ReadWalkedElsewhere(issues, unread: unread);

        Assert.Equal([7, 8], elsewhere.Order());
        Assert.StartsWith("#8: whether it has a build published for its walk could not be read", Assert.Single(unread));
        board.Unreadable.Clear();
        Assert.Equal([7], await reader.ReadWalkedElsewhere(issues));
    }

    // What a commit says it is of, and what it only mentions.
    [Theory]
    [InlineData("app#44: a price (#144)", "44 144")]
    [InlineData("fix(shop): a price (#44) (#144)", "44 144")]
    [InlineData("fix(shop): a price (app#44) (#144)", "44 144")]
    [InlineData("fix(shop): red since app#44 (#144)", "144")]
    [InlineData("fix(shop), app#44: a price", "44")]
    [InlineData("Merge back (#9)\n\n* app#44: a price\n* another (#45)", "9 44 45")]
    [InlineData("A price\n\napp#44\n", "44")]
    [InlineData("A price\n\napp#44. It stands on one line.", "44")]
    [InlineData("A price\n\nStory: #44\nCloses app#45", "44 45")]
    [InlineData("A price\n\nWhat app#44 asks for is not here (#45), after app#46: no.", "")]
    [InlineData("A price\n\napp#44 asks for more", "")]
    public void ACommitSaysWhichStoriesItIsOf(string text, string stories)
    {
        Assert.Equal(stories, string.Join(' ', BuildCarries.Claims(text, "app", true).Order()));
        Assert.DoesNotContain(144, BuildCarries.Claims(text, "app", false));
    }

    // What the last published version holds is no later build's to walk; one tagged and never published reached nobody.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABuildCarriesWhatLandedSinceTheLastVersionPublished(bool published)
    {
        using var rig = await RingedRig();
        var before = await Lands(rig.Rig, 41);
        await rig.Rig.Released("shop/v1.2.0", before);
        if (!published) rig.Rig.Repo.Newest = null;
        rig.Rig.Board.Cards[41].Stage = Stages.Released;
        await Lands(rig.Rig, 45);
        var issue = Issue(rig.Rig, M13, scope: 45);

        await rig.Builds(Rc1);

        Assert.Contains(Markers.BuildShipped(Rc1, published ? [45] : [41, 45]), Said(issue));
    }

    // One the build's ship did not name is found by the version's own job: said, walked from there on, and nothing published.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVersionWhoseBuildCarriesAStoryItsShipDidNotNameWaitsForItsWalk(bool onTest)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 44);
        var issue = Issue(rig.Rig, M13, scope: 41);
        board.Cards[41].ClosedAt = board.Cards[44].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Builds(Rc1);
        var word = issue.Comments.FindIndex(c => Markers.BuildShippedOf(c.Body) is not null);
        issue.Comments[word] = issue.Comments[word] with { Body = $"Shipped.\n{Markers.BuildShipped(Rc1, [41])}" };
        (board.Cards[44].ClosedAt, board.Cards[44].Stage, board.Cards[44].Milestone) = (null, Stages.Merged, board.Titled(M14).Number);
        if (onTest) board.Cards[44].Labels.Add(Labels.WalkOnTest);

        var outcome = await rig.Rig.Run(Asked());
        var said = issue.Comments.Count;
        var again = await rig.Rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(onTest ? 2 : 1, rig.Rig.Repo.Dispatched.Count);
        if (onTest) return;
        Assert.Contains("carries #44, open and not walked", outcome.Summary);
        Assert.Contains($"`shop/v1.3.0` is not published: `{Rc1}` carries #44, open and not walked on this version's build", Said(issue));
        Assert.Contains(Markers.BuildShipped(Rc1, [44]), Said(issue));
        Assert.Equal(Stages.Released, board.Cards[44].Stage);
        Assert.True(again.Idle, again.Summary);
        Assert.Equal(said, issue.Comments.Count);
        Assert.Equal(7, (await rig.Tree()).ReleaseOf((await board.Stories()).Single(i => i.Number == 44))?.Number);
    }

    // With a ring the line is there before its version is out: a later patch's story starts once every lower version is.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void AStoryOfALaterPatchWaitsForEveryLowerVersionOfItsLine(bool ringed, bool published, bool waits)
    {
        var rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase);
        if (ringed) rings["shop"] = new RingOptions();
        var board = new Fixture().Story(3, "QA", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release).Wears(7, M13).Story(50, "Ready", "area:shop").Wears(50, "shop/v1.3.1").Build();
        if (published) board = board with { PublishedReleases = new HashSet<int> { 7 }, Published = [new Release("shop/v1.3.0", DateTimeOffset.UtcNow)] };
        else if (ringed) board = board with { Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [new ReleaseBuild(Rc1, "abcdef1234567890", DateTimeOffset.UtcNow) { Shipped = [3] }] } } };

        var plan = SampleWorkers.Plan(board, Asking with { Rings = rings });

        Assert.Equal(!waits, Built(plan, 50));
        Assert.Equal(waits, plan.Notes.Any(n => n == "#50 waits: its milestone `shop/v1.3.1` is a later patch of a line whose 1.3.0 (#7) is not published yet"));
    }

    // A harness that goes on running, with a login of its own where one is named: what a pass of it does with the rings.
    static Func<Task<string>> Passing(RingRig rig, string machine, string? login = null)
    {
        var (o, board) = (rig.Rig.Options, rig.Rig.Board);
        Func<CancellationToken, Task<string>> name = login is null ? rig.Rig.Repo.Login : _ => Task.FromResult(login);
        var markers = new Markers(o.ReviewMarker, o.MarkerAuthors);
        var rings = new ReleaseRings(board, rig.Locks, rig.Ops.Client(o.Ops, time: rig.Clock), markers, name, o, NullLogger.Instance, rig.Clock);
        return async () =>
        {
            var actor = board.Actor;
            if (login is not null) board.Actor = login;
            var issues = await board.Stories();
            var tree = new ReleaseIssues(issues, o.Board.ReleaseLabel, ReleaseIssues.Products(o), new HashSet<int>(), i => ReleaseJob.IsSuiteRed(o, i.Title))
            {
                Prefixes = ReleaseIssues.PrefixesOf(o.Workers.Values.Where(w => w.Type == "Release")),
                Milestones = await board.Milestones(),
                Rings = ReleaseIssues.RingsOf(o),
                Runs = await ReleaseRun.All(board, o, markers, name, issues, CancellationToken.None),
            };
            board.Clock = rig.Clock.GetUtcNow();
            var notes = await rings.Keep(tree.Ringed(), new LockHolder(machine, "rings", "Rings", rig.Clock.GetUtcNow(), machine), CancellationToken.None);
            (board.Clock, board.Actor) = (null, actor);
            return string.Join("\n", notes);
        };
    }

    // Release #7 with a story of its build to walk, and every login of the fleet known to the others.
    static async Task<RingRig> ToWalk()
    {
        var rig = await Walked();
        rig.Rig.Board.Cards[3].ClosedAt = null;
        rig.Rig.Options.MarkerAuthors = [.. rig.Rig.Options.MarkerAuthors, "second", await rig.Rig.Repo.Login(CancellationToken.None)];
        return rig;
    }

    static void Walking(RingRig rig, int story)
    {
        rig.Locks.Held[$"{story}"] = new LockHolder("walker", "j", nameof(WorkKind.Qa), rig.Clock.GetUtcNow(), "w");
    }

    // The bound is a walk's own: one that starts under the same name a day after the one this harness saw is waited for as long.
    [Fact]
    public async Task AWalkIsWaitedForAsLongWhateverAnEarlierOneTook()
    {
        using var rig = await ToWalk();
        var (one, other) = (Passing(rig, "a"), Passing(rig, "b"));
        Walking(rig, 3);
        await rig.Says(Rc2);
        Assert.Contains("waits for the walk of #3", await one());
        rig.Locks.Held.Remove("3");
        await other();
        rig.Ops.Land(7);
        await other();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        Walking(rig, 3);
        await rig.Says("shop/v1.3.0-rc.3");

        var note = await one();

        Assert.Contains("waits for the walk of #3", note);
        Assert.Equal("update shop/7 1.3.0-rc.2", rig.Ops.Filed[^1]);
    }

    // The ring of the version its milestone named before is not removed for the next one's under a walk of what that one brought.
    [Fact]
    public async Task ARingMadeAnewForAnotherVersionWaitsForTheWalkOfWhatTheFirstOneBrought()
    {
        using var rig = await ToWalk();
        Walking(rig, 3);
        rig.Release.Milestone = rig.Rig.Board.Titled(M14).Number;
        rig.Rig.Board.Add(4, "of 1.4", stage: Stages.Released, labels: ["area:shop"]).Milestone = rig.Release.Milestone;
        await rig.Says("shop/v1.4.0-rc.1");

        var note = await rig.Pass();
        Assert.Contains("waits for the walk of #3", note);
        Assert.Single(rig.Ops.Filed);
        rig.Locks.Held.Remove("3");
        await rig.Pass();

        Assert.Equal("remove shop/7", rig.Ops.Filed[^1]);
    }

    // What another login of the fleet said of the ring is where it stands: no update under the walk that runs on it, and no hand
    // for a build that ran and whose telemetry stops for a moment.
    [Fact]
    public async Task ARingAnotherLoginSaidIsUpIsUpForEveryHarness()
    {
        using var rig = await ToWalk();
        var second = Passing(rig, "b", "second");
        rig.Clock.Advance(TimeSpan.FromHours(3));
        rig.Ops.Land(7, state: "NoRecords", reason: "the store did not answer");
        await second();
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
        Assert.Equal("asked up", rig.Words);
        Walking(rig, 3);
        await rig.Says(Rc2);

        var note = await second();

        Assert.Contains("waits for the walk of #3", note);
        Assert.Single(rig.Ops.Filed);
    }

    // The walker's user and password go only where this harness's own login said: another's word takes no walk until this one
    // read the address from Ops and said its own, once.
    [FactOn("linux")]
    public async Task AHarnessWalksOnARingOnlyOnceItSaidItsAddressItself()
    {
        using var rig = await ToWalk();
        await rig.Rig.Start();
        var second = Passing(rig, "b", "second");
        var first = rig.Release.Comments.FindIndex(c => Markers.ReleaseRingOf(c.Body) is not null);
        var own = rig.Release.Comments[first];
        rig.Release.Comments[first] = own with { Author = "second" };

        Assert.Null(await rig.WalkedAt());
        for (var i = 0; i < 3; i++)
        {
            await second();
            await rig.Pass();
        }

        Assert.Equal("asked up up", rig.Words);
        Assert.Equal(await rig.Rig.Repo.Login(CancellationToken.None), rig.Release.Comments[^1].Author);
        Assert.Equal(RingUrl, (await rig.WalkedAt())?.Url);
    }

    // The version's tag stood and its job died before saying it; the milestone changed since. It is said, and stamped by what
    // its build was cut under — but not where another release issue built that version.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVersionTaggedAndNotSaidIsSaidWhateverTheMilestoneIsSince(bool anothers)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 45);
        var issue = Issue(rig.Rig, M13, scope: 41);
        var built = await rig.Builds(Rc1);
        var first = issue.Milestone!.Value;
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var token = Path.Combine(rig.Rig.Root, "token");
        await File.WriteAllTextAsync(token, "s3cret\n");
        rig.Rig.Options.Registry = new RegistryOptions { User = "acme-bot", TokenFile = token };
        rig.Rig.Options.Workers["release"].Image = new ImageOptions();
        await rig.Rig.Released("shop/v1.3.0", built);
        issue.Milestone = board.Cards[45].Milestone = board.Titled(M14).Number;
        if (anothers)
        {
            Issue(rig.Rig, M13, n: 8, stage: Stages.InProgress);
            await board.Comment(8, $"Built.\n{Markers.ReleaseBuilt("shop/v1.3.0-rc.2", built)}");
        }

        await rig.Rig.Run(Asked());

        Assert.Equal(!anothers, Said(issue).Contains(Markers.ReleaseTag("shop/v1.3.0"), StringComparison.Ordinal));
        if (!anothers) Assert.Equal(first, issue.Comments.Select(c => Markers.ReleaseMilestoneOf(c.Body)).Last(m => m is not null));
    }

    // The days a release was held are none its ring waited: let go, it says what the ring waits for two hours later.
    [Fact]
    public async Task TheTimeAReleaseIsHeldIsNoneItsRingWaited()
    {
        using var rig = await Built();
        var board = rig.Rig.Board;
        board.Clock = rig.Clock.GetUtcNow();
        await board.AddLabels(7, Labels.Hand);
        rig.Clock.Advance(TimeSpan.FromDays(3));
        await rig.Pass();
        board.Clock = rig.Clock.GetUtcNow();
        await board.RemoveLabel(7, Labels.Hand);
        rig.Ops.Down = HttpStatusCode.BadGateway;

        await rig.Pass();
        Assert.Equal("", rig.Words);
        rig.Clock.Advance(ReleaseRings.Long);
        await rig.Pass();

        Assert.Equal("waits", rig.Words);
    }

    // A ring nobody wants whose removal keeps failing is asked for less and less often, and its closed issue says so once.
    [Fact]
    public async Task ARemovalThatKeepsFailingOnAClosedReleaseIsAskedForRarelyAndSaidOnce()
    {
        using var rig = await Walked();
        rig.Same = true;
        rig.Release.ClosedAt = DateTimeOffset.UtcNow;
        var asked = new List<int>();
        for (var hour = 0; hour < 24; hour++)
        {
            var before = rig.Ops.Filed.Count;
            for (var i = 0; i < 12; i++)
            {
                await rig.Pass();
                if (rig.Ops.Of(7).State == "Waiting") rig.Ops.Fail(7, "the disk is busy");
                rig.Clock.Advance(TimeSpan.FromMinutes(5));
            }
            asked.Add(rig.Ops.Filed.Count - before);
        }

        Assert.InRange(asked[0], 3, 5);
        Assert.InRange(asked.Skip(6).Sum(), 3, 6);
        var said = Assert.Single(rig.Release.Comments, c => c.Body.Contains(Markers.RingStays, StringComparison.Ordinal));
        Assert.Contains("the disk is busy", said.Body);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
        rig.Clock.Advance(ReleaseRings.Rarely);
        await rig.Pass();
        Assert.Single(rig.Release.Comments, c => c.Body.Contains(Markers.RingStays, StringComparison.Ordinal));
        rig.Ops.Land(7);
        rig.Clock.Advance(ReleaseRings.Rarely);
        await rig.Pass();
        Assert.Empty(rig.Ops.Rings);
        Assert.DoesNotContain("ring-shop-7", rig.Locks.Held.Keys);
    }
}
