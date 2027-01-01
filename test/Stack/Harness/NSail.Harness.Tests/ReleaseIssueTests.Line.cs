// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// A fix release (`X.Y.Z`, Z above 0) is cut from its line's branch and never from main: the whole suite on that
// branch's tip, a red there a story of the release, and the versions of other lines no measure of it.
public partial class ReleaseIssueTests
{
    const string Line = "release/shop/1.0";

    // Shop's line 1.0 has its branch where `shop/v1.0.0` stands, and main went on with a later version's story.
    static async Task OnALine(RedRig rig)
    {
        await rig.Push((await rig.Head("main"))!, Line);
        await rig.Write("shop/later.txt", "later\n");
        await rig.Commit("app#45: feat(shop): a later version's (#65)");
    }

    // The story fixed on the line by its own PR, which writes the file there, and carried to main by another:
    // Merged — or, not `carried`, in Ready for that carry. The line's tip.
    internal static async Task<string> FixedOnTheLine(RedRig rig, int story, string? file = null, string text = "fixed\n", string line = Line, bool carried = true)
    {
        await Shell.Git(rig.Seed, "fetch", "-q", "origin");
        await Shell.Git(rig.Seed, "checkout", "-q", "--detach", $"origin/{line}");
        await rig.Write(file ?? $"shop/fix-{story}.txt", text);
        var tip = await rig.Commit($"app#{story}: fix(shop): the price (#{80 + story})", line);
        await Shell.Git(rig.Seed, "checkout", "-q", "main");
        rig.Repo.Merged.Add(new PrRef(80 + story, $"app#{story}: fix(shop): the price", $"story/app-{story}", DateTimeOffset.UtcNow, "acme/app", tip, line));
        if (!carried)
        {
            rig.Ctx.Repos.Lines();
            if (rig.Board.Cards.TryGetValue(story, out var owing)) owing.Stage = Stages.Ready;
            else rig.Board.Add(story, "the price", stage: Stages.Ready, labels: ["area:shop"]);
            return tip;
        }
        await rig.Write($"shop/carried-{story}.txt", "fixed\n");
        var carry = await rig.Commit($"app#{story}: fix(shop): the price (#{90 + story})");
        rig.Repo.Merged.Add(new PrRef(90 + story, $"app#{story}: fix(shop): the price", $"story/app-{story}-carry", DateTimeOffset.UtcNow, "acme/app", carry));
        rig.Repo.Bodies[90 + story] = Markers.Carried([80 + story]);
        if (rig.Board.Cards.TryGetValue(story, out var card)) card.Stage = Stages.Merged;
        else rig.Board.Add(story, "the price", stage: Stages.Merged, labels: ["area:shop"]);
        return tip;
    }

    static Task Tag(RedRig rig, string sha, string tag)
    {
        return Shell.Git(rig.Seed, "push", "-q", "origin", $"{sha}:refs/tags/{tag}");
    }

    [FactOn("linux")]
    public async Task AFixIsCutAtTheTipOfItsLinesBranchWhateverMainHolds()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41);
        var main = await rig.Head("main");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        await rig.Run(Asked());
        var outcome = await Out(rig, "shop/v1.0.1");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {tip}, version = 1.0.1 }}"), Assert.Single(rig.Repo.Dispatched));
        // The whole suite, on the line's tip; no day's branch is opened, and neither branch moves.
        Assert.Equal([$"{tip} "], rig.Suites.Select(s => $"{s.Split(' ')[1]} {FilterOf(s)}"));
        Assert.Equal("", await rig.Branch());
        Assert.Equal(tip, await rig.Head(Line));
        Assert.Equal(main, await rig.Head("main"));
        Assert.Contains($"The release job cuts this release: `shop/v1.0.1`, at `{tip[..8]}`.", Said(issue));
        Assert.Contains("**It carries:** #41.", Said(issue));
        Assert.DoesNotContain("#45", Said(issue));
        // The story is in the cut by its merge into the line, which its carry on main is not.
        Assert.Equal(issue.Milestone, rig.Board.Cards[41].Milestone);
        Assert.Equal(Stages.Qa, issue.Stage);
        // The line's verdict is no mark of main's suite, and the day's cut of main is still due.
        Assert.DoesNotContain(rig.Repo.Marks, m => m.Sha == tip);
        Assert.DoesNotContain(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop"));
    }

    // The red is of the line, not of main: a story of the release a builder fixes there, and no red the release job mends.
    [FactOn("linux")]
    public async Task ARedOnAFixsLineIsABugStoryOfTheReleaseAndItsLandingCutsItAgain()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var broken = await FixedOnTheLine(rig, 41, $"tests/{Price}", "red\n");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        var outcome = await rig.Run(Asked());
        var same = await rig.Run(Asked());

        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
        Assert.Equal($"fix: Shop 1.0.1 is red at {broken[..8]} on {Line}", red.Value.Title);
        Assert.Equal(["bug", "area:shop"], red.Value.Labels);
        Assert.Equal(Stages.Analyze, red.Value.Stage);
        Assert.Contains($"`{Line}`'s tip, cut for `shop/v1.0.1`", red.Value.Body);
        Assert.Contains(Price, red.Value.Body);
        Assert.Contains($"it is built on `{Line}`", red.Value.Body);
        Assert.Equal([red.Key], issue.Children);
        // It is the release's by the milestone it wears, and built where the release's stories are.
        Assert.Equal(issue.Milestone, red.Value.Milestone);
        Assert.Equal(Line, (await ReleaseIssues.PatchOf(rig.Board, rig.Repo, rig.Options, red.Key, CancellationToken.None))?.Branch);
        Assert.Contains($"Its suite went red at `{broken[..8]}`, the tip of `{Line}`: the fix is #{red.Key}", Said(issue));
        Assert.Equal($"Shop's suite red at {broken[..8]}, the tip of {Line}: #{red.Key} fixes it there, and release #7 waits for it", outcome.Summary);
        // The red is a story of its scope like any other: the release waits for it, and files no second one.
        Assert.Equal($"release #7 waits for #{red.Key}", same.Summary);
        Assert.True(same.Idle);
        Assert.DoesNotContain(rig.Board.Cards, c => c.Value.Title == ShopRed);
        Assert.Empty(rig.Seats.Took);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);

        var mended = await FixedOnTheLine(rig, red.Key, $"tests/{Price}", "green again\n");
        var again = await rig.Run(Asked());

        Assert.False(again.Failed, again.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {mended}, version = 1.0.1 }}"), Assert.Single(rig.Repo.Dispatched));
        await Out(rig, "shop/v1.0.1");
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // The line holds the story's work and main waits for its carry: the fix is cut, and the story keeps the milestone.
    // With more of it on its way — a PR of it into the line still open, or the story back in Analyze — it is not.
    [TheoryOn("linux")]
    [InlineData("owed", true)]
    [InlineData("carrying", true)]
    [InlineData("more", false)]
    [InlineData("analyze", false)]
    public async Task AFixIsCutWithItsStorysCarryStillOwed(string state, bool cut)
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41, carried: false);
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);
        if (state == "analyze") rig.Board.Cards[41].Stage = Stages.Analyze;
        if (state is "more" or "carrying")
        {
            var carry = state == "carrying";
            rig.Board.Cards[41].Stage = Stages.Review;
            rig.Repo.Open.Add(new PrRef(150, "app#41: fix(shop): the price", carry ? "story/app-41-carry" : "story/app-41", null, "acme/app", null, carry ? "" : Line));
        }

        var outcome = await rig.Run(Asked());

        if (!cut)
        {
            Assert.Equal("release #7 waits for #41", outcome.Summary);
            Assert.Empty(rig.Repo.Dispatched);
            return;
        }
        outcome = await Out(rig, "shop/v1.0.1");
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {tip}, version = 1.0.1 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Equal(issue.Milestone, rig.Board.Cards[41].Milestone);
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Equal(state == "carrying" ? Stages.Review : Stages.Ready, rig.Board.Cards[41].Stage);
    }

    // Resolved with the branch where it was, the red's story fixed nothing there: cut again, the release would run its suite red at every pass.
    [FactOn("linux")]
    public async Task ARedThatStandsWhereItsStoryResolvedIsSaidAndWaitsForAHand()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var broken = await FixedOnTheLine(rig, 41, $"tests/{Price}", "red\n");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);
        await rig.Run(Asked());
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
        red.Value.Stage = Stages.Merged;

        var outcome = await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Contains($"Shop's suite is red again at `{broken[..8]}`, the tip of `{Line}`: #{red.Key}, filed for that red, is resolved and nothing moved the branch", Said(issue));
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
        Assert.Equal([red.Key], issue.Children);
    }

    // A hand closed the red's story with the branch where it was: the same commit's red is not filed a second time.
    [FactOn("linux")]
    public async Task ARedWhoseStoryAHandClosedIsNotFiledAgainAtTheSameCommit()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var broken = await FixedOnTheLine(rig, 41, $"tests/{Price}", "red\n");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);
        await rig.Run(Asked());
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
        red.Value.Stage = Stages.Closed;
        red.Value.ClosedAt = DateTimeOffset.UtcNow;

        var outcome = await rig.Run(Asked());
        await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Single(issue.Comments, c => c.Body.Contains($"Shop's suite is red again at `{broken[..8]}`, the tip of `{Line}`: #{red.Key}, filed for that red, is resolved and nothing moved the branch", StringComparison.Ordinal));
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
    }

    // The red's story is born wearing the release's milestone, which is what makes it the release's, and staged before
    // it is hung. A link the board refuses leaves it so: the release names it and waits for it, and files no second one.
    [FactOn("linux")]
    public async Task ARedTheBoardRefusedToHangIsTheReleasesByItsMilestone()
    {
        using var rig = await Rig();
        await OnALine(rig);
        await FixedOnTheLine(rig, 41, $"tests/{Price}", "red\n");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);
        rig.Board.NextAddChildThrows = new ProviderException("the board refused the link", 502);

        var outcome = await rig.Run(Asked());
        var same = await rig.Run(Asked());

        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title.StartsWith("fix: Shop 1.0.1 is red", StringComparison.Ordinal));
        Assert.Equal(Stages.Analyze, red.Value.Stage);
        Assert.Equal(issue.Milestone, red.Value.Milestone);
        Assert.Empty(issue.Children);
        Assert.Contains($"the fix is #{red.Key}", Said(issue));
        Assert.Contains($"#{red.Key} fixes it there, and release #7 waits for it", outcome.Summary);
        Assert.Equal($"release #7 waits for #{red.Key}", same.Summary);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
    }

    // The red's story stood open already, in no column, which the code host's board answers with a dash: it is staged
    // as one just filed is.
    [FactOn("linux")]
    public async Task AnOpenRedOfTheLineThatStandsInNoColumnIsStaged()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var broken = await FixedOnTheLine(rig, 41, $"tests/{Price}", "red\n");
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);
        var red = rig.Board.Add(90, $"fix: Shop 1.0.1 is red at {broken[..8]} on {Line}", stage: GitHubBoard.StageIn(JsonDocument.Parse("""{"projectItems":null}""").RootElement, 1), labels: ["bug", "area:shop"]);

        await rig.Run(Asked());

        Assert.Equal(issue.Milestone, red.Milestone);
        Assert.Equal(Stages.Analyze, red.Stage);
    }

    // A closed story is in no read of the open ones: it is the fix's by the milestone it wears, as an open one is,
    // and never by what it hangs from.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClosedStoryIsAFixsByTheMilestoneItWearsAndNotByHangingFromItsIssue(bool wears)
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41);
        rig.Board.Cards[41].Stage = Stages.Released;
        rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var issue = Issue(rig, "shop/v1.0.1", scope: wears ? [41] : []);
        issue.Children.Add(41);

        var outcome = await rig.Run(Asked());

        Assert.Equal(!wears, outcome.Failed);
        if (wears) Assert.Contains(tip, Assert.Single(rig.Repo.Dispatched).Inputs);
        else Assert.Contains("it names a version (1.0.1) and no issue wears its milestone nor blocks it", Said(issue));
    }

    // A verdict main's suite left on the commit a line stands at is not the line's: the fix's suite runs whole.
    [FactOn("linux")]
    public async Task AFixsSuiteIsRunThoughMainsSuiteStoodGreenOnTheCommitItsLineIsAt()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41);
        rig.Repo.Marks.Add(new StatusMark(tip, Markers.SuiteContext("shop"), true, DateTimeOffset.UtcNow));
        Issue(rig, "shop/v1.0.1", scope: 41);

        await rig.Run(Asked());

        Assert.Equal([tip], rig.Suites.Select(s => s.Split(' ')[1]));
        Assert.Single(rig.Repo.Dispatched);
    }

    // A line cut before lines had branches gets one at the line's newest tag, from a fix nothing refuses. A story of
    // the fix whose work merged on main alone, or in another repository, is not in what that branch would hold: the
    // fix is not cut without it, nothing runs, no branch is made, and the release waits for a hand with the story named.
    [TheoryOn("linux")]
    [InlineData("acme/app", "`release/shop/1.0` does not hold the work of #41 (merged: `main`), which is in this release's scope")]
    [InlineData("acme/lib", "`release/shop/1.0` does not hold the work of #41 (merged: acme/lib), which is in this release's scope")]
    public async Task AFixWhoseStoryIsNotOnItsLineIsNotCutAndWaitsForAHand(string repo, string why)
    {
        using var rig = await Rig();
        if (repo == "acme/app") await Lands(rig, 41);
        else
        {
            rig.Repo.Merged.Add(new PrRef(61, "app#41: a story", "story/app-41", DateTimeOffset.UtcNow, repo, "abc"));
            rig.Board.Add(41, "a story", stage: Stages.Merged, labels: ["area:shop"]);
        }
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        var outcome = await rig.Run(Asked());
        await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Null(await rig.Head(Line));
        Assert.False(rig.Ctx.Repos.Lined);
        Assert.Contains(why, Assert.Single(issue.Comments).Body);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Equal(issue.Milestone, rig.Board.Cards[41].Milestone);
        Assert.Empty(rig.Suites);
        Assert.Empty(rig.Repo.Dispatched);
    }

    [TheoryOn("linux")]
    [InlineData("1.0.1", "shop/v1.0.2", "`shop/v1.0.1` is under the newest version of its line, `shop/v1.0.2`")]
    [InlineData("2.3.1", null, "it is a fix of 2.3, cut from `release/shop/2.3`, and Shop has neither that branch nor a version of that line to make it at")]
    public async Task AFixThatCannotBeCutFromItsLineIsSaidAndWaitsForAHand(string version, string? tagged, string why)
    {
        using var rig = await Rig();
        await OnALine(rig);
        await FixedOnTheLine(rig, 41);
        if (tagged is not null) await Tag(rig, (await rig.Head(Line))!, tagged);
        var issue = Issue(rig, $"shop/v{version}", scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Contains(why, Assert.Single(issue.Comments).Body);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Empty(rig.Suites);
    }

    // A version of the line published from a commit its branch does not hold: a fix cut from the branch would lack it.
    [FactOn("linux")]
    public async Task AFixWhoseLinesBranchLacksTheLinesNewestVersionIsSaidAndWaitsForAHand()
    {
        using var rig = await Rig();
        await OnALine(rig);
        await Tag(rig, (await rig.Head("main"))!, "shop/v1.0.1");
        await FixedOnTheLine(rig, 41);
        var issue = Issue(rig, "shop/v1.0.2", scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Contains("`release/shop/1.0` does not hold `shop/v1.0.1`, the newest version of its line", Assert.Single(issue.Comments).Body);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Empty(rig.Suites);
    }

    // The code host shows one release as the repository's latest: a fix under the product's highest version is not it.
    [TheoryOn("linux")]
    [InlineData("shop/v1.1.0", false)]
    [InlineData(null, true)]
    public async Task AFixUnderTheProductsHighestVersionIsNotPublishedAsTheLatestRelease(string? higher, bool latest)
    {
        using var rig = await Packing();
        await rig.Commit("chore: the solution (#2)");
        await OnALine(rig);
        if (higher is not null) await Tag(rig, (await rig.Head("main"))!, higher);
        await FixedOnTheLine(rig, 41);
        Issue(rig, "shop/v1.0.1", scope: 41);
        var job = new ReleaseJob(Asked(), rig.Ctx, new JobHistory(Path.Combine(rig.Root, "history"))) { Feeds = new HttpClient(new Feed()) };

        var outcome = await job.Run(1, rig.Log, CancellationToken.None);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(latest, rig.Repo.Latest["shop/v1.0.1"]);
    }

    const string Unasked = "nothing is published: Shop has a line's branch (`release/shop/1.0`), and what it publishes from then on is a release issue's, by the version the issue names";

    // Once a product has a line's branch, what main holds is one line among others: the day's cut runs its suite and
    // publishes nothing, numbered by no one.
    [FactOn("linux")]
    public async Task OnceAProductHasALinesBranchTheDaysCutRunsItsSuiteAndPublishesNothing()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var head = (await rig.Head("main"))!;

        var outcome = await rig.Run(rig.DaysCut());

        Assert.Equal($"suite green at {head[..8]} — {Unasked}", outcome.Summary);
        Assert.False(outcome.Failed);
        Assert.Single(rig.Suites);
        Assert.Empty(rig.Repo.Dispatched);
    }

    // The same day's cut gone red sends no last green to the workflow either.
    [FactOn("linux")]
    public async Task OnceAProductHasALinesBranchARedDaysCutSendsNoLastGreen()
    {
        using var rig = await Rig();
        var green = await Lands(rig, 41);
        await rig.Repo.SetStatus(green, Markers.SuiteContext("shop"), "success", "green");
        await rig.Push(green, Line);
        await rig.Break();

        // The red's mend, which follows, is not this test's: it ends at the analyst no one seated.
        await Record.ExceptionAsync(() => rig.Run(rig.DaysCut()));

        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains(rig.Board.Cards.Values, c => c.Title.StartsWith(ShopRed, StringComparison.Ordinal));
    }

    // A red's fix green on main ends there: the day's branch that holds the red is not cut.
    [FactOn("linux")]
    public async Task OnceAProductHasALinesBranchARedsFixIsMendedOnMainAndNothingIsCut()
    {
        using var rig = await Rig();
        await rig.Push((await rig.Head("main"))!, Line);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        var red = rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Contains(Unasked, outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.NotNull(red.ClosedAt);
        Assert.Equal(broken, await rig.Head("release/shop/20261222"));
    }

    // An issue with no version asks for whatever main holds, numbered on its own: refused once the product has a line.
    [FactOn("linux")]
    public async Task OnceAProductHasALinesBranchAnIssueWithNoVersionIsNotCutAndWaitsForAHand()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var issue = Issue(rig);

        var outcome = await rig.Run(Asked());
        await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains("it names no version, and Shop has a line's branch", Assert.Single(issue.Comments).Body);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Empty(rig.Suites);
    }

    // A later line's versions are no measure of a fix: it is the next of its own line.
    [FactOn("linux")]
    public async Task AFixIsCutThoughALaterLineOfItsProductPublished()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41);
        await Tag(rig, (await rig.Head("main"))!, "shop/v1.1.0");
        rig.Repo.Older.Add(rig.Repo.Newest!);
        rig.Repo.Newest = new Release("shop/v1.1.0", DateTimeOffset.UtcNow);
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        await rig.Run(Asked());
        var outcome = await Out(rig, "shop/v1.0.1");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Contains(tip, Assert.Single(rig.Repo.Dispatched).Inputs);
        Assert.Contains("**It carries:** #41.", Said(issue));
    }

    // Main's verdict of the check a cut needs says nothing of a line: the check's suite runs on the line's tip, in the cut.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCheckAFixsCutNeedsIsRunOnItsLinesTipWhateverItSaysOfMain(bool configured)
    {
        using var rig = await Rig();
        rig.Options.Workers["release"].Needs = "Integration";
        if (configured) rig.Options.Workers["integration"] = new WorkerOptions { Type = "Release", Product = "Integration", Command = Path.Combine(rig.Root, "suite.sh") };
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 41);
        rig.Repo.Marks.Add(new StatusMark((await rig.Head("main"))!, Markers.SuiteContext("integration"), false, DateTimeOffset.UtcNow));
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.Equal(!configured, outcome.Failed);
        Assert.Equal(configured ? [tip, tip] : [tip], rig.Suites.Select(s => s.Split(' ')[1]));
        Assert.Equal(configured ? 1 : 0, rig.Repo.Dispatched.Count);
        Assert.Equal(!configured, issue.Labels.Contains(Labels.Hand));
        if (!configured) Assert.Contains($"its cut needs Integration's suite on `{Line}`, and no worker of this machine's configuration runs that suite", Said(issue));
        Assert.DoesNotContain(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration"));
    }

    // A fix published on its line is the product's newest release by date and is not on main: what main's
    // next version carries is counted from the newest release main holds.
    [FactOn("linux")]
    public async Task AVersionCutFromMainFollowsTheNewestReleaseMainHoldsAndNoFixOfALine()
    {
        using var rig = await Rig();
        await rig.Push((await rig.Head("main"))!, Line);
        await Lands(rig, 42);
        await Tag(rig, (await rig.Head("main"))!, "shop/v1.1.0");
        var tip = await FixedOnTheLine(rig, 41);
        await Tag(rig, tip, "shop/v1.0.1");
        rig.Repo.Older.AddRange([new Release("shop/v1.1.0", DateTimeOffset.UtcNow.AddHours(-2)), rig.Repo.Newest!]);
        rig.Repo.Newest = new Release("shop/v1.0.1", DateTimeOffset.UtcNow);
        var head = await Lands(rig, 43);
        var issue = Issue(rig, "shop/v1.2", scope: 43);

        await rig.Run(Asked());
        var outcome = await Out(rig, "shop/v1.2.0");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.2.0 }}"), Assert.Single(rig.Repo.Dispatched));
        var carried = Said(issue).Split("**It carries:**")[1].Split('\n')[0];
        Assert.Contains("#41", carried);
        Assert.Contains("#43", carried);
        Assert.DoesNotContain("#42", carried);
    }

    // "Already published" is said of a fix within its line: a later line's versions make no fix of an earlier one a cut
    // already made. A version under the product's newest of a line it never had is one no cut will make.
    [Theory]
    [InlineData("shop/v1.3.2", "shop/v1.4.0,shop/v1.3.1", false)]
    [InlineData("shop/v1.3.1", "shop/v1.4.0,shop/v1.3.1", true)]
    [InlineData("shop/v1.3.0", "shop/v1.4.0,shop/v1.3.1", true)]
    [InlineData("shop/v1.2.1", "shop/v1.4.0", true)]
    [InlineData("shop/v1.2.0", "shop/v1.4.0", true)]
    [InlineData("shop/v1.4.1", "shop/v1.4.0", false)]
    public async Task AFixsMilestoneIsStillToPublishUntilItsOwnLinePublishesIt(string milestone, string tags, bool published)
    {
        var board = new MemoryBoard();
        board.Plan(milestone);

        var unfiled = await Unfiled(board, null, tags.Split(','));

        Assert.Equal(published, Assert.Single(unfiled).Published);
    }

    // The release issue of a fix of an earlier line waits for its stories and is cut as any other, while a later line is out.
    [Theory]
    [InlineData("Ready", false)]
    [InlineData("Merged", true)]
    public void AFixOfAnEarlierLineHoldsItsStoriesAndIsCutWhileALaterLineIsOut(string stage, bool cut)
    {
        var plan = Plan(new Fixture().Story(3, stage, "area:shop").Wears(3, "shop/v1.3.2").Story(7, "Ready", Release).Wears(7, "shop/v1.3.2").Tagged("shop/v1.4.0").Tagged("shop/v1.3.1"));

        Assert.Equal(cut, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        Assert.Equal(!cut, plan.Notes.Any(n => n.EndsWith(" waits for #3", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("never had the line", StringComparison.Ordinal));
    }

    // A story that owes main and that no builder's plan holds is named in the plan, with why; the release that waits
    // for a closed one is owed the word that says what settles it.
    [Fact]
    public void ADebtToMainNoBuilderCarriesIsSaidInThePlanAndOwedToTheReleaseThatWaitsForIt()
    {
        var board = new Fixture().Story(4, "Merged", "area:shop").Story(5, "Ready", "area:shop", subs: 2).Story(1, "Ready", "area:shop").Story(8, "Ready", "release,area:shop").Wears(8, "shop/v1.4")
            .OwesMain(4, "release/shop/1.3").OwesMain(5, "release/shop/1.3").OwesMain(1, "release/shop/1.3").OwesMain(6, "release/shop/1.2");

        var plan = Plan(board);
        var snapshot = board.Build();
        var words = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Words(new HarnessTexts());

        Assert.Contains("#4 owes main the fix it merged into `release/shop/1.3`, and no builder carries it: it stands in Merged — back in Ready with no sub-issue its carry is made, or it wears `no-carry`", plan.Notes);
        Assert.Contains(plan.Notes, n => n.StartsWith("#5 owes main", StringComparison.Ordinal) && n.Contains("it has sub-issues", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.StartsWith("#6 owes main", StringComparison.Ordinal) && n.Contains("it is closed", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#1 owes main", StringComparison.Ordinal));
        var word = Assert.Single(words, w => w.Marker == Markers.ReleaseLacks(6));
        Assert.Equal(8, word.Release);
        Assert.StartsWith("This release waits for #6, which is closed: its fix merged into `release/shop/1.2`", word.Text);
    }

    // A story of the scope merged in the pinned repository is in the release once main's pin carries the merge: Merged
    // before that, main does not hold its work, and a cut from main would publish without it.
    [FactOn("linux")]
    public async Task AScopeStoryMergedInAPinnedRepositoryIsWaitedForUntilMainHoldsItsPin()
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        rig.Board.Add(46, "the library's part", stage: Stages.Merged, labels: ["area:lib"]);
        rig.LibRepo.Merges[46] = new Merge("libfix", DateTimeOffset.UtcNow.AddMinutes(-2));
        Issue(rig, "shop/v1.1", scope: [45, 46]);

        var waiting = await rig.Run(Asked());
        await rig.Write(RedRig.Pin, "<V>1.0.1</V>\n");
        await rig.Commit("stack: v1.0.1 (#80)");
        await rig.Run(Asked());

        Assert.Equal("release #7 waits for #46: main does not hold yet the pin that carries its merge", waiting.Summary);
        Assert.True(waiting.Idle);
        Assert.Single(rig.Repo.Dispatched);
    }

    // A story of the fix that ended with no PR is not skipped: its work is the commit its analysis named, which the
    // line's tip must hold; with none named, or one the branch lacks, the fix is not cut and the story is named.
    // So is one that wears no milestone and was left under a closed red of the release's.
    [TheoryOn("linux")]
    [InlineData("none", "#41 (no PR of it merged, and its analysis named no commit)")]
    [InlineData("left", "#41 (no PR of it merged, and its analysis named no commit)")]
    [InlineData("main", "#41 (no PR of it merged, and the branch lacks the commit its analysis named)")]
    [InlineData("line", null)]
    // Main's commit, which the line holds as another: the same change brought there by another story's PR.
    [InlineData("same", null)]
    public async Task AStoryOfAFixThatEndedWithNoPrIsHeldByTheLineOrTheFixIsNotCut(string named, string? astray)
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = await FixedOnTheLine(rig, 42);
        var done = rig.Board.Add(41, "done with no PR", stage: Stages.Closed, labels: ["area:shop"], closedAt: DateTimeOffset.UtcNow);
        if (named == "same")
        {
            await rig.Write("shop/fix-42.txt", "fixed\n");
            await rig.Commit("app#44: fix(shop): the price, on main (#95)");
        }
        if (named is "main" or "line" or "same") done.Comments.Add(new(DateTimeOffset.UtcNow, $"Done.\n{Markers.Fix([named == "line" ? tip : (await rig.Head("main"))!])}", rig.Board.Actor));
        var issue = Issue(rig, "shop/v1.0.1", scope: named == "left" ? [42] : [41, 42]);
        if (named == "left")
        {
            var red = rig.Board.Add(30, RedRig.ShopRed, stage: Stages.Closed, labels: ["p1"], closedAt: DateTimeOffset.UtcNow);
            red.Milestone = issue.Milestone;
            red.Children.Add(41);
        }

        var outcome = await rig.Run(Asked());

        Assert.Equal(astray is null, rig.Repo.Dispatched.Count == 1);
        if (astray is not null) Assert.Contains($"`{Line}` does not hold the work of {astray}", Said(issue));
    }

    // A release that opens a line is cut from main: under its lock the code host is asked what main is owed, whatever
    // this process saw of lines, and the release waits while a fix of an earlier line is not carried.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReleaseThatOpensALineAsksTheCodeHostWhatMainIsOwedBeforeItIsCut(bool waived)
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        rig.Board.Add(41, "a fix of 1.0", stage: Stages.Ready, labels: waived ? ["area:shop", Labels.NoCarry] : ["area:shop"]);
        rig.Repo.Merged.Add(new PrRef(88, "app#41: fix(shop): the price", "story/app-41", DateTimeOffset.UtcNow.AddMinutes(-10), "acme/app", "abc", Line));
        Issue(rig, "shop/v1.1", scope: 45);

        var outcome = await rig.Run(Asked());

        Assert.False(rig.Ctx.Repos.Lined);
        Assert.Equal(waived, rig.Repo.Dispatched.Count == 1);
        if (!waived) Assert.Equal("release #7 waits for #41: main lacks the fix of 1.0", outcome.Summary);
    }

    // A fix that enters an earlier line after the cut began is not in it: asked again right before the release leaves,
    // nothing is published from that cut, the issue says so once and stays armed.
    [FactOn("linux")]
    public async Task AFixThatEntersAnEarlierLineWhileALaterVersionIsCutKeepsItFromPublishing()
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        rig.Board.Add(41, "a fix of 1.0", stage: Stages.Ready, labels: ["area:shop"]);
        var issue = Issue(rig, "shop/v1.1", scope: 45);
        rig.Repo.Marking = context =>
        {
            if (context.EndsWith("/held", StringComparison.Ordinal) && rig.Repo.Merged.All(pr => pr.Number != 88))
            {
                rig.Repo.Merged.Add(new PrRef(88, "app#41: fix(shop): the price", "story/app-41", DateTimeOffset.UtcNow, "acme/app", "abc", Line));
            }
        };

        var outcome = await rig.Run(Asked());
        await rig.Run(Asked());

        Assert.Equal("release #7 is not published from this cut: it does not hold the fix #41 merged into 1.0 — cut again from main once that holds its carry", outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOvertaken("abc"), StringComparison.Ordinal));
    }

    // A story merged into the earlier line again, while a later cut runs, is said on the issue as its first merge was.
    [FactOn("linux")]
    public async Task ASecondMergeOfAStoryIntoAnEarlierLineDuringALaterCutIsSaidToo()
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        rig.Board.Add(41, "a fix of 1.0", stage: Stages.Ready, labels: ["area:shop"]);
        var issue = Issue(rig, "shop/v1.1", scope: 45);
        var merges = new Queue<PrRef>([new PrRef(88, "app#41: fix(shop): the price", "story/app-41", DateTimeOffset.UtcNow.AddMinutes(-10), "acme/app", "abc", Line),
            new PrRef(90, "app#41: fix(shop): the price, again", "story/app-41", DateTimeOffset.UtcNow, "acme/app", "def", Line)]);
        var cuts = 0;
        rig.Repo.Marking = context =>
        {
            if (context.EndsWith("/held", StringComparison.Ordinal) && rig.Repo.Merged.Count(pr => pr.Base == Line) < cuts) rig.Repo.Merged.Add(merges.Dequeue());
        };

        cuts = 1;
        await rig.Run(Asked());
        await rig.Write("shop/carried.txt", "fixed\n");
        var carry = await rig.Commit("app#41: fix(shop): the price (#89)", "main");
        rig.Repo.Merged.Add(new PrRef(89, "app#41: fix(shop): the price", "story/app-41-carry", DateTimeOffset.UtcNow, "acme/app", carry));
        rig.Repo.Bodies[89] = Markers.Carried([88]);
        cuts = 2;
        var outcome = await rig.Run(Asked());

        Assert.Equal("release #7 is not published from this cut: it does not hold the fix #41 merged into 1.0 — cut again from main once that holds its carry", outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOvertaken("abc"), StringComparison.Ordinal));
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOvertaken("def"), StringComparison.Ordinal));
    }

    // A fix whose line's tip still carries the line's earlier version has nothing to publish: said at once, `hand`.
    [FactOn("linux")]
    public async Task AFixWhoseLinesTipStillCarriesTheEarlierVersionIsSaidAtOnce()
    {
        using var rig = await Rig();
        await OnALine(rig);
        var tip = (await rig.Head(Line))!;
        await Tag(rig, tip, "shop/v1.0.0");
        rig.Board.Add(41, "ended with no change", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: ["area:shop"]);
        rig.Board.Cards[41].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Done.\n{Markers.Fix([tip])}", "harness"));
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.True(outcome.Failed, outcome.Summary);
        Assert.Contains($"`{tip[..8]}` was already published as `shop/v1.0.0`, and `{Line}` holds nothing new for shop since", Said(issue));
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Empty(rig.Suites);
    }

    // A story of a fix worked again on main since its merge into the line: the line's tip holds the earlier merge and
    // not that work, so the fix is not cut over it.
    [FactOn("linux")]
    public async Task AFixIsNotCutOverAStoryWorkedAgainOnMainSinceItsMergeIntoTheLine()
    {
        using var rig = await Rig();
        await OnALine(rig);
        await FixedOnTheLine(rig, 41);
        await rig.Write("shop/again.txt", "again\n");
        await rig.Land("app#41: fix(shop): the price, again", 99, 41);
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        await rig.Run(Asked());

        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains($"`{Line}` does not hold the work of #41 (merged: `{Line}`, `main`)", Said(issue));
    }

    // A fix of 1.0 merged into its line and carried to the default branch by a commit of `branch`: nothing is owed.
    static async Task<string> Carried(RedRig rig, string branch = "main")
    {
        rig.Board.Add(41, "a fix of 1.0", stage: Stages.Merged, labels: ["area:shop"]);
        await rig.Write("shop/carried.txt", "fixed\n");
        var carry = await rig.Commit("app#41: fix(shop): the price (#89)", branch);
        rig.Repo.Merged.Add(new PrRef(88, "app#41: fix(shop): the price", "story/app-41", DateTimeOffset.UtcNow.AddMinutes(-10), "acme/app", "abc", Line));
        rig.Repo.Merged.Add(new PrRef(89, "app#41: fix(shop): the price", "story/app-41-carry", DateTimeOffset.UtcNow, "acme/app", carry));
        rig.Repo.Bodies[89] = Markers.Carried([88]);
        return carry;
    }

    // A carry that lands while the suite runs settles the debt, and the commit the suite ran on still lacks the
    // fix: nothing is published from it, and the next job cuts the head that holds it.
    [FactOn("linux")]
    public async Task ACarryThatLandsWhileALaterVersionIsCutKeepsThatCutFromPublishing()
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        var issue = Issue(rig, "shop/v1.1", scope: 45);
        var carry = await Carried(rig, "later");
        await Shell.Git(rig.Seed, "reset", "-q", "--hard", "HEAD~1");
        var landed = rig.Repo.Merged.Where(pr => pr.Number is 88 or 89).ToList();
        rig.Repo.Merged.RemoveAll(landed.Contains);
        rig.Repo.Marking = context =>
        {
            if (context.EndsWith("/held", StringComparison.Ordinal) && !rig.Repo.Merged.Contains(landed[0])) rig.Repo.Merged.AddRange(landed);
        };

        var outcome = await rig.Run(Asked());
        var early = rig.Repo.Dispatched.Count;
        await rig.Push(carry, "main");
        await rig.Run(Asked());

        Assert.Equal("release #7 is not published from this cut: it does not hold the fix #41 merged into 1.0 — cut again from main once that holds its carry", outcome.Summary);
        Assert.Equal(0, early);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {carry}, version = 1.1.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOvertaken(carry), StringComparison.Ordinal));
    }

    // The check a cut needs stands green on a commit from before the carry landed: the release is not cut there,
    // the check is asked for on the head, and its green there cuts it.
    [FactOn("linux")]
    public async Task AReleaseIsNotCutWhereItsCheckStoodGreenBeforeTheCarryOfAnEarlierLinesFixLanded()
    {
        using var rig = await Rig();
        var green = await Lands(rig, 45);
        Issue(rig, "shop/v1.1", scope: 45);
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(green, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var head = await Carried(rig);

        var outcome = await rig.Run(Asked());
        var early = rig.Repo.Dispatched.Count;
        rig.Repo.Marks.Add(new StatusMark(head, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        await rig.Run(Asked());

        Assert.Equal($"Integration's suite stands green at {green[..8]}, which does not hold the carry of #41, a fix of 1.0: asked for at {head[..8]} — shop's cut waits for its green", outcome.Summary);
        Assert.Equal(0, early);
        Assert.Equal(head, Assert.Single(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration")).Sha);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.1.0 }}"), Assert.Single(rig.Repo.Dispatched));
    }

    // A day branch opened before the carry landed never holds it: the red's fix is not carried to it and nothing
    // is cut from it — the red closes on main's green and the release is cut from main, which holds the carry.
    [FactOn("linux")]
    public async Task ADayBranchOpenedBeforeTheCarryOfAnEarlierLinesFixLandedIsNotCut()
    {
        using var rig = await Rig();
        await Lands(rig, 45);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        var red = rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        var issue = Issue(rig, "shop/v1.1", stage: Stages.InProgress, scope: 45);
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        await Carried(rig);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var head = await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));
        var early = rig.Repo.Dispatched.Count;
        await rig.Run(Asked());

        Assert.EndsWith("; release/shop/20261222 does not hold the fix #41 merged into 1.0, and release #7 is cut from main — #5 closed", outcome.Summary);
        Assert.Equal(0, early);
        Assert.NotNull(red.ClosedAt);
        Assert.Equal(broken, await rig.Head("release/shop/20261222"));
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.1.0 }}"), Assert.Single(rig.Repo.Dispatched));
    }

    // A product that has a line's branch publishes by its release issues alone: the plan says so on every pass,
    // with the branch, and of no product that has none.
    [Fact]
    public void AProductThatHasALinesBranchIsSaidInThePlanWithTheBranch()
    {
        var plan = Plan(new Fixture().Story(3, "Ready", "area:shop").Branch("release/shop/1.3").Branch("release/shop/1.4").Branch("release/pos/2.0"));

        Assert.Contains("Shop has a line's branch (`release/shop/1.3`, `release/shop/1.4`): only a release issue that names its version publishes Shop — the day's cut, a red's cut and a preview publish nothing", plan.Notes);
        Assert.Single(plan.Notes, n => n.Contains("has a line's branch", StringComparison.Ordinal));
    }

    // What QA finds in a fix hangs from its release issue. Wearing the fix's milestone it is the fix's scope and holds
    // its cut; wearing none it holds nothing, and the plan says it is no scope.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFindingHungFromAFixsReleaseIssueIsItsScopeOnlyWhereItWearsItsMilestone(bool wears)
    {
        var board = new Fixture().Story(3, "Ready", "area:shop,bug", parent: 7).Story(7, "Ready", Release, title: "Shop 1.3.2", subs: 1).Wears(7, "shop/v1.3.2").Tagged("shop/v1.3.1");

        var plan = Plan(wears ? board.Wears(3, "shop/v1.3.2") : board);

        Assert.Equal(!wears, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        Assert.Equal(wears, plan.Notes.Contains("release #7 (Shop 1.3.2) waits for #3"));
        Assert.Equal(!wears, plan.Notes.Contains("release #7 (Shop 1.3.2): #3 hangs from it and wears another milestone or none — no scope of the release, which is the issues that wear its milestone"));
    }

    // A version under the product's newest, of a line it never had, is refused in the plan's notes; one whose line is
    // there — among the newest releases, or as the code host said of it — is a cut already made, and nothing is said.
    [Theory]
    [InlineData("shop/v1.2.0", null, true)]
    [InlineData("shop/v1.2.1", null, true)]
    [InlineData("shop/v1.2.1", "1.2.4", false)]
    [InlineData("shop/v1.4.0", null, false)]
    [InlineData("shop/v1.5.0", null, false)]
    public void AVersionOfALineTheProductNeverHadIsSaidInThePlanAndGetsNoIssue(string milestone, string? line, bool said)
    {
        var board = new Fixture().Story(3, "Ready", "area:shop").Wears(3, milestone).Tagged("shop/v1.4.0");

        var plan = Plan(line is null ? board : board.Line("shop/1.2", line));

        var note = $"milestone `{milestone}` reads as Shop {milestone["shop/v".Length..]}, under Shop's newest version 1.4.0, and Shop never had the line 1.2 (no `release/shop/1.2`, no version of it): it is not cut";
        Assert.Equal(said, plan.Notes.Contains(note));
    }

    // A line the newest page of releases does not name is asked for by its tags, once, where an open milestone names a
    // version of it under the product's newest: then by its branch. One the repository has neither of is no line.
    [Theory]
    [InlineData("shop/v1.3.1", false, "1.3.1")]
    [InlineData(null, true, "")]
    [InlineData(null, false, null)]
    public async Task ALineTheNewestReleasesDoNotNameIsAskedForWhereAMilestoneNamesAVersionOfIt(string? tag, bool branch, string? line)
    {
        var asked = new List<string>();
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["NewestTag"] = a =>
            {
                asked.Add((string)a[0]!);
                return Task.FromResult(tag);
            },
            ["Head"] = a =>
            {
                asked.Add((string)a[0]!);
                return branch ? Task.FromResult("abc") : throw new ProviderException("no such branch", 404);
            },
        }), options.Repositories[0])]);
        var reader = new SnapshotReader(new MemoryBoard(), repos, null!, options);
        IReadOnlyList<Milestone> milestones = [new Milestone(1, "shop/v1.3.2"), new Milestone(2, "shop/v1.4.1"), new Milestone(3, "shop/v1.5.0"), new Milestone(4, "Sprint 12")];
        IReadOnlyList<Release> releases = [new Release("shop/v1.4.0", DateTimeOffset.UtcNow)];

        var lines = await reader.ReadLines(releases, milestones, new Dictionary<string, string>());
        var again = await reader.ReadLines(releases, milestones, new Dictionary<string, string>());

        Assert.Equal(line is null ? [] : [new KeyValuePair<string, string>("Shop/1.3", line)], lines);
        Assert.Equal(lines, again);
        Assert.Equal(tag is not null ? ["shop/v1.3."] : ["shop/v1.3.", "release/shop/1.3"], asked);
    }
}
