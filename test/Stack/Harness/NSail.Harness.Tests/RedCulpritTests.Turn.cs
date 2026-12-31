// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// The two hours and the halving as steps of the red's release job: the culprit reverted by the red's own PR
// onto main, proved, landed and carried as any fix; one that moves a pin never.
public sealed partial class RedCulpritTests
{
    const string Branch = "release/shop/20261222";

    static readonly TimeSpan Past = TimeSpan.FromHours(3);

    // Main broken by its second commit of three, the release branch at the third.
    static async Task<(string Culprit, string Tip)> Broken(RedRig rig, TimeSpan age, bool branch = true)
    {
        await rig.Start();
        await rig.Write("shop/before.txt", "before");
        await rig.Commit("feat(shop): before (#39)");
        var culprit = await rig.Break();
        await rig.Write("shop/later.txt", "later");
        var tip = await rig.Commit("feat(shop): later (#41)");
        if (branch) await rig.Push(tip, Branch);
        rig.Red(tip, age);
        return (culprit, tip);
    }

    [TheoryOn("linux")]
    // The analysis named the culprit, or none did and the commits are halved; a builder's PR red at the cap is replaced.
    [InlineData("named")]
    [InlineData("unsorted")]
    [InlineData("a red PR")]
    public async Task TwoHoursWithNoFixOnMainRevertTheCulpritByAPrOntoMainWhichIsCarriedAndCut(string state)
    {
        using var rig = new RedRig();
        var (culprit, tip) = await Broken(rig, Past);
        rig.Board.Cards[5].Stage = Stages.Ready;
        if (state != "unsorted") await rig.Say(Sorted(RedTriage.Complex, culprit));
        if (state == "a red PR")
        {
            var pr = await rig.Repo.CreatePr("story/app-5", "app#5: a try", "");
            await rig.Push(tip, "story/app-5");
            await rig.Repo.Comment(pr, Markers.Gate(false, tip, tip));
        }

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Contains("release-shop.yml dispatched", outcome.Summary);
        // By the red's own PR, never pushed there; nobody built or read it.
        Assert.Single(rig.Repo.Merged);
        Assert.All(rig.Repo.Onto, o => Assert.True(o is null or "main"));
        Assert.Empty(rig.Seats.Took);
        Assert.Equal("1", await rig.At("main", "shop/price.txt"));
        Assert.Equal("later", await rig.At("main", "shop/later.txt"));
        Assert.Equal("1", await rig.At(Branch, "shop/price.txt"));
        Assert.Single(rig.Board.Cards[5].Comments, c => c.Body.Contains(Markers.Capped, StringComparison.Ordinal));
        Assert.DoesNotContain(Labels.Hand, rig.Board.Cards[5].Labels);
        // The fix is proved on main as any other: its named test and the gate's own, once.
        Assert.Equal(1, rig.Gates);
    }

    // Before its two hours a PR of the red's own that is red goes back to its builder, not to a revert.
    [FactOn("linux")]
    public async Task ARedPrBeforeTheTwoHoursIsItsBuildersAgain()
    {
        using var rig = new RedRig();
        var (_, tip) = await Broken(rig, TimeSpan.FromMinutes(30));
        rig.Board.Cards[5].Stage = Stages.Review;
        await rig.Repo.CreatePr("story/app-5", "app#5: a try", "");
        await rig.Push(tip, "story/app-5");
        await rig.Repo.Comment(70, Markers.Gate(false, tip, tip));
        rig.Seats.Builder = BuildsIt(($"tests/{Price}", "green, now 2\n"));
        rig.Seats.Reviewer = Reads("clean");

        await rig.Run(rig.GoesOn(5));

        Assert.Equal(["builder", "reviewer"], rig.Seats.Took);
        Assert.Equal("2", await rig.At("main", "shop/price.txt"));
    }

    // A red's builder whose PR is open and red says its work is on main, or asks: the analysis is seated next, and
    // what holds it for a hand there stops the job.
    [TheoryOn("linux")]
    [InlineData("done.md")]
    [InlineData("ruling.md")]
    [InlineData("wall.md")]
    public async Task ABuildersWordOnARedsOpenPrIsReadByTheAnalysisNext(string file)
    {
        using var rig = new RedRig();
        var (_, tip) = await Broken(rig, TimeSpan.FromMinutes(30));
        rig.Board.Cards[5].Stage = Stages.Review;
        await rig.Repo.CreatePr("story/app-5", "app#5: a try", "");
        await rig.Push(tip, "story/app-5");
        await rig.Repo.Comment(70, Markers.Gate(false, tip, tip));
        rig.Seats.Builder = (run, _) => File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", file), "main ya tiene esto.");
        rig.Seats.Analyst = async (run, _) =>
        {
            Assert.False(File.Exists(Path.Combine(run.WorkDir, ".analysis", "stalled.txt")));
            await rig.Board.Comment(5, $"A hand's.\n{Markers.HandHeld}");
        };

        await rig.Run(rig.GoesOn(5));

        Assert.Equal(["builder", "analyst"], rig.Seats.Took);
        Assert.Contains(Labels.Hand, rig.Board.Cards[5].Labels);
        Assert.Empty(rig.Repo.Merged);
    }

    // Its fourth own red stalls it and stops the job for a hand, though its builder's word routed it to an analysis before.
    [FactOn("linux")]
    public async Task ARedsFourthOwnRedStopsItsJobWithAHand()
    {
        using var rig = new RedRig();
        var (_, tip) = await Broken(rig, TimeSpan.FromMinutes(30));
        rig.Board.Cards[5].Stage = Stages.Review;
        await rig.Repo.CreatePr("story/app-5", "app#5: a try", "");
        await rig.Push(tip, "story/app-5");
        foreach (var sha in new[] { "aaaaaaaa1", "aaaaaaaa2", "aaaaaaaa3" }) await rig.Repo.Comment(70, $"red\n{Markers.Gate(false, sha)}\n{Markers.GateOwn(sha)}");
        await rig.Say($"main has it.\n{Markers.ElsewhereAsked}", TimeSpan.FromMinutes(10));

        await rig.Run(rig.GoesOn(5));

        Assert.Empty(rig.Seats.Took);
        Assert.Contains(Labels.Stalled, rig.Board.Cards[5].Labels);
        Assert.Contains(Labels.Hand, rig.Board.Cards[5].Labels);
        Assert.Contains(rig.Board.Cards[5].Comments, c => c.Body.Contains(Markers.RedsStalled(70), StringComparison.Ordinal));
    }

    [FactOn("linux")]
    public async Task ACulpritThatDoesNotRevertEndsTheJobWithAHandAndOneCommentOfWhatWasTried()
    {
        using var rig = new RedRig();
        var (culprit, _) = await Broken(rig, Past);
        await rig.Write("shop/price.txt", "3\n");
        var main = await rig.Commit("feat(shop): the price moves again (#42)");
        rig.Board.Cards[5].Stage = Stages.Ready;
        await rig.Say(Sorted(RedTriage.Complex, culprit));
        var before = rig.Board.Cards[5].Comments.Count;

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.True(outcome.Failed);
        var card = rig.Board.Cards[5];
        Assert.Contains(Labels.Hand, card.Labels);
        // The two hours said once, and where the job stopped.
        Assert.Equal(before + 2, card.Comments.Count);
        var said = card.Comments[^1].Body;
        Assert.Contains("can go no further", said);
        Assert.Contains($"`{culprit[..8]}` does not revert cleanly on `main`: it conflicts in `shop/price.txt`", said);
        Assert.Contains($"- reverting `{culprit[..8]}`", said);
        Assert.Equal(main, await rig.Head("main"));
        Assert.Empty(rig.Repo.Opened);
    }

    // The halving finds the commit that moved the pin: a pin is never put back, and the fix is filed there.
    [TheoryOn("linux")]
    [InlineData(20)]
    [InlineData(180)]
    public async Task ACulpritThatMovesAPinIsNeverRevertedAndItsFixIsFiledInThePinnedRepository(int minutes)
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Write(RedRig.Pin, "<V>1.0.1</V>\n");
        var pin = await rig.Break("stack: v1.0.1 (#80)");
        rig.Red(pin, TimeSpan.FromMinutes(minutes), Stages.Ready);
        await rig.Say(Sorted(RedTriage.None));
        rig.Board.Add(3, stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: "area:lib");
        rig.Seats.Analyst = Away();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal(["analyst"], rig.Seats.Took);
        Assert.Contains("waits for the pin", outcome.Summary);
        Assert.Single(rig.Board.Cards, c => c.Value.Title == "fix: the library's price");
        Assert.Contains(rig.Board.Cards[5].Comments, c => c.Body.Contains(Markers.PinCulprit(pin), StringComparison.Ordinal));
        Assert.Equal(pin, await rig.Head("main"));
        Assert.Empty(rig.Repo.Opened);
        Assert.DoesNotContain(Labels.Hand, rig.Board.Cards[5].Labels);
    }

    // The two hours pass while a builder with no PR finds that the fix is the library's: its analysis answers it
    // before anything is reverted, and one that holds it for a hand stops the job.
    [TheoryOn("linux")]
    [InlineData("filed")]
    [InlineData("job died")]
    [InlineData("held")]
    public async Task ABuildersElsewherePastTheTwoHoursGoesToTheAnalysisAndNothingIsReverted(string ending)
    {
        using var rig = new RedRig();
        var (_, tip) = await Broken(rig, TimeSpan.FromMinutes(20));
        var card = rig.Board.Cards[5];
        card.Stage = Stages.Ready;
        await rig.Say(Sorted(RedTriage.Obvious), TimeSpan.FromMinutes(10));
        rig.Board.Add(3, stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: "area:lib");
        rig.Seats.Builder = async (run, _) =>
        {
            for (var i = 0; i < card.Comments.Count; i++) card.Comments[i] = card.Comments[i] with { At = card.Comments[i].At - Past };
            await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", "elsewhere.md"), "The library's price is the one that moved.");
        };
        rig.Seats.Analyst = ending == "filed" ? Away() : (_, _) => throw new InvalidOperationException("the job died");
        if (ending == "held")
        {
            rig.Seats.Analyst = async (_, _) =>
            {
                await rig.Board.AddLabels(5, Labels.Stalled);
                await rig.Board.Comment(5, $"A hand's.\n{Markers.HandHeld}");
            };
        }
        if (ending == "job died")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Run(rig.GoesOn(5)));
            rig.Seats.Analyst = Away();
        }

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal("builder", rig.Seats.Took[0]);
        Assert.All(rig.Seats.Took.Skip(1), t => Assert.Equal("analyst", t));
        Assert.Empty(rig.Suites);
        Assert.Empty(rig.Repo.Opened);
        Assert.Equal(tip, await rig.Head("main"));
        Assert.DoesNotContain(card.Comments, c => c.Body.Contains(Markers.Capped, StringComparison.Ordinal));
        Assert.Equal(ending == "held", card.Labels.Contains(Labels.Hand));
        if (ending == "held") return;
        Assert.Contains("waits for the pin", outcome.Summary);
        Assert.Single(rig.Board.Cards, c => c.Value.Title == "fix: the library's price");
    }

    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARedNoCommitTurnsRedIsARaceFiledClosedAndCutWhereABranchHoldsIt(bool branch)
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Write("shop/later.txt", "later");
        var tip = await rig.Commit("feat(shop): later (#41)");
        if (branch) await rig.Push(tip, Branch);
        rig.Red(tip, TimeSpan.FromMinutes(20), Stages.Ready);
        await rig.Say(Sorted(RedTriage.None));

        await rig.Run(rig.GoesOn(5));

        Assert.Equal(2, rig.Suites.Count);
        var bug = Assert.Single(rig.Board.Cards, c => c.Key != 5).Value;
        Assert.Contains(Labels.Bug, bug.Labels);
        Assert.Contains(Price, bug.Title);
        Assert.NotNull(rig.Board.Cards[5].ClosedAt);
        Assert.Equal(branch ? 1 : 0, rig.Repo.Dispatched.Count);
    }

    // A fix of an older line is the product's newest release, and the branch the red is halved on never held it: the
    // commits halved start at the newest release that branch holds, not where the line left the default branch.
    [FactOn("linux")]
    public async Task TheHalvingStartsAtTheNewestReleaseItsBranchHoldsThoughALinesFixWasPublishedLater()
    {
        using var rig = new RedRig();
        var start = await rig.Start();
        await rig.Push(start, "release/shop/1.0");
        await rig.Write($"tests/{Price}", "red, long ago\n");
        var old = await rig.Commit("feat(shop): an old break (#30)");
        for (var n = 31; n <= 33; n++)
        {
            await rig.Write($"shop/{n}.txt", "more");
            await rig.Commit($"feat(shop): more (#{n})");
        }
        await rig.Write($"tests/{Price}", "green\n");
        await rig.Commit("fix(shop): the old break (#34)");
        await Shell.Git(rig.Seed, "tag", "shop/v1.1.0");
        await Shell.Git(rig.Seed, "checkout", "-q", "-b", "line", start);
        await rig.Write("shop/patch.txt", "patched");
        await rig.Commit("fix(shop): patched (#35)", "release/shop/1.0");
        await Shell.Git(rig.Seed, "tag", "shop/v1.0.1");
        await Shell.Git(rig.Seed, "push", "-q", "origin", "shop/v1.1.0", "shop/v1.0.1");
        await Shell.Git(rig.Seed, "checkout", "-q", "main");
        var culprit = await rig.Break();
        await rig.Write("shop/later.txt", "later");
        var tip = await rig.Commit("feat(shop): later (#41)");
        await rig.Push(tip, Branch);
        rig.Red(tip, Past);
        rig.Board.Cards[5].Stage = Stages.Ready;
        rig.Repo.Older.AddRange([new Release("shop/v1.1.0", DateTimeOffset.UtcNow.AddHours(-5)), rig.Repo.Newest!]);
        rig.Repo.Newest = new Release("shop/v1.0.1", DateTimeOffset.UtcNow.AddHours(-4));

        await rig.Run(rig.GoesOn(5));

        Assert.Contains(rig.Board.Cards[5].Comments, c => c.Body.Contains(culprit[..8], StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Board.Cards[5].Comments, c => c.Body.Contains(old[..8], StringComparison.Ordinal));
    }

    // The red's own fix merged by a hand while its commits are halved: the search ends and that fix goes on.
    [FactOn("linux")]
    public async Task AFixMergedWhileTheCommitsAreHalvedEndsTheSearchAndIsCarried()
    {
        using var rig = new RedRig();
        await Broken(rig, TimeSpan.FromMinutes(20));
        rig.Board.Cards[5].Stage = Stages.Ready;
        await rig.Say(Sorted(RedTriage.None));
        var landed = false;
        rig.Repo.Asked = async () =>
        {
            if (landed || rig.Suites.Count == 0) return;
            landed = true;
            await rig.Write($"tests/{Price}", "green, by a hand\n");
            await rig.Land();
        };

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Contains("release-shop.yml dispatched", outcome.Summary);
        // One probe, then the fix on main and on the branch.
        Assert.Equal(3, rig.Suites.Count);
        Assert.Empty(rig.Repo.Opened);
        Assert.DoesNotContain(rig.Board.Cards[5].Comments, c => c.Body.Contains("=complex:", StringComparison.Ordinal));
    }
}
