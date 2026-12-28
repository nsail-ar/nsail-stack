// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// A red's fix on main carried to the newest release branch when that one holds the commit the red was found
// at: its failed tests run there again and their green cuts it. No branch holds it, or the fix does not
// apply there: the red closes on main's green.
public partial class ReleaseBranchTests
{
    const string Branch = "release/shop/20261222";

    // The red found at `broken`, where the release branch was opened, and main one commit further.
    static async Task<(string Broken, string Later)> Cut(RedRig rig)
    {
        await rig.Start();
        var broken = await rig.Break();
        await rig.Push(broken, Branch);
        await rig.Write("shop/later.txt", "later");
        var later = await rig.Commit("feat(shop): later (#41)");
        rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        return (broken, later);
    }

    [FactOn("linux")]
    public async Task AFixIsCarriedToTheBranchThatHoldsTheRedsCommitWithNothingElseOfMainAndItsGreenIsCut()
    {
        using var rig = new RedRig();
        var (broken, _) = await Cut(rig);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var fix = await rig.Land();
        await rig.Write("shop/after.txt", "after");
        var main = await rig.Commit("feat(shop): after (#42)");

        var outcome = await rig.Run(rig.GoesOn(5));

        var tip = await rig.Head(Branch);
        Assert.Equal($"the fix of #5 green on {Branch} at {tip![..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.Contains(tip, Assert.Single(rig.Repo.Dispatched).Inputs);
        // The branch takes the fix alone, by its name on main; main is not written.
        var own = await Shell.Git(rig.Remote, "log", "--format=%B", $"{broken}..{Branch}");
        Assert.Contains($"(cherry picked from commit {fix})", own);
        Assert.Equal("1", (await Shell.Git(rig.Remote, "rev-list", "--count", $"{broken}..{Branch}")).Trim());
        Assert.Equal(main, await rig.Head("main"));
        // The failed tests, on main and then on the branch.
        Assert.Equal([$"{main} FullyQualifiedName~{Price}", $"{tip} FullyQualifiedName~{Price}"], rig.Suites.Select(s => $"{s.Split(' ')[1]} {FilterOf(s)}"));
        Assert.Empty(rig.Seats.Took);
        Assert.Empty(rig.Repo.Opened);
        Assert.Contains(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop") && m.Ok);
    }

    // The branch was opened where the check stood green, and takes nothing of main but the fix.
    [FactOn("linux")]
    public async Task ACarriedFixIsCutWhileTheCheckItsProductNeedsIsRedOnMain()
    {
        using var rig = new RedRig();
        await Cut(rig);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var main = await rig.Land();
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(main, Markers.SuiteContext("integration"), false, DateTimeOffset.UtcNow));

        await rig.Run(rig.GoesOn(5));

        Assert.Single(rig.Repo.Dispatched);
    }

    // A job that died after its push finds the fix on the branch already.
    [FactOn("linux")]
    public async Task AFixAlreadyCarriedIsNotCarriedTwice()
    {
        using var rig = new RedRig();
        await Cut(rig);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();
        await rig.Run(rig.GoesOn(5));
        var tip = await rig.Head(Branch);

        await rig.Run(rig.GoesOn(5));

        Assert.Equal(tip, await rig.Head(Branch));
        Assert.Equal(2, rig.Repo.Dispatched.Count);
    }

    [FactOn("linux")]
    public async Task AFixThatDoesNotApplyOnTheBranchSkipsThatReleaseAndTheRedClosesOnMainsGreen()
    {
        using var rig = new RedRig();
        var (broken, _) = await Cut(rig);
        await rig.Write($"tests/{Price}", "red, later\n");
        await rig.Commit("feat(shop): the price's test moves (#42)");
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var fix = await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(broken, await rig.Head(Branch));
        Assert.Empty(rig.Repo.Dispatched);
        Assert.DoesNotContain(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop"));
        // No builder, and no whole suite in the place of the branch's.
        Assert.Empty(rig.Seats.Took);
        Assert.Equal([$"FullyQualifiedName~{Price}"], rig.Suites.Select(FilterOf));
        var card = rig.Board.Cards[5];
        var said = Assert.Single(card.Comments, c => c.Body.Contains(Branch, StringComparison.Ordinal)).Body;
        Assert.Contains($"`{fix[..8]}`", said);
        Assert.Contains($"`tests/{Price}`", said);
        Assert.NotNull(card.ClosedAt);
        Assert.DoesNotContain(Labels.Hand, card.Labels);
        Assert.Contains("is skipped", outcome.Summary);
    }

    // A fix that leaves main red moves nothing of where the red was found: what is fixed or reverted next
    // still goes to the branch, and the commits halved are the branch's.
    [TheoryOn("linux")]
    [InlineData("built again")]
    [InlineData("halved")]
    public async Task AFixStillRedOnMainLeavesTheRedOnTheBranchItWasFoundOn(string next)
    {
        using var rig = new RedRig();
        var (broken, _) = await Cut(rig);
        await rig.Write("shop/note.txt", "a first try");
        var tried = await rig.Land(number: 69);
        rig.Seats.Analyst = Ready(next == "halved" ? $"{Price} none" : null);
        if (next == "built again") rig.Seats.Builder = BuildsIt(($"tests/{Price}", "green, now 2\n"));
        rig.Seats.Reviewer = Reads("clean");

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.False(outcome.Failed, outcome.Summary);
        var tip = await rig.Head(Branch);
        Assert.Contains($"green on {Branch} at {tip![..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.Contains(tip, Assert.Single(rig.Repo.Dispatched).Inputs);
        var own = await Shell.Git(rig.Remote, "log", "--format=%B", $"{broken}..{Branch}");
        Assert.Contains($"(cherry picked from commit {tried})", own);
        Assert.Contains($"(cherry picked from commit {Assert.Single(rig.Repo.Merged, m => m.MergeSha != tried).MergeSha})", own);
        // The red on main says main's head, and keeps the commit the red was found at.
        var again = Assert.Single(rig.Board.Cards[5].Comments, c => c.Body.Contains("main's head, with the fix", StringComparison.Ordinal)).Body;
        Assert.Contains(tried[..8], again);
        Assert.Equal(broken, Markers.RedAtOf(again));
        if (next == "halved") Assert.Contains(rig.Board.Cards[5].Comments, c => c.Body.Contains($"`{broken[..8]}`", StringComparison.Ordinal) && c.Body.Contains($"`{Branch}`", StringComparison.Ordinal));
    }

    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithNoBranchThatHoldsTheRedsCommitNothingIsCarriedOrCut(bool older)
    {
        using var rig = new RedRig();
        var first = await rig.Start();
        if (older) await rig.Push(first, Branch);
        var broken = await rig.Break();
        rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var main = await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal($"the fix of #5 green on main at {main[..8]} — #5 closed", outcome.Summary);
        Assert.Equal(older ? first : null, await rig.Head(Branch));
        Assert.Empty(rig.Repo.Dispatched);
        Assert.NotNull(rig.Board.Cards[5].ClosedAt);
    }

    [FactOn("linux")]
    public async Task OneFixIsCarriedByEachProductsJobToItsOwnBranch()
    {
        using var rig = new RedRig();
        var (broken, _) = await Cut(rig);
        await rig.Push(broken, "release/clinic/20261222");
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var fix = await rig.Land();
        var clinic = rig.Board.Add(6, "Regression red on main (Clinic)", stage: Stages.Merged);
        clinic.Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-20), $"Red.\n{ReleaseJob.FailedMarker} {Price} -->\n{Markers.RedAt(broken)}", "harness"));
        clinic.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Another red's fix closes it.\n{Markers.Fix([fix])}", "harness"));

        await rig.Run(rig.GoesOn(5));
        await rig.Run(rig.GoesOn(6, "Clinic"));

        foreach (var branch in new[] { Branch, "release/clinic/20261222" })
        {
            Assert.Contains($"(cherry picked from commit {fix})", await Shell.Git(rig.Remote, "log", "--format=%B", $"{broken}..{branch}"));
        }
        Assert.Equal(["release-shop.yml", "release-clinic.yml"], rig.Repo.Dispatched.Select(d => d.Workflow));
    }

    // A fix made in the pinned repository: until main holds its pin the red waits, saying nothing more; then the
    // commit that moved the pin is what is proved on main and carried.
    [FactOn("linux")]
    public async Task AFixOfAPinnedRepositoryIsCarriedByTheCommitThatMovedThePin()
    {
        using var rig = new RedRig();
        var (broken, later) = await Cut(rig);
        rig.Board.Cards[5].Stage = Stages.Backlog;
        await rig.Say($"The fix goes in #90.\n{Markers.Elsewhere}\n{Markers.ElsewhereParts([90])}");
        rig.Board.Add(90, "fix: the library's price", stage: Stages.Merged, labels: "area:lib");
        rig.LibRepo.Merges[90] = new Merge("libfix", DateTimeOffset.UtcNow.AddMinutes(-2));

        var waiting = await rig.Run(rig.GoesOn(5));
        var said = rig.Board.Cards[5].Comments.Count;
        await rig.Write(RedRig.Pin, "<V>1.0.1</V>\n");
        await rig.Write($"tests/{Price}", "green, by the library\n");
        var pin = await rig.Commit("stack: v1.0.1 (#80)");
        var landed = await rig.Run(rig.GoesOn(5));

        Assert.Contains("waits for the pin", waiting.Summary);
        Assert.Equal(2, said);
        Assert.Equal(later, (await Shell.Git(rig.Remote, "rev-parse", "main~1")).Trim());
        Assert.Contains("release-shop.yml dispatched", landed.Summary);
        Assert.Contains($"(cherry picked from commit {pin})", await Shell.Git(rig.Remote, "log", "--format=%B", $"{broken}..{Branch}"));
        Assert.Equal("<V>1.0.1</V>", await rig.At(Branch, RedRig.Pin));
        Assert.Empty(rig.Seats.Took);
        Assert.Empty(rig.Repo.Opened);
    }

    [FactOn("linux")]
    public async Task ADaysBranchThatHoldsACommitMainLacksIsNotWrittenOverByTheDaysNextCut()
    {
        using var rig = new RedRig();
        var first = await rig.Start();
        var day = $"release/shop/{DateTimeOffset.UtcNow:yyyyMMdd}";
        await Shell.Git(rig.Seed, "checkout", "-q", "--detach", first);
        await rig.Write("shop/price.txt", "carried\n");
        var carried = await rig.Commit("fix: carried (#39)", day);
        await Shell.Git(rig.Seed, "checkout", "-q", "main");
        await rig.Write("shop/later.txt", "later");
        var head = await rig.Commit("feat(shop): later (#41)");

        var outcome = await rig.Run(rig.DaysCut());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(carried, await rig.Head(day));
        Assert.Equal(head, await rig.Head($"{day}-2"));
        Assert.Contains(head, Assert.Single(rig.Repo.Dispatched).Inputs);
    }

    // A line's branch sorts under any day, and would be the first to go.
    [FactOn("linux")]
    public async Task ADaysCutDeletesTheOldestDayBranchesAndNeverALinesBranch()
    {
        using var rig = new RedRig();
        var first = await rig.Start();
        foreach (var branch in (string[])["release/shop/1.0", "release/shop/20261201", "release/shop/20261202", "release/shop/20261203"]) await rig.Push(first, branch);
        await rig.Write("shop/later.txt", "later");
        var head = await rig.Commit("feat(shop): later (#41)");

        var outcome = await rig.Run(rig.DaysCut());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(first, await rig.Head("release/shop/1.0"));
        Assert.Null(await rig.Head("release/shop/20261201"));
        Assert.Equal(first, await rig.Head("release/shop/20261202"));
        Assert.Equal(head, await rig.Head($"release/shop/{DateTimeOffset.UtcNow:yyyyMMdd}"));
    }

    // A line's branch named above the day's (`3.0` sorts over `2026…`) is not the newest release branch.
    [FactOn("linux")]
    public async Task AFixIsCarriedToTheNewestDaysBranchWhateverLinesBranchesStandBesideIt()
    {
        using var rig = new RedRig();
        var (broken, _) = await Cut(rig);
        var first = (await Shell.Git(rig.Remote, "rev-parse", $"{broken}~1")).Trim();
        await rig.Push(first, "release/shop/3.0");
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        var tip = await rig.Head(Branch);
        Assert.Equal($"the fix of #5 green on {Branch} at {tip![..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.NotEqual(broken, tip);
        Assert.Equal(first, await rig.Head("release/shop/3.0"));
    }

    // The red's fix merged into the release branch by a PR of its own: main holds no merge of the red.
    static async Task<string> OntoTheBranch(RedRig rig, int number = 70)
    {
        await Cut(rig);
        await Shell.Git(rig.Seed, "fetch", "-q", "origin");
        await Shell.Git(rig.Seed, "checkout", "-q", "--detach", $"origin/{Branch}");
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var onBranch = await rig.Commit($"app#5: the price keeps its row (#{number})", Branch);
        rig.Repo.Merged.Add(new PrRef(number, "app#5: the price keeps its row", "story/app-5", DateTimeOffset.UtcNow, "acme/app", onBranch, Branch));
        await Shell.Git(rig.Seed, "checkout", "-q", "main");
        return onBranch;
    }

    // And squashed back onto main by a PR that names no story.
    static async Task<(string OnBranch, string Back)> MergedIntoTheBranch(RedRig rig)
    {
        var onBranch = await OntoTheBranch(rig);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var back = await rig.Commit("fix(shop): the release's fixes, on main (#71)");
        return (onBranch, back);
    }

    [FactOn("linux")]
    public async Task AFixMergedIntoTheReleaseBranchAndNotIntoMainIsSaidOnceAndTheRedWaitsForAHand()
    {
        using var rig = new RedRig();
        var (onBranch, _) = await MergedIntoTheBranch(rig);

        var outcome = await rig.Run(rig.GoesOn(5));
        var held = await rig.Run(rig.GoesOn(5));

        Assert.True(outcome.Failed);
        Assert.Equal($"#5's fix, PR #70, merged into {Branch} and not into main — a hand's", outcome.Summary);
        Assert.Equal("#5 waits for a hand", held.Summary);
        var card = rig.Board.Cards[5];
        Assert.Contains(Labels.Hand, card.Labels);
        var said = Assert.Single(card.Comments, c => rig.Ctx.Markers.Says(c, Markers.RedAstray(70), "harness")).Body;
        Assert.Contains($"PR #70, merged into `{Branch}` and not into `main`", said);
        Assert.Contains("`app#5:`", said);
        Assert.Equal(2, card.Comments.Count);
        // Nothing is proved, built or cut on a merge that is not there.
        Assert.Empty(rig.Suites);
        Assert.Empty(rig.Seats.Took);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal(onBranch, await rig.Head(Branch));
    }

    // A PR of the red's into main, open while another of it merged into the release branch, may be the fix:
    // the job goes on with it to the cut and says nothing. With none open, no merge is coming.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFixMergedIntoTheReleaseBranchHoldsTheRedOnlyWhileNoPrOfItIsOpen(bool open)
    {
        using var rig = new RedRig();
        await OntoTheBranch(rig, number: 69);
        rig.Board.Cards[5].Stage = Stages.Review;
        await rig.Say(Sorted(RedTriage.Obvious), TimeSpan.FromMinutes(10));
        rig.Seats.Reviewer = Reads("clean");
        if (open)
        {
            // Beyond the tests, so its green is read.
            await Shell.Git(rig.Seed, "checkout", "-q", "-b", "work");
            await rig.Write($"tests/{Price}", "green, now 2\n");
            await rig.Write("shop/note.txt", "a note");
            await rig.Commit("work", "story/app-5");
            await Shell.Git(rig.Seed, "checkout", "-q", "main");
            await rig.Repo.CreatePr("story/app-5", "app#5: the price keeps its row", "");
        }

        var outcome = await rig.Run(rig.GoesOn(5));

        var card = rig.Board.Cards[5];
        Assert.Equal(!open, outcome.Failed);
        Assert.Equal(!open, card.Labels.Contains(Labels.Hand));
        Assert.Equal(open ? 0 : 1, card.Comments.Count(c => rig.Ctx.Markers.Says(c, Markers.RedAstray(69), "harness")));
        Assert.Equal(open ? "reviewer" : "", string.Join(' ', rig.Seats.Took));
        if (open) Assert.EndsWith("release-shop.yml dispatched", outcome.Summary);
        Assert.Equal(open ? 1 : 0, rig.Repo.Dispatched.Count);
    }

    // The hold's label goes on before its word: a job cut short between the two leaves the red held, and the
    // job that takes it once a hand lifts it says the word.
    [FactOn("linux")]
    public async Task AHoldCutShortBeforeItsWordLeavesTheRedWaitingForAHand()
    {
        using var rig = new RedRig();
        await MergedIntoTheBranch(rig);
        var card = rig.Board.Cards[5];
        rig.Board.NextCommentThrows = new ProviderException("the board did not answer");

        await Assert.ThrowsAsync<ProviderException>(() => rig.Run(rig.GoesOn(5)));
        var held = card.Labels.Contains(Labels.Hand);
        var waits = await rig.Run(rig.GoesOn(5));
        card.Labels.Remove(Labels.Hand);
        var lifted = await rig.Run(rig.GoesOn(5));

        Assert.True(held);
        Assert.Equal("#5 waits for a hand", waits.Summary);
        Assert.Equal($"#5's fix, PR #70, merged into {Branch} and not into main — a hand's", lifted.Summary);
        Assert.Contains(Labels.Hand, card.Labels);
        Assert.Single(card.Comments, c => rig.Ctx.Markers.Says(c, Markers.RedAstray(70), "harness"));
        Assert.Empty(rig.Seats.Took);
    }

    // The hand's way on: the PR that put the fix on main names the story, and `hand` is lifted.
    [FactOn("linux")]
    public async Task LiftedWithAMergeIntoMainThatNamesTheStoryTheRedIsCarriedAndCut()
    {
        using var rig = new RedRig();
        var (onBranch, back) = await MergedIntoTheBranch(rig);
        await rig.Run(rig.GoesOn(5));
        rig.Repo.Merged.Add(new PrRef(71, "app#5: the release's fixes, on main", "story/app-5", DateTimeOffset.UtcNow, "acme/app", back));
        rig.Board.Cards[5].Labels.Remove(Labels.Hand);

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal($"the fix of #5 green on {Branch} at {onBranch[..8]} — release-shop.yml dispatched", outcome.Summary);
        // The branch holds the change already: nothing of main's commit is taken.
        Assert.Equal(onBranch, await rig.Head(Branch));
        Assert.Contains(onBranch, Assert.Single(rig.Repo.Dispatched).Inputs);
        Assert.DoesNotContain(Labels.Hand, rig.Board.Cards[5].Labels);
    }

    // Lifted with no merge on main, the red is one with no fix: its next step is the analysis, and nothing is said twice.
    [FactOn("linux")]
    public async Task LiftedWithNoMergeIntoMainTheRedGoesOnAsOneWithNoFix()
    {
        using var rig = new RedRig();
        await MergedIntoTheBranch(rig);
        await rig.Run(rig.GoesOn(5));
        rig.Board.Cards[5].Labels.Remove(Labels.Hand);
        rig.Options.Workers["analyze"].Enabled = false;

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal("#5: this harness runs no worker its next step needs", outcome.Summary);
        Assert.Equal(Stages.Analyze, rig.Board.Cards[5].Stage);
        Assert.DoesNotContain(Labels.Hand, rig.Board.Cards[5].Labels);
        Assert.Equal(2, rig.Board.Cards[5].Comments.Count);
    }

    // The merged list names a commit main does not hold (its history rewritten, say): the job's wait is honest
    // for a while after the merge, and past half an hour of it nothing the job knows will end it.
    [TheoryOn("linux")]
    [InlineData(10, false)]
    [InlineData(40, true)]
    public async Task AnIdleEndingHalfAnHourAfterTheFixMergedIsSaidOnceAndTheRedWaitsForAHand(int merged, bool held)
    {
        const string gone = "0123456789abcdef0123456789abcdef01234567";
        const string why = "the default branch does not hold #5's fix `01234567` yet";
        using var rig = new RedRig();
        await rig.Start();
        rig.Red(await rig.Break(), TimeSpan.FromHours(1), Stages.Merged);
        rig.Repo.Merged.Add(new PrRef(70, "app#5: the price keeps its row", "story/app-5", DateTimeOffset.UtcNow.AddMinutes(-merged), "acme/app", gone));

        var outcome = await rig.Run(rig.GoesOn(5));
        var worn = rig.Board.Cards[5].Labels.Remove(Labels.Hand);
        var again = await rig.Run(rig.GoesOn(5));

        Assert.Equal(held, worn);
        Assert.Equal(!held, outcome.Idle);
        Assert.Equal(held, outcome.Failed);
        Assert.Equal(held ? $"{why} — 30 min past its merge: a hand's" : why, outcome.Summary);
        Assert.Equal(outcome, again);
        // Lifted with nothing changed, it is held again and not said again.
        var card = rig.Board.Cards[5];
        Assert.Equal(held, card.Labels.Contains(Labels.Hand));
        Assert.Equal(held ? 1 : 0, card.Comments.Count(c => rig.Ctx.Markers.Says(c, Markers.RedIdle(why), "harness")));
        Assert.Equal(held ? 2 : 1, card.Comments.Count);
        if (held) Assert.Contains($"40 min after its fix merged: {why}.", card.Comments[1].Body);
    }
}
