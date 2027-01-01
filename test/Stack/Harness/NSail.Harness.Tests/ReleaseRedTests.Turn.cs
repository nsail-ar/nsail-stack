// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// The job that finds a red takes it to its cut in one turn: the analysis, the fix, its proof, its read and
// merge, and the carry, each a step of the same job under the red's lock and the job's one build turn.
public partial class ReleaseRedTests
{
    static readonly (string, string?)[] Fixed = [($"tests/{Price}", "green, now 2\n")];

    static void Everyone(RedRig rig, string? triage = null)
    {
        rig.Seats.Analyst = Ready(triage);
        rig.Seats.Builder = BuildsIt(Fixed);
        rig.Seats.Reviewer = Reads("clean");
    }

    [FactOn("linux")]
    public async Task ACutsRedIsSortedFixedProvedReadMergedCarriedAndCutByTheJobThatFoundIt()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        Everyone(rig);
        var locked = new List<int>();
        rig.Ctx.Acquire = (_, story) =>
        {
            locked.Add(story);
            return Task.FromResult(true);
        };
        var item = rig.DaysCut();
        var held = new List<int?>();
        rig.Seats.Builder = async (run, nth) =>
        {
            held.Add(rig.Ctx.Taken(item));
            await BuildsIt(Fixed)(run, nth);
        };

        var outcome = await rig.Run(item);

        var (red, card) = Assert.Single(rig.Board.Cards);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(["analyst", "builder", "reviewer"], rig.Seats.Took);
        Assert.Equal([red], locked);
        Assert.Equal([red], held);
        // The slot is the job's own, and its one turn is held through every seat and given back at the end.
        Assert.Equal([1, 1, 1], rig.Seats.Held);
        Assert.All(rig.Seats.Runs, r => Assert.Equal("1", r.Env["HARNESS_LEASE_HELD"]));
        Assert.Equal(0, rig.Leases.Held);
        var branch = await rig.Branch();
        var tip = await rig.Head(branch);
        Assert.Contains($"green on {branch} at {tip![..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.Contains(tip, Assert.Single(rig.Repo.Dispatched).Inputs);
        Assert.Equal("green, now 2", await rig.At(branch, $"tests/{Price}"));
        Assert.Equal(["opened #70", "said on #70", "said on #70", "merged #70", "dispatched release-shop.yml"], rig.Repo.Acts);
        Assert.Equal(Stages.Merged, card.Stage);
        Assert.DoesNotContain(card.Labels, l => l is Labels.Claimed or Labels.Review or Labels.Analyzing or Labels.Hand);
    }

    [FactOn("linux")]
    public async Task ARehearsalsRedIsFixedInItsTurnAndClosesOnMainWithNothingShipped()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        Everyone(rig);

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Single(rig.Repo.Merged);
        Assert.NotNull(Assert.Single(rig.Board.Cards).Value.ClosedAt);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal("", await rig.Branch());
        Assert.DoesNotContain(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop"));
    }

    // Whoever found the red, its builder starts at main's head in the job's slot, and its PR goes onto main.
    [TheoryOn("linux")]
    [InlineData("cut")]
    [InlineData("rehearsal")]
    [InlineData("pin")]
    public async Task TheBuilderWorksOnABranchOffMainsHeadWhoeverFoundTheRed(string found)
    {
        using var rig = new RedRig();
        await rig.Start();
        var broken = await rig.Break();
        var main = broken;
        if (found == "pin")
        {
            // A pin's own suites found it on main: its story carries no release branch.
            rig.Red(broken);
        }
        else if (found == "cut")
        {
            // Main moves on while the cut's suite runs: the fix starts from there, not from the branch.
            rig.Seats.Analyst = async (run, nth) =>
            {
                await rig.Write("shop/later.txt", "later");
                main = await rig.Commit("feat(shop): later (#41)");
                await Ready()(run, nth);
            };
        }
        rig.Seats.Analyst ??= Ready();
        rig.Seats.Reviewer = Reads("clean");
        var (bas, dir) = ("", "");
        rig.Seats.Builder = async (run, _) =>
        {
            (bas, dir) = ((await Shell.Git(run.WorkDir, "rev-parse", "HEAD")).Trim(), run.WorkDir);
            await Build(run, Fixed);
        };

        await rig.Run(found switch { "pin" => rig.GoesOn(5), "cut" => rig.DaysCut(), _ => rig.Rehearsal() });

        Assert.Equal(main, bas);
        Assert.Equal(rig.Ctx.Workspace.SlotPath(1), dir);
        Assert.StartsWith("story/", Assert.Single(rig.Repo.Opened).Branch);
        Assert.All(rig.Repo.Onto, o => Assert.True(o is null or "main"));
    }

    [FactOn("linux")]
    public async Task TheJobRunsTheNamedTestsAndTheGatesOwnOnMainWithTheFixAndThatIsTheVerdict()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        Everyone(rig);

        await rig.Run(rig.Rehearsal());

        // The run that found it, whole; then the fix's, by name, and the gate's once, with the turn held.
        Assert.Equal(["", $"FullyQualifiedName~{Price}"], rig.Suites.Select(FilterOf));
        Assert.Equal(1, rig.Gates);
        Assert.Equal(["suite", "suite", "gate"], rig.Ran.Select(l => l.Split(' ')[0]));
        Assert.All(rig.Ran, l => Assert.Equal("1", l.Split(' ')[2]));
        var verdict = Assert.Single(rig.Repo.Said, s => s.Body.Contains("harness:gate:green", StringComparison.Ordinal)).Body;
        Assert.Contains($"`{Price}`", verdict);
    }

    [TheoryOn("linux")]
    [InlineData("the named test")]
    [InlineData("the gate's own")]
    public async Task AFixRedOnEitherIsTheVerdictsRedAndGoesBackToTheBuilder(string which)
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Seats.Analyst = Ready();
        rig.Seats.Reviewer = Reads("clean");
        rig.Seats.Builder = (run, nth) => Build(run, (nth, which) switch
        {
            (1, "the named test") => [("shop/note.txt", "nothing")],
            (1, _) => [.. Fixed, ("gate-red", "x")],
            (_, "the named test") => Fixed,
            _ => [("gate-red", null)],
        });

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(["analyst", "builder", "builder", "reviewer"], rig.Seats.Took);
        Assert.Single(rig.Repo.Said, s => s.Body.Contains("harness:gate:red", StringComparison.Ordinal));
        // Red on the named test, the gate's own is not run for it.
        Assert.Equal(which == "the named test" ? 1 : 2, rig.Gates);
        Assert.Single(rig.Repo.Merged);
    }

    // The product's suite as the browser project the repository's builder runs, which takes a case by name.
    static void Browser(RedRig rig)
    {
        rig.Options.Repositories[0].Build = new BuildOptions { Solution = "S.slnx" };
        rig.Options.Workers["release"].Command = null;
        rig.Options.Workers["release"].Suite = "test/{Product}.E2E/{Product}.E2E.csproj";
    }

    const string Theory = "Acme.Shop.E2E.Tests.ToolBarTests.Reads_whole";

    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedCaseOfATheoryRunsAloneWhereTheSuiteCanElseTheWholeTheoryAndTheLogSaysSo(bool able)
    {
        using var rig = new RedRig();
        if (able) Browser(rig);
        await rig.Start(new RigDotnet(rig));
        await rig.Write($"tests/{Theory}(width: 390)", "red\n");
        await rig.Write($"tests/{Theory}(width: 1440)", "green\n");
        await rig.Commit("feat(shop): the tool bar (#40)");
        rig.Seats.Analyst = Ready();
        rig.Seats.Builder = BuildsIt(($"tests/{Theory}(width: 390)", "green now\n"));
        rig.Seats.Reviewer = Reads("clean");

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        var again = Assert.Single(rig.Suites.Skip(1));
        var log = await File.ReadAllTextAsync(Directory.GetFiles(rig.Root, "job-*-gate.log").Single());
        if (able)
        {
            Assert.Equal($"DisplayName={Theory}(width: 390)", FilterOf(again));
            Assert.DoesNotContain("whole, ", log);
        }
        else
        {
            Assert.Equal($"FullyQualifiedName~{Theory}", FilterOf(again));
            Assert.Contains($"the suite runs no case of a theory alone: whole, {Theory}", log);
        }
    }

    [FactOn("linux")]
    public async Task ARunThatBreaksBeforeAnyTestSaysNoneOfThemRan()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Seats.Analyst = Ready();
        rig.Seats.Builder = (run, nth) => Build(run, nth == 1 ? [.. Fixed, ("suite-broken", "yes\n")] : [("suite-broken", null)]);
        rig.Seats.Reviewer = Reads("clean");

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        var broken = Assert.Single(rig.Repo.Said, s => s.Body.Contains("harness:gate:red", StringComparison.Ordinal)).Body;
        Assert.Contains($"None of the red's tests ran on it, for the run ended before any did: `{Price}`", broken);
        Assert.DoesNotContain("The red's tests ran on it", broken);
        Assert.Contains($"The red's tests ran on it: `{Price}`", Assert.Single(rig.Repo.Said, s => s.Body.Contains("harness:gate:green", StringComparison.Ordinal)).Body);
    }

    [TheoryOn("linux")]
    [InlineData(null)]
    // Test-only and sorted obvious, it would land unread: a name gone sends it to be read.
    [InlineData($"{Price} obvious the price is 2")]
    public async Task ANamedTestGoneByItsNameIsSaidInTheVerdictAndTheFixIsRead(string? triage)
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Seats.Analyst = Ready(triage);
        rig.Seats.Builder = BuildsIt(($"tests/{Price}", null), ("tests/Acme.Shop.E2E.Tests.PriceTests.Renamed", "green\n"));
        rig.Seats.Reviewer = Reads("clean");

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Contains("reviewer", rig.Seats.Took);
        var verdict = Assert.Single(rig.Repo.Said, s => s.Body.Contains("harness:gate:green", StringComparison.Ordinal)).Body;
        Assert.Contains("harness:named-gone:", verdict);
        Assert.Contains($"`{Price}`", verdict);
    }

    [FactOn("linux")]
    public async Task TheReadersFindingsGoBackToTheBuilderInTheSameJobAndACleanReadLandsAtOnce()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Seats.Analyst = Ready();
        rig.Seats.Builder = (run, nth) => Build(run, nth == 1 ? Fixed : [("shop/note.txt", "as the reader asked")]);
        rig.Seats.Reviewer = Reads("findings", "clean");
        // An approved head of another story stands ahead in the merge queue.
        await rig.Repo.CreatePr("story/app-9", "app#9: another", "");
        await Shell.Git(rig.Seed, "push", "-q", "origin", "HEAD~1:refs/heads/story/app-9");
        rig.Board.Add(9, stage: Stages.Review);

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(["analyst", "builder", "reviewer", "builder", "reviewer"], rig.Seats.Took);
        Assert.Equal([71], rig.Repo.Merged.Select(m => m.Number));
        Assert.All(rig.Seats.Held, h => Assert.Equal(1, h));
    }

    [TheoryOn("linux")]
    [InlineData("obvious")]
    [InlineData("the harness's revert")]
    public async Task AnObviousTestOnlyFixAndTheHarnesssRevertLandOnGreenWithNoRead(string which)
    {
        using var rig = new RedRig();
        await rig.Start();
        var culprit = await rig.Break();
        rig.Seats.Analyst = Ready(which == "obvious" ? $"{Price} obvious the price is 2" : $"{Price} complex {culprit}");
        rig.Seats.Builder = BuildsIt(Fixed);

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(which == "obvious" ? ["analyst", "builder"] : ["analyst"], rig.Seats.Took);
        Assert.Single(rig.Repo.Merged);
        Assert.Equal(which == "obvious" ? "2" : "1", await rig.At("main", "shop/price.txt"));
    }

    [TheoryOn("linux")]
    [InlineData("analysis")]
    [InlineData("builder")]
    public async Task AFixThatBelongsInAPinnedRepositoryIsFiledThereAndNothingIsBuiltOrRevertedOnMain(string who)
    {
        using var rig = new RedRig();
        await rig.Start();
        var main = await rig.Break();
        rig.Board.Add(3, stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: "area:lib");
        rig.Seats.Analyst = who == "analysis" ? Away() : (run, nth) => (nth == 1 ? Ready() : Away())(run, nth);
        rig.Seats.Builder = (run, _) => File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", "elsewhere.md"), "The library's price is the one that moved.");

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.Equal(who == "analysis" ? ["analyst"] : ["analyst", "builder", "analyst"], rig.Seats.Took);
        var part = Assert.Single(rig.Board.Cards, c => c.Value.Title == "fix: the library's price");
        Assert.Contains("area:lib", part.Value.Labels);
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Value;
        Assert.Single(red.Comments, c => c.Body.Contains(Markers.ElsewhereParts([part.Key]), StringComparison.Ordinal) && c.Body.Contains("nothing is built here", StringComparison.Ordinal));
        Assert.DoesNotContain(Labels.Hand, red.Labels);
        Assert.Empty(rig.Repo.Opened);
        Assert.Equal(main, await rig.Head("main"));
        Assert.Contains("waits for the pin", outcome.Summary);
    }

    [FactOn("linux")]
    public async Task TheRedsThreadReadsInItsOrder()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        Everyone(rig, $"{Price} obvious the price is 2");

        await rig.Run(rig.Rehearsal());

        var card = rig.Board.Cards.Values.First(c => c.Title == ShopRed);
        int At(string words)
        {
            var at = card.Comments.FindIndex(c => c.Body.Contains(words, StringComparison.Ordinal));
            Assert.True(at >= 0, $"no comment says {words}");
            return at;
        }
        int[] order = [At("harness:triage"), At("Merged with no read"), At(Markers.RedFixed)];
        Assert.Equal(order.Order(), order);
        Assert.Equal(["opened #70", "said on #70", "merged #70"], rig.Repo.Acts);
    }

    [FactOn("linux")]
    public async Task AGreenCutPublishesAndAGreenRehearsalShipsNothing()
    {
        using var cut = new RedRig();
        await cut.Start();
        await cut.Write("shop/later.txt", "later");
        var head = await cut.Commit("feat(shop): later (#41)");
        await cut.Run(cut.DaysCut());
        using var rehearsed = new RedRig();
        await rehearsed.Start();
        await rehearsed.Write("shop/later.txt", "later");
        await rehearsed.Commit("feat(shop): later (#41)");
        await rehearsed.Run(rehearsed.Rehearsal());

        Assert.Contains(head, Assert.Single(cut.Repo.Dispatched).Inputs);
        Assert.Empty(rehearsed.Repo.Dispatched);
        Assert.Empty(cut.Seats.Took);
    }

    // With no analyst on this harness the red waits for one that runs it, as the job that found it said.
    [FactOn("linux")]
    public async Task AJobWhoseHarnessRunsNoAnalystEndsWithItsRedFiled()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Options.Workers["analyze"].Enabled = false;

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.True(outcome.Failed);
        Assert.StartsWith("rehearsal: suite red at ", outcome.Summary);
        Assert.Equal(Stages.Analyze, Assert.Single(rig.Board.Cards).Value.Stage);
        Assert.Equal(0, rig.Leases.Held);
    }

    [FactOn("linux")]
    public async Task ARedAnotherJobHoldsIsLeftToIt()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Break();
        rig.Ctx.Acquire = (_, _) => Task.FromResult(false);

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.True(outcome.Failed);
        Assert.Contains("another job's", outcome.Summary);
        Assert.Empty(rig.Seats.Took);
    }

    // The job that worked a red died at each of its steps: the product's next release job takes it from what
    // the board and the repository hold, to its cut, in its one turn.
    [TheoryOn("linux")]
    [InlineData("filed", "analyst builder reviewer")]
    [InlineData("in analysis", "analyst builder reviewer")]
    [InlineData("sorted", "builder reviewer")]
    [InlineData("building", "builder reviewer")]
    [InlineData("in PR", "reviewer")]
    [InlineData("green", "reviewer")]
    [InlineData("red", "builder reviewer")]
    [InlineData("with findings", "builder reviewer")]
    [InlineData("read clean", "reviewer")]
    [InlineData("merged", "")]
    [InlineData("carried", "")]
    public async Task ARedWhoseJobDiedIsTakenFromWhereItStandsToItsCut(string at, string seats)
    {
        const string branch = "release/shop/20261222";
        using var rig = new RedRig();
        await rig.Start();
        var broken = await rig.Break();
        await rig.Push(broken, branch);
        var (stage, labels) = at switch
        {
            "filed" => (Stages.Analyze, Array.Empty<string>()),
            "in analysis" => (Stages.Analyze, []),
            "sorted" => (Stages.Ready, []),
            "building" => (Stages.InProgress, []),
            "merged" or "carried" => (Stages.Merged, []),
            _ => (Stages.Review, []),
        };
        rig.Red(broken, TimeSpan.FromMinutes(20), stage, labels: labels);
        if (at is not ("filed" or "in analysis")) await rig.Say(Sorted(RedTriage.Obvious), TimeSpan.FromMinutes(10));
        Everyone(rig);
        if (at is "in PR" or "green" or "red" or "with findings" or "read clean")
        {
            // Beyond the tests, so its green is read.
            await Shell.Git(rig.Seed, "checkout", "-q", "-b", "work");
            await rig.Write($"tests/{Price}", at == "red" ? "red still\n" : "green, now 2\n");
            await rig.Write("shop/note.txt", "a note");
            var head = await rig.Commit("work", "story/app-5");
            await Shell.Git(rig.Seed, "checkout", "-q", "main");
            await rig.Repo.CreatePr("story/app-5", "app#5: the price keeps its row", "");
            if (at != "in PR") await rig.Repo.Comment(70, Markers.Gate(at != "red", head, broken));
            if (at == "with findings") await rig.Repo.Comment(70, $"Read.\n{rig.Ctx.Markers.Review("findings", head)}");
            if (at == "read clean") await rig.Repo.Comment(70, $"Read.\n{rig.Ctx.Markers.Review("clean", head)}");
        }
        if (at is "sorted" or "building")
        {
            rig.Seats.Builder = BuildsIt([.. Fixed, ("shop/note.txt", "a note")]);
        }
        if (at is "with findings") rig.Seats.Builder = BuildsIt(("shop/note.txt", "as asked"));
        if (at is "merged" or "carried")
        {
            await rig.Write($"tests/{Price}", "green, now 2\n");
            var fix = await rig.Land();
            if (at == "carried")
            {
                await Shell.Git(rig.Seed, "checkout", "-q", "--detach", broken);
                await Shell.Git(rig.Seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "cherry-pick", "-x", fix);
                await Shell.Git(rig.Seed, "push", "-q", "origin", $"HEAD:refs/heads/{branch}");
            }
        }

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(seats, string.Join(' ', rig.Seats.Took));
        Assert.EndsWith("release-shop.yml dispatched", outcome.Summary);
        Assert.Contains((await rig.Head(branch))!, Assert.Single(rig.Repo.Dispatched).Inputs);
        Assert.Equal("1", (await Shell.Git(rig.Remote, "rev-list", "--count", $"{broken}..{branch}")).Trim());
        Assert.All(rig.Seats.Held, h => Assert.Equal(1, h));
        Assert.Equal(0, rig.Leases.Held);
    }

    // A reviewer that does not merge leaves its approval to a hand: the same head is not read or built again.
    [FactOn("linux")]
    public async Task AnApprovedFixWaitsForAHandsMergeWhereTheReviewerDoesNotMerge()
    {
        using var rig = new RedRig();
        await rig.Start();
        var main = await rig.Break();
        rig.Options.Workers["review"].Merge = false;
        Everyone(rig);
        rig.Seats.Builder = BuildsIt([.. Fixed, ("shop/note.txt", "a note")]);

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.Equal(["analyst", "builder", "reviewer"], rig.Seats.Took);
        Assert.Contains("waits for a hand's merge", outcome.Summary);
        Assert.Single(rig.Repo.Open);
        Assert.Equal(main, await rig.Head("main"));
    }

    // The turn a red's job holds is the suite's, whatever its step: no gate runs beside it here, and where the
    // machine has more turns the lanes take them.
    [FactOn("linux")]
    public async Task WhileTheJobHoldsItsTurnALaneTakesAnotherAndASeatOfItsOwnAsksForNone()
    {
        using var rig = new RedRig(builds: 2);
        await rig.Start();
        await rig.Break();
        Everyone(rig);
        rig.Seats.Builder = async (run, nth) =>
        {
            Assert.Equal("1", run.Env["HARNESS_LEASE_HELD"]);
            var lane = await rig.Leases.Acquire("dev-7", 3, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, rig.Leases.Held);
            rig.Leases.Release(lane.Id);
            await BuildsIt(Fixed)(run, nth);
        };

        var outcome = await rig.Run(rig.Rehearsal());

        Assert.False(outcome.Failed, outcome.Summary);
    }

    // A green suite does not give the turn back: a builder that waits gets it when the cut is out, not before.
    [FactOn("linux")]
    public async Task ACutsTurnIsItsOwnBetweenItsGreenSuiteAndItsPublication()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Write("shop/later.txt", "later");
        await rig.Commit("feat(shop): later (#41)");
        Task<BuildLease>? waiting = null;
        var granted = new List<bool>();
        rig.Repo.Marking = context =>
        {
            if (context != Markers.SuiteContext("shop")) return;
            waiting = rig.Leases.Acquire("dev-7", 0, CancellationToken.None);
            granted.Add(waiting.IsCompleted);
        };

        var outcome = await rig.Run(rig.DaysCut());

        Assert.Single(rig.Suites);
        Assert.Single(rig.Repo.Dispatched);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal([false], granted);
        Assert.Equal("dev-7", (await waiting!.WaitAsync(TimeSpan.FromSeconds(5))).Holder);
    }
}
