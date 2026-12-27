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
}
