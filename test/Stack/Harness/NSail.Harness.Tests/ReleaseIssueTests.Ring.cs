// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Workers;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// A release of a product whose releases have rings: a build published before its version, the ring that takes it and
// the stories walked there. Every pass here is a harness that has just started, so each turn is read from the issue
// and from Ops alone.
public partial class ReleaseIssueTests
{
    const string Rc1 = "shop/v1.3.0-rc.1";
    const string Rc2 = "shop/v1.3.0-rc.2";
    const string Line13 = "release/shop/1.3";
    internal const string RingUrl = "https://r7.shop.test";

    internal sealed class RingRig(RedRig rig) : IDisposable
    {
        public RedRig Rig => rig;
        public RingOps Ops { get; } = new();
        public RingLocks Locks { get; } = new();
        public HandClock Clock { get; } = new(DateTimeOffset.UtcNow);
        public MemoryBoard.Card Release => rig.Board.Cards[7];

        public void Dispose()
        {
            Ops.Dispose();
            rig.Dispose();
        }

        // Stamped: its version's ship has walked over the board, as the pass reads it.
        public async Task<ReleaseIssues> Tree(bool stamped = false)
        {
            var o = rig.Options;
            var issues = await rig.Board.Stories();
            return new ReleaseIssues(issues, o.Board.ReleaseLabel, ReleaseIssues.Products(o), new HashSet<int>(), i => ReleaseJob.IsSuiteRed(o, i.Title))
            {
                Prefixes = ReleaseIssues.PrefixesOf(o.Workers.Values.Where(w => w.Type == "Release")),
                Milestones = await rig.Board.Milestones(),
                Rings = ReleaseIssues.RingsOf(o),
                Stamped = new HashSet<int>(stamped ? [7] : []),
                Runs = await ReleaseRun.All(rig.Board, o, new Markers(o.ReviewMarker, o.MarkerAuthors), rig.Repo.Login, issues, CancellationToken.None),
            };
        }

        // What a pass does with the rings, by a harness with nothing in memory: the notes it leaves in the plan.
        public async Task<string> Pass(string machine = "box")
        {
            var notes = await Keep(machine);
            Assert.DoesNotContain("7", Locks.Held.Keys);
            return notes;
        }

        // The same, whoever holds the release's lock.
        public async Task<string> Keep(string machine)
        {
            var o = rig.Options;
            var due = (await Tree()).Ringed();
            rig.Board.Clock = Clock.GetUtcNow();
            var rings = new ReleaseRings(rig.Board, Locks, Ops.Client(o.Ops, time: Clock), new Markers(o.ReviewMarker, o.MarkerAuthors), rig.Repo.Login, o, NullLogger.Instance, Clock);
            var notes = await rings.Keep(due, new LockHolder(machine, "rings", "Rings", Clock.GetUtcNow(), machine), CancellationToken.None);
            rig.Board.Clock = null;
            return string.Join("\n", notes);
        }

        // Release #7 as its job cut it, its build out and walked over the board: the commit it was cut at.
        public async Task<string> Builds(string tag)
        {
            await rig.Run(Asked());
            await Out(rig, tag);
            await Ship(tag);
            return Pressed(Release);
        }

        // The harness died right after what it asked of Ops: its last word was never written.
        public void Unsay()
        {
            Release.Comments.RemoveAt(Release.Comments.Count - 1);
        }

        // Which of the ring's words the issue carries, in order.
        public string Words
        {
            get
            {
                return string.Join(" ", Release.Comments.Select(c => Markers.RingAskedOf(c.Body) is not null ? "asked" : Markers.ReleaseRingOf(c.Body) is not null ? "up" : Markers.RingFailedOf(c.Body) is not null ? "failed"
                    : c.Body.Contains(Markers.RingHeld, StringComparison.Ordinal) ? "held" : c.Body.Contains(Markers.RingGone, StringComparison.Ordinal) ? "gone" : "").Where(w => w.Length > 0));
            }
        }

        public async Task<JobOutcome> Ship(string tag)
        {
            return await new ShipJob(new WorkItem(WorkKind.Ship, null, null, "release", $"{tag} built", "release-shop.yml", Worker: "release", ProductName: "Shop", Tag: tag), rig.Ctx).Run(1, rig.Log, CancellationToken.None);
        }
    }

    static RingRig Ringing(RedRig rig, RingOptions? ring = null)
    {
        rig.Options.Board.ReleaseLabel = "release";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"], Tenant = "https://test.shop.test", Ring = ring ?? new RingOptions() };
        rig.Options.Products["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"] };
        rig.Options.Ops = RingOps.Options();
        return new RingRig(rig);
    }

    internal static async Task<RingRig> RingedRig(RingOptions? ring = null)
    {
        var rig = Ringing(new RedRig(), ring);
        await rig.Rig.Start();
        return rig;
    }

    // Release #7 with its build said, on a board alone.
    static async Task<RingRig> Built(RingOptions? ring = null, string? milestone = M13, string tag = Rc1)
    {
        var rig = Ringing(new RedRig(), ring);
        var issue = Issue(rig.Rig, milestone, stage: Stages.InProgress);
        rig.Rig.Board.Clock = rig.Clock.GetUtcNow();
        await rig.Rig.Board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(tag, "abcdef1234567890")}");
        rig.Rig.Board.Clock = null;
        issue.Labels.Remove(Labels.Hand);
        return rig;
    }

    // The build goes out as a pre-release of the version, and the issue stays in its cut: nothing says it published.
    [FactOn("linux")]
    public async Task ARingedReleasesCutPublishesABuildOfItsVersionAndOpensItsLineThere()
    {
        using var rig = await RingedRig();
        var head = await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);

        await rig.Rig.Run(Asked());
        var outcome = await Out(rig.Rig, Rc1);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0-rc.1 }}"), Assert.Single(rig.Rig.Repo.Dispatched));
        Assert.Contains($"Built `{Rc1}` at `{head[..8]}`", Said(issue));
        Assert.Contains("**It carries:** #41.", Said(issue));
        Assert.Contains(Markers.ReleaseBuilt(Rc1, head), Said(issue));
        Assert.DoesNotContain(Markers.ReleasePublished, Said(issue));
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Equal(head, await rig.Rig.Head("release/shop/1.3"));
        // The build stands: another job of the issue makes none beside it.
        var again = await rig.Rig.Run(Asked());
        Assert.True(again.Idle);
        Assert.Single(rig.Rig.Repo.Dispatched);
    }

    // The job stopped after the build's tag and before its word: the next one says it, and publishes nothing again.
    [FactOn("linux")]
    public async Task ABuildWhoseJobStoppedBeforeSayingItIsSaidByTheNextOne()
    {
        using var rig = await RingedRig();
        var head = await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, stage: Stages.InProgress, scope: 41);
        var token = Path.Combine(rig.Rig.Root, "token");
        await File.WriteAllTextAsync(token, "s3cret\n");
        rig.Rig.Options.Registry = new RegistryOptions { User = "acme-bot", TokenFile = token };
        rig.Rig.Options.Workers["release"].Image = new ImageOptions();
        await rig.Rig.Board.Comment(7, $"The release job cuts this release.\n{Markers.ReleaseStarted(head)}");
        await rig.Rig.Released(Rc1, head);

        var outcome = await rig.Rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Empty(rig.Rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => Markers.ReleaseBuiltOf(c.Body) == (Rc1, head));
        Assert.Equal(head, await rig.Rig.Head("release/shop/1.3"));
    }

    // A preview is a build of what the default branch holds, numbered for its issue, whatever lines the product has.
    [FactOn("linux")]
    public async Task ARingedPreviewIsABuildNumberedForItsIssue()
    {
        using var rig = await RingedRig();
        var head = await Lands(rig.Rig, 41);
        await rig.Rig.Push(head, "release/shop/1.0");
        var issue = Issue(rig.Rig);

        await rig.Rig.Run(Asked());
        var tag = $"shop/v{Markers.ReleaseDispatchedOf(issue.Comments.Last(c => Markers.ReleaseDispatchedOf(c.Body) is not null).Body)!.Value.Version}";
        var outcome = await Out(rig.Rig, tag);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Matches(@"^shop/v\d+\.\d+\.\d+-preview\.7$", tag);
        Assert.Contains(Markers.ReleaseBuilt(tag, head), Said(issue));
        Assert.Contains("A preview is walked by whoever asked for it", Said(issue));
        Assert.Empty((await rig.Tree()).Unshipped());
        Assert.Equal(tag["shop/v".Length..], Assert.Single((await rig.Tree()).Ringed()).Version);
    }

    // What a ring cannot run is refused before anything is published.
    [FactOn("linux")]
    public async Task ACommitThatPinsLessThanARingNeedsIsNotCut()
    {
        using var rig = await RingedRig(new RingOptions { Needs = new RingNeedsOptions { Repository = Lib, Version = "1.0.1" } });
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);

        await rig.Rig.Run(Asked());

        Assert.Empty(rig.Rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains($"carries {Lib} 1.0.0, and a ring takes a build with 1.0.1 or later", Said(issue));
    }

    // The product's day cut publishes nothing: what it publishes is a release issue's.
    [FactOn("linux")]
    public async Task TheDaysCutOfARingedProductPublishesNothing()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);

        var outcome = await rig.Rig.Run(rig.Rig.DaysCut());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Empty(rig.Rig.Repo.Dispatched);
        Assert.NotEmpty(rig.Rig.Suites);
    }

    // What went in a build is this release's to walk: its own stories, and the ones no version had. Another product's
    // in the same commits and one planned for a later version are neither stamped nor walked for it.
    [FactOn("linux")]
    public async Task TheShipOfABuildMovesWhatItBringsAndGivesItTheReleasesMilestone()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        foreach (var story in new[] { 41, 42, 43, 44 }) await Lands(rig.Rig, story);
        var head = await Lands(rig.Rig, 45);
        board.Cards[43].Labels = ["area:clinic"];
        board.Cards[44].Milestone = board.Titled(M14).Number;
        board.Cards[45].Milestone = board.Titled("Sprint 12").Number;
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Rig.Run(Asked());
        await Out(rig.Rig, Rc1);
        Assert.Equal([("Shop", Rc1)], (await rig.Tree()).Unshipped());

        var outcome = await rig.Ship(Rc1);
        var said = issue.Comments.Count;
        var again = await rig.Ship(Rc1);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal([Stages.Released, Stages.Released, Stages.Merged, Stages.Merged, Stages.Released], new[] { 41, 42, 43, 44, 45 }.Select(n => board.Cards[n].Stage));
        Assert.Equal(issue.Milestone, board.Cards[42].Milestone);
        Assert.Null(board.Cards[43].Milestone);
        Assert.Equal(M14, board.Plans[board.Cards[44].Milestone!.Value].Title);
        var tree = await rig.Tree();
        var issues = await board.Stories();
        Assert.Equal([7, 7, null, null, 7], new[] { 41, 42, 43, 44, 45 }.Select(n => tree.ReleaseOf(issues.Single(i => i.Number == n))?.Number));
        Assert.Contains(Markers.BuildShipped(Rc1, [41, 42, 45]), Said(issue));
        Assert.Contains("left to the version each is planned for: #44.", Said(issue));
        Assert.Empty(tree.Unshipped());
        // Walked once: nothing is said again, no version is closed and nothing says that one published.
        Assert.True(again.Idle);
        Assert.Equal(said, issue.Comments.Count);
        Assert.True(board.Plans[issue.Milestone!.Value].Open);
        Assert.Equal(head, await rig.Rig.Head("release/shop/1.3"));
    }

    // The ship stopped half way, its stories moved and its word not written: the next one says the same stories.
    [FactOn("linux")]
    public async Task AShipThatStoppedBeforeItsWordIsTakenUpWithTheSameStories()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 42);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Rig.Run(Asked());
        await Out(rig.Rig, Rc1);
        await rig.Ship(Rc1);
        var word = Assert.Single(issue.Comments, c => Markers.BuildShippedOf(c.Body) is not null);
        issue.Comments.Remove(word);

        await rig.Ship(Rc1);

        Assert.Equal([41, 42], Markers.BuildShippedOf(Assert.Single(issue.Comments, c => Markers.BuildShippedOf(c.Body) is not null).Body)!.Value.Stories);
    }

    // The build's ship is planned by what the issue says, and only until it is done; no release job takes the issue.
    [Fact]
    public void ABuildNobodyWalkedOverTheBoardIsShippedAndItsReleaseWaitsForItsWalk()
    {
        var ringed = Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() } };
        var build = new ReleaseBuild(Rc1, "abcdef1234567890", DateTimeOffset.UtcNow);
        var snapshot = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release).Wears(7, M13).Build();
        var built = snapshot with { Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [build] } } };
        var shipped = new Fixture().Story(3, "Released", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release).Wears(7, M13).Build() with { Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [build with { Shipped = [3] }] } } };

        var plan = SampleWorkers.Plan(built, ringed);
        var after = SampleWorkers.Plan(shipped, ringed);

        Assert.Equal(Rc1, Assert.Single(plan.Items, i => i.Kind == WorkKind.Ship).Tag);
        Assert.DoesNotContain(after.Items, i => i.Kind == WorkKind.Ship);
        Assert.DoesNotContain(plan.Items.Concat(after.Items), i => i.Kind == WorkKind.Release);
        Assert.Contains(after.Notes, n => n.Contains($"its build `{Rc1}` waits for the walk of #3", StringComparison.Ordinal));
    }

    // Asked for once however many passes follow it, said up on Ops' Done alone, with the address Ops gave.
    [Fact]
    public async Task TheRingOfABuildIsAskedForOnceAndSaidUpWhenOpsSaysItIs()
    {
        using var rig = await Built();

        await rig.Pass();
        await rig.Pass("other");
        rig.Ops.Land(7, state: "NoRecords", reason: "no record since it started");
        var waiting = await rig.Pass();
        Assert.Equal("asked", rig.Words);
        rig.Ops.Land(7);
        await rig.Pass();
        rig.Clock.Advance(TimeSpan.FromHours(5));
        var up = await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Contains("NoRecords", waiting);
        Assert.Equal("asked up", rig.Words);
        Assert.Contains(Markers.ReleaseRing(RingUrl, Rc1), Said(rig.Release));
        Assert.Contains($"{RingUrl} runs `{Rc1}`, 5.0 h since it was asked for", up);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
        Assert.True(rig.Locks.Held.ContainsKey("ring-shop-7"));
    }

    // The harness died between what Ops took and the word: the next pass reads it from Ops, and asks for nothing twice.
    [Fact]
    public async Task ARingAskedForAndNotSaidIsTakenUpFromWhatOpsSays()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Unsay();

        await rig.Pass();
        Assert.Equal("asked", rig.Words);
        rig.Ops.Land(7);
        rig.Unsay();
        await rig.Pass();
        Assert.Equal("up", rig.Words);
        rig.Unsay();
        await rig.Pass();

        Assert.Equal("up", rig.Words);
        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
    }

    // What acts holds the release's lock: with another job or harness on it nothing is asked and nothing is said.
    [Fact]
    public async Task ARingWhoseReleaseAnotherHarnessHoldsIsLeftToIt()
    {
        using var rig = await Built();
        var other = new LockHolder("dev2", "rings", "Rings", DateTimeOffset.UtcNow, "x");
        rig.Locks.Held["7"] = other;

        var rings = new ReleaseRings(rig.Rig.Board, rig.Locks, rig.Ops.Client(), new Markers(rig.Rig.Options.ReviewMarker, rig.Rig.Options.MarkerAuthors), rig.Rig.Repo.Login, rig.Rig.Options, NullLogger.Instance, rig.Clock);
        await rings.Keep((await rig.Tree()).Ringed(), new LockHolder("box", "rings", "Rings", DateTimeOffset.UtcNow, "y"), CancellationToken.None);

        Assert.Empty(rig.Ops.Filed);
        Assert.Equal("", rig.Words);
        Assert.Equal(other, rig.Locks.Held["7"]);
    }

    // The same for its update to the next build and for its removal, each asked for once the lock is free.
    [Theory]
    [InlineData(false, "update shop/7 1.3.0-rc.2")]
    [InlineData(true, "remove shop/7")]
    public async Task ARingUpWhoseReleaseAnotherHarnessHoldsIsNeitherUpdatedNorRemoved(bool walked, string act)
    {
        using var rig = await Walked();
        if (!walked)
        {
            rig.Rig.Board.Cards[3].ClosedAt = null;
            rig.Rig.Board.Clock = rig.Clock.GetUtcNow();
            await rig.Rig.Board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(Rc2, "fedcba0987654321")}");
        }
        var other = new LockHolder("dev2", "rings", "Rings", DateTimeOffset.UtcNow, "x");
        rig.Locks.Held["7"] = other;

        var note = await rig.Keep("box");

        Assert.Contains("waits for the job that holds its issue", note);
        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked up", rig.Words);
        Assert.Equal(other, rig.Locks.Held["7"]);
        Assert.True(rig.Locks.Held.ContainsKey("ring-shop-7"));
        rig.Locks.Held.Remove("7");
        await rig.Pass();
        Assert.Equal(["make shop/7 1.3.0-rc.1", act], rig.Ops.Filed);
    }

    // An Ops that is down, or that does not know the token, holds the release and fails nothing.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task AnOpsThatDoesNotAnswerIsWaitedForWithANote(HttpStatusCode? status)
    {
        using var rig = await Built();
        (rig.Ops.Down, rig.Ops.Unreachable) = (status, status is null);

        var note = await rig.Pass();
        rig.Clock.Advance(TimeSpan.FromHours(10));
        await rig.Pass();

        Assert.StartsWith($"release #7: its ring at `{Rc1}` waits — Ops ", note);
        Assert.Equal("", rig.Words);
        Assert.Empty(rig.Release.Labels.Intersect(Labels.Held));
        (rig.Ops.Down, rig.Ops.Unreachable) = (null, false);
        await rig.Pass();
        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
    }

    // A rule of Ops that ends by itself is waited for: a hotfix beside the product's open release.
    [Fact]
    public async Task ARingRefusedWhileAnotherLivesIsWaitedForAndAskedAsAHotfix()
    {
        using var rig = await Built(milestone: "shop/v1.2.1", tag: "shop/v1.2.1-rc.1");
        rig.Ops.Rings[("shop", 6)] = new RingOps.Ring { Version = "1.3.0-rc.1", State = "Done" };

        var note = await rig.Pass();

        Assert.Contains("waits (ReleaseRingLives)", note);
        Assert.Equal("", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
        rig.Ops.Hotfixes = true;
        await rig.Pass();
        Assert.Equal(["make shop/7 1.2.1-rc.1 hotfix"], rig.Ops.Filed);
    }

    // Any other rule is a hand's, said once.
    [Fact]
    public async Task ARingOpsRefusesForGoodIsAHandsSaidOnce()
    {
        using var rig = await Built();
        rig.Ops.Refuse = "ProductHasNoTestRing";

        await rig.Pass();
        await rig.Pass();

        Assert.Equal("held", rig.Words);
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        Assert.Contains("Ops refuses it (ProductHasNoTestRing)", Said(rig.Release));
        Assert.Contains(Untrusted.Line, Said(rig.Release));
    }

    // A ring that never says its records is waited for so long and no longer. With `hand` lifted it is waited for anew,
    // and not made again.
    [Fact]
    public async Task ARingNotUpInItsMinutesIsAHandsAndIsWaitedForAgainOnceLifted()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Land(7, state: "NoRecords", reason: "no record since it started");
        rig.Clock.Advance(TimeSpan.FromMinutes(59));
        await rig.Pass();
        Assert.Equal("asked", rig.Words);

        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        await rig.Pass();
        await rig.Pass();

        Assert.Equal("asked held", rig.Words);
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        Assert.Contains("no record since it started", Said(rig.Release));
        rig.Release.Labels.Remove(Labels.Hand);
        await rig.Pass();
        rig.Clock.Advance(TimeSpan.FromMinutes(30));
        await rig.Pass();
        Assert.Equal("asked held asked", rig.Words);
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal("asked held asked up", rig.Words);
        Assert.Single(rig.Ops.Filed);
    }

    // A make that failed is removed and made once more; failed again it is a hand's, who lifts it for a third.
    [Fact]
    public async Task ARingThatFailedToBeMadeIsRemovedAndMadeOnceMoreAndThenIsAHands()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Fail(7, "the container did not start");
        await rig.Pass();
        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7"], rig.Ops.Filed);
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        rig.Ops.Fail(7, "nor this time");
        await rig.Pass();
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7", "make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked failed asked held", rig.Words);
        Assert.Contains("the container did not start", Said(rig.Release));
        Assert.Contains("it failed twice", Said(rig.Release));
        Assert.Contains("nor this time", Said(rig.Release));
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        rig.Release.Labels.Remove(Labels.Hand);
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal("make shop/7 1.3.0-rc.1", rig.Ops.Filed[^1]);
        Assert.Equal(5, rig.Ops.Filed.Count);
    }

    // The harness died after saying the ring failed and before asking for its removal.
    [Fact]
    public async Task ARingSaidFailedAndNotAskedForAgainIsAskedForByTheNextPass()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Fail(7, "the container did not start");
        await rig.Rig.Board.Comment(7, $"failed\n{Markers.RingFailed(Rc1)}");

        await rig.Pass();

        Assert.Equal("asked failed", rig.Words);
        Assert.Equal("remove shop/7", rig.Ops.Filed[^1]);
    }

    // Whoever closes a release issue, a hand among them, and deletes it even: its ring is removed, asked for again when
    // the removal fails, and the record goes with it.
    [Theory]
    [InlineData(false, M13)]
    [InlineData(true, M13)]
    [InlineData(false, null)]
    public async Task ARingWhoseIssueWasClosedOrDeletedIsRemoved(bool deleted, string? milestone)
    {
        using var rig = await Built(milestone: milestone, tag: milestone is null ? "shop/v1.3.0-preview.7" : Rc1);
        await rig.Pass();
        var issue = rig.Release;
        if (deleted) rig.Rig.Board.Cards.Remove(7);
        else issue.ClosedAt = DateTimeOffset.UtcNow;

        // What is still being made is removed once it ended.
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal("remove shop/7", rig.Ops.Filed[^1]);
        rig.Ops.Fail(7, "the disk is busy");
        await rig.Pass();
        Assert.True(rig.Locks.Held.ContainsKey("ring-shop-7"));
        rig.Ops.Land(7);
        await rig.Pass();
        await rig.Pass();

        Assert.Equal(["make", "remove", "remove"], rig.Ops.Filed.Select(f => f.Split(' ')[0]));
        Assert.Empty(rig.Ops.Rings);
        Assert.Empty(rig.Locks.Held);
        Assert.Equal(deleted ? "asked" : "asked gone", string.Join(" ", issue.Comments.Select(c => Markers.RingAskedOf(c.Body) is not null ? "asked" : c.Body.Contains(Markers.RingGone, StringComparison.Ordinal) ? "gone" : "").Where(w => w.Length > 0)));
    }

    // The board of a pass may be older than the ring: one whose release is open and wants it is left.
    [Fact]
    public async Task ARingItsPassDoesNotKnowOfIsNotRemovedWhileItsIssueWantsIt()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Land(7);
        var rings = new ReleaseRings(rig.Rig.Board, rig.Locks, rig.Ops.Client(), new Markers(rig.Rig.Options.ReviewMarker, rig.Rig.Options.MarkerAuthors), rig.Rig.Repo.Login, rig.Rig.Options, NullLogger.Instance, rig.Clock);

        await rings.Keep([], new LockHolder("dev2", "rings", "Rings", DateTimeOffset.UtcNow, "y"), CancellationToken.None);

        Assert.Single(rig.Ops.Filed);
        Assert.True(rig.Locks.Held.ContainsKey("ring-shop-7"));
    }

    // A ring a person took down in Ops, or is taking down, is said once and stays down until `hand` is lifted, whatever
    // harness passes in between.
    [Theory]
    [InlineData(true, "Gone")]
    [InlineData(false, "Gone")]
    [InlineData(true, "Waiting")]
    [InlineData(true, "Failed")]
    public async Task ARingAPersonTookDownIsAHandsAndIsMadeAgainOnceLifted(bool up, string state)
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Land(7, state: up ? "Done" : "NoRecords");
        await rig.Pass();
        if (state == "Gone") rig.Ops.Rings.Clear();
        else (rig.Ops.Of(7).Act, rig.Ops.Of(7).State) = ("Remove", state);

        var note = await rig.Pass();
        await rig.Pass("other");
        var said = rig.Words;
        var filed = rig.Ops.Filed.ToList();
        rig.Release.Labels.Remove(Labels.Hand);
        await rig.Pass();
        if (state != "Gone") rig.Ops.Land(7);
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass("other");

        Assert.Contains("a hand took its ring down in Ops", note);
        Assert.Equal(up ? "asked up held" : "asked held", said);
        Assert.Equal(["make shop/7 1.3.0-rc.1"], filed);
        Assert.Equal("make shop/7 1.3.0-rc.1", rig.Ops.Filed[^1]);
        Assert.Equal($"{said} asked up", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    // The removal the harness asked for and a harness that died before it landed are no person's doing.
    [Fact]
    public async Task ARingTheHarnessWasRemovingWhenAStoryCameBackIsMadeAgainAndIsNoHands()
    {
        using var rig = await Walked();
        await rig.Pass();
        rig.Rig.Board.Cards[3].ClosedAt = null;

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7", "make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked up gone asked", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    // A preview is walked by whoever asked for it, on its ring alone: nothing of it goes to the test tenant nor to the board.
    [Fact]
    public async Task ThePreviewsBuildNeverReachesTheTestTenant()
    {
        const string preview = "shop/v1.4.0-preview.7";
        using var rig = await Built(milestone: null, tag: preview);
        rig.Rig.Board.Add(3, "a story the build holds", stage: Stages.Released, labels: ["area:shop", Labels.WalkOnTest]);

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        await rig.Pass();
        var tree = await rig.Tree();

        Assert.Equal(["make shop/7 1.4.0-preview.7"], rig.Ops.Filed);
        Assert.Equal("asked up", rig.Words);
        Assert.DoesNotContain(rig.Ops.Calls, c => c.Contains("test-rings", StringComparison.Ordinal));
        Assert.Empty(tree.Unshipped());
        Assert.Null(tree.ReleaseOf((await rig.Rig.Board.Stories()).Single(i => i.Number == 3)));
    }

    // A story only the test tenant proves holds the close of its release and nothing before it: the version goes out with
    // it unwalked, and the issue closes once it is walked there.
    [Fact]
    public async Task AStoryOnlyTheTestTenantProvesIsWalkedLastAndHoldsTheClose()
    {
        using var rig = await Built();
        var board = rig.Rig.Board;
        var story = board.Add(3, "a message comes in", stage: Stages.Released, labels: ["area:shop", Labels.WalkOnTest]);
        story.Milestone = rig.Release.Milestone;
        await board.Comment(7, $"Shipped.\n{Markers.BuildShipped(Rc1, [3])}");
        async Task<(bool Version, double Percent)> Stands(bool published)
        {
            var issue = (await board.Stories()).Single(i => i.Number == 7);
            var tree = await rig.Tree(stamped: published);
            return (tree.AllWalked(issue), tree.Walked(issue).OwnPercent);
        }

        Assert.True((await Stands(false)).Version);
        await board.Comment(7, $"Published.\n{Markers.ReleasePublished}");
        Assert.NotEqual(100, (await Stands(true)).Percent);
        story.ClosedAt = DateTimeOffset.UtcNow;
        Assert.Equal((false, 100), await Stands(true));
    }

    // A product with no ring of its own is walked on its test tenant, whose update may have to wait for other rings.
    [Fact]
    public async Task AReleaseWithNoRingOfItsOwnIsPutOnTheTestTenant()
    {
        using var rig = await Built(new RingOptions { Mode = RingMode.None });
        rig.Ops.Rings[("shop", 0)] = new RingOps.Ring { Version = "1.2.0", Asked = "1.2.0", Act = "Update", State = "Done" };
        rig.Ops.Refuse = "ReleaseRingBeingWorkedOn";

        var note = await rig.Pass();
        Assert.Contains("waits (ReleaseRingBeingWorkedOn)", note);
        Assert.Equal("", rig.Words);
        rig.Ops.Refuse = null;
        await rig.Pass();
        rig.Ops.Land(0);
        await rig.Pass();
        await rig.Pass();

        Assert.Equal(["update shop/test 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked up", rig.Words);
        Assert.Contains(Markers.ReleaseRing("https://test.shop.test", Rc1), Said(rig.Release));
        Assert.Empty(rig.Locks.Held);
    }

    // A ring a hand keeps is said at once, and no Ops is asked.
    [Fact]
    public async Task ARingAHandKeepsIsSaidWithItsAddress()
    {
        using var rig = await Built(new RingOptions { Url = "https://ring.shop.test" });

        await rig.Pass();
        await rig.Pass();

        Assert.Empty(rig.Ops.Calls);
        Assert.Equal("up", rig.Words);
        Assert.Contains(Markers.ReleaseRing("https://ring.shop.test", Rc1), Said(rig.Release));
        Assert.Empty(rig.Locks.Held);
    }

    // What holds the release holds its ring: nothing is asked, and what lives stays.
    [Fact]
    public async Task AReleaseThatIsHeldKeepsItsRingAsItIs()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Release.Labels.Add(Labels.Hand);
        rig.Ops.Land(7);
        rig.Clock.Advance(TimeSpan.FromHours(30));

        var note = await rig.Pass();

        Assert.Equal("asked", rig.Words);
        Assert.Contains("its ring waits for what holds the release, 30.0 h since it was asked for", note);
        Assert.Single(rig.Ops.Filed);
    }

    // What the walk finds is fixed on the line the build left, and the next build is that branch: what the default one
    // took meanwhile is not in it. Only what was fixed is walked again.
    [FactOn("linux")]
    public async Task WhatIsFixedOnTheLineAfterABuildGoesOutInTheNextOneFromThere()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 42);
        var issue = Issue(rig.Rig, M13, scope: [41, 42]);
        var first = await rig.Builds(Rc1);
        await rig.Rig.Write("shop/later.txt", "later\n");
        await rig.Rig.Commit("app#45: feat(shop): a later version (#65)");
        board.Cards[41].Stage = Stages.Closed;
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        board.Cards[42].Stage = Stages.Ready;

        Assert.Equal(Line13, (await ReleaseIssues.PatchOf(board, rig.Rig.Repo, rig.Rig.Options, 42, CancellationToken.None))?.Branch);
        var waiting = await rig.Rig.Run(Asked());
        var tip = await FixedOnTheLine(rig.Rig, 42, line: Line13);
        var pressed = await rig.Rig.Run(Asked());
        Assert.True(rig.Rig.Repo.Dispatched.Count == 2, pressed.Summary);
        var outcome = await Out(rig.Rig, Rc2);

        Assert.True(waiting.Idle);
        Assert.Contains("the next one waits for #42", waiting.Summary);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.NotEqual(first, tip);
        Assert.Equal([$"{{ tested_sha = {first}, version = 1.3.0-rc.1 }}", $"{{ tested_sha = {tip}, version = 1.3.0-rc.2 }}"], rig.Rig.Repo.Dispatched.Select(d => d.Inputs));
        Assert.Contains(Markers.ReleaseBuilt(Rc2, tip), Said(issue));
        Assert.DoesNotContain("#45", Said(issue));
        Assert.Equal(tip, await rig.Rig.Head(Line13));
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Equal([("Shop", Rc2)], (await rig.Tree()).Unshipped());

        await rig.Ship(Rc2);

        Assert.Contains(Markers.BuildShipped(Rc2, [42]), Said(issue));
        Assert.Equal((Stages.Closed, Stages.Released), (board.Cards[41].Stage, board.Cards[42].Stage));
        Assert.Equal(Rc2, Assert.Single((await rig.Tree()).Ringed()).Tag);
        // Nothing landed since: no third build.
        Assert.True((await rig.Rig.Run(Asked())).Idle);
        Assert.Equal(2, rig.Rig.Repo.Dispatched.Count);
    }

    // The whole suite runs at the line before each build, and its red is fixed there as a story of the release.
    [FactOn("linux")]
    public async Task ARedOnTheLineOfTheNextBuildIsAStoryOfTheRelease()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        var broken = await FixedOnTheLine(rig.Rig, 41, $"tests/{Price}", "red\n", Line13);

        await rig.Rig.Run(Asked());
        var waiting = await rig.Rig.Run(Asked());

        var red = Assert.Single(rig.Rig.Board.Cards, c => c.Value.Title == $"fix: Shop 1.3.0 is red at {broken[..8]} on {Line13}");
        Assert.Contains($"waits for #{red.Key}", waiting.Summary);
        Assert.Single(rig.Rig.Repo.Dispatched);
        var tip = await FixedOnTheLine(rig.Rig, red.Key, $"tests/{Price}", "green again\n", Line13);
        await rig.Rig.Run(Asked());
        Assert.False((await Out(rig.Rig, Rc2)).Failed);
        Assert.Contains(Markers.ReleaseBuilt(Rc2, tip), Said(issue));
    }

    // A story that entered the release after its build and landed on the default branch is in no build of it.
    [FactOn("linux")]
    public async Task AStoryThatLandedElsewhereAfterTheBuildIsNotLeftOutInSilence()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        await Lands(rig.Rig, 42);
        rig.Rig.Board.Cards[42].Milestone = issue.Milestone;

        await rig.Rig.Run(Asked());

        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains($"`{Line13}` does not hold the work of #42, which landed after `{Rc1}`", Said(issue));
    }

    // Past its first build nothing of the default branch holds a release: neither its check nor what it is owed.
    [Fact]
    public void AStoryLandedAfterTheBuildMakesItsReleaseDueWhateverTheDefaultBranchWaitsFor()
    {
        var ringed = Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() } };
        var build = new ReleaseBuild(Rc1, "abcdef1234567890", DateTimeOffset.UtcNow) { Shipped = [3, 4] };
        var snapshot = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(4, "QA", "area:shop").Wears(4, M13).Story(7, "In-Progress", Release).Wears(7, M13)
            .CheckHolds("release-shop.yml", "no green yet").Build() with { OwesUnread = true };
        var walking = snapshot with { Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [build] } } };

        Assert.DoesNotContain(SampleWorkers.Plan(snapshot, ringed).Items, i => i.Kind == WorkKind.Release);
        Assert.Equal(ReleaseJob.AskedBy(7), Assert.Single(SampleWorkers.Plan(walking, ringed).Items, i => i.Kind == WorkKind.Release).Why);
    }

    // The ring goes to the next build under no one's walk, and no walk starts on it until it runs that build.
    [FactOn("linux")]
    public async Task TheRingGoesToTheNextBuildOnceNoWalkOfItsStoriesRuns()
    {
        using var rig = await Built();
        await rig.Rig.Start();
        rig.Rig.Board.Add(3, "a story", stage: Stages.Qa, labels: ["area:shop"]).Milestone = rig.Release.Milestone;
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal(Rc1, (await ReleaseRing.Read(rig.Rig.Ctx, 7, CancellationToken.None))?.Tag);
        await rig.Rig.Board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(Rc2, "bbcdef1234567890")}");
        rig.Locks.Held["3"] = new LockHolder("dev2", "qa-3", nameof(WorkKind.Qa), DateTimeOffset.UtcNow, "x");

        var waiting = await rig.Pass();

        Assert.Contains("its ring waits for the walk of #3", waiting);
        Assert.Null(await ReleaseRing.Read(rig.Rig.Ctx, 7, CancellationToken.None));
        Assert.Single(rig.Ops.Filed);
        rig.Locks.Held.Remove("3");
        await rig.Pass();
        // The harness died before it said what it asked for: it is not asked for twice.
        rig.Unsay();
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal(["make shop/7 1.3.0-rc.1", "update shop/7 1.3.0-rc.2"], rig.Ops.Filed);
        Assert.Equal("asked up asked up", rig.Words);
        Assert.Equal(Rc2, (await ReleaseRing.Read(rig.Rig.Ctx, 7, CancellationToken.None))?.Tag);
    }

    // A story kept where it is walked until a cut brings its fix is walked again at the build that says it brought it.
    [Fact]
    public void AStoryIsWalkedAgainOnceABuildBringsIt()
    {
        var cut = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var build = new ReleaseBuild(Rc2, "abcdef1234567890", cut.AddDays(1)) { Shipped = [3], ShippedAt = cut.AddDays(2) };
        var snapshot = new Fixture().Story(3, "QA").Story(4, "QA").Cuts(cut, null).Build() with { Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [build] } } };

        Assert.Equal(cut.AddDays(2), HarnessLoop.BroughtAt(new WorkItem(WorkKind.Qa, 3, null, "qa", "walk"), snapshot));
        Assert.Equal(cut, HarnessLoop.BroughtAt(new WorkItem(WorkKind.Qa, 4, null, "qa", "walk"), snapshot));
    }

    // The version is what was walked: the last build's commit under the version's number, with no suite run again and
    // whatever the line or the default branch took since. What only the test tenant proves holds the close and not it.
    [FactOn("linux")]
    public async Task OnceAllItHoldsIsWalkedTheVersionIsPublishedAtTheLastBuildsCommit()
    {
        const string v = "shop/v1.3.0";
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 42);
        await Lands(rig.Rig, 43);
        board.Cards[42].Labels.Add(Labels.WalkOnTest);
        board.Cards[43].Milestone = board.Titled("Sprint 12").Number;
        var issue = Issue(rig.Rig, M13, scope: [41, 42]);
        var built = await rig.Builds(Rc1);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var waiting = await rig.Rig.Run(Asked());
        board.Cards[43].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Commit("app#45: feat(shop): a later version (#65)");
        var suites = rig.Rig.Suites.Count;

        Assert.True((await rig.Tree()).AllWalked((await board.Stories()).Single(i => i.Number == 7)));
        var pressed = await rig.Rig.Run(Asked());
        var again = await rig.Rig.Run(Asked());
        var outcome = await Out(rig.Rig, v);

        Assert.Contains("waits for the walk of #43", waiting.Summary);
        Assert.False(pressed.Failed, pressed.Summary);
        Assert.True(again.Idle);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(suites, rig.Rig.Suites.Count);
        Assert.Equal([$"{{ tested_sha = {built}, version = 1.3.0-rc.1 }}", $"{{ tested_sha = {built}, version = 1.3.0 }}"], rig.Rig.Repo.Dispatched.Select(d => d.Inputs));
        Assert.Contains(Markers.ReleaseTag(v), Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Equal(built, await rig.Rig.Head(Line13));
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Empty((await rig.Tree()).Ringed());

        await rig.Ship(v);

        Assert.Contains(Markers.ReleaseStamped, Said(issue));
        Assert.Equal((Stages.Released, issue.Milestone), (board.Cards[42].Stage, board.Cards[42].Milestone));
        Assert.Null(issue.ClosedAt);
    }

    // The job stopped after the version's tag and before its word: the next one says it, and publishes nothing again.
    [FactOn("linux")]
    public async Task AVersionWhoseJobStoppedBeforeSayingItIsSaidByTheNextOne()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        var built = await rig.Builds(Rc1);
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var token = Path.Combine(rig.Rig.Root, "token");
        await File.WriteAllTextAsync(token, "s3cret\n");
        rig.Rig.Options.Registry = new RegistryOptions { User = "acme-bot", TokenFile = token };
        rig.Rig.Options.Workers["release"].Image = new ImageOptions();
        await rig.Rig.Released("shop/v1.3.0", built);

        var outcome = await rig.Rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseTag("shop/v1.3.0"), StringComparison.Ordinal));
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // What an earlier line fixed after the builds were cut is in none of them: said once, and a hand's to publish so.
    [FactOn("linux")]
    public async Task AFixOfAnEarlierLineThatNoBuildHoldsIsAHandsCallBeforeTheVersion()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 45);
        var issue = Issue(rig.Rig, M13, scope: 45);
        var built = await rig.Builds(Rc1);
        rig.Rig.Board.Cards[45].ClosedAt = DateTimeOffset.UtcNow;
        await Carried(rig.Rig);

        var held = await rig.Rig.Run(Asked());
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        issue.Labels.Remove(Labels.Hand);
        await rig.Rig.Run(Asked());

        Assert.Contains("does not hold the fix #41 merged into 1.0", held.Summary);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseWithout(41), StringComparison.Ordinal));
        Assert.Equal($"{{ tested_sha = {built}, version = 1.3.0 }}", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // Shipped in the version and planned for the next one, a story stays that one's: it is walked with it.
    [FactOn("linux")]
    public async Task TheShipOfARingedVersionLeavesAnotherVersionsStoryToIt()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 44);
        board.Cards[44].Milestone = board.Titled(M14).Number;
        Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Run(Asked());
        await Out(rig.Rig, "shop/v1.3.0");

        await rig.Ship("shop/v1.3.0");

        Assert.Equal(Stages.Merged, board.Cards[44].Stage);
        Assert.Equal(board.Titled(M14).Number, board.Cards[44].Milestone);
    }

    // A label's word on what a clone cannot prove counts where there is a clone, and only there.
    [Theory]
    [InlineData(RingMode.Own, true)]
    [InlineData(RingMode.None, false)]
    public void AStoryOnlyTheTestTenantProvesHoldsTheVersionOfAReleaseWalkedThere(RingMode mode, bool due)
    {
        var ringed = Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() { Mode = mode } } };
        var build = new ReleaseBuild(Rc1, "abcdef1234567890", DateTimeOffset.UtcNow) { Shipped = [3] };
        var snapshot = new Fixture().Story(3, "Released", $"area:shop,{Labels.WalkOnTest}").Wears(3, M13).Story(7, "In-Progress", Release).Wears(7, M13).Build() with
        {
            Runs = new Dictionary<int, ReleaseRun> { [7] = new() { Builds = [build] } },
        };

        Assert.Equal(due, SampleWorkers.Plan(snapshot, ringed).Items.Any(i => i.Kind == WorkKind.Release));
    }

    // A story no version places is the release's whose build brought it, until it closes and not until the version is out.
    [Fact]
    public async Task AStoryABuildBroughtHoldsTheCloseOfItsReleaseAfterTheVersion()
    {
        using var rig = await Built();
        var board = rig.Rig.Board;
        board.Add(3, "a sprint's", stage: Stages.Released, labels: ["area:shop"]).Milestone = board.Titled("Sprint 12").Number;
        await board.Comment(7, $"Shipped.\n{Markers.BuildShipped(Rc1, [3])}");
        await board.Comment(7, $"Published.\n{Markers.ReleasePublished}");
        rig.Release.Stage = Stages.Qa;

        var tree = await rig.Tree();
        var issues = await board.Stories();

        Assert.Equal(7, tree.ReleaseOf(issues.Single(i => i.Number == 3))?.Number);
        Assert.Empty(tree.Ringed());
    }

    // Release #7 with its ring up at its build and the one story it brought, #3, walked.
    static async Task<RingRig> Walked()
    {
        var rig = await Built();
        var board = rig.Rig.Board;
        var story = board.Add(3, "a story", stage: Stages.Qa, labels: ["area:shop"]);
        story.Milestone = rig.Release.Milestone;
        board.Clock = rig.Clock.GetUtcNow();
        await board.Comment(7, $"Shipped.\n{Markers.BuildShipped(Rc1, [3])}");
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        story.ClosedAt = DateTimeOffset.UtcNow;
        return rig;
    }

    // The ring goes as soon as nothing is left to walk on it, its issue open still, and a story that enters the
    // release after asks for none at the build it is not in: its ring comes with the next one.
    [Fact]
    public async Task TheRingOfAReleaseThatIsWalkedIsRemovedAndComesBackWithItsNextBuild()
    {
        using var rig = await Walked();
        var board = rig.Rig.Board;
        // A harness older than the record swept it.
        rig.Locks.Held.Clear();

        await rig.Pass();
        await rig.Pass("other");
        rig.Ops.Land(7);
        await rig.Pass();
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7"], rig.Ops.Filed);
        Assert.Equal("asked up gone", rig.Words);
        Assert.Empty(rig.Locks.Held);
        Assert.Null(rig.Release.ClosedAt);
        board.Add(4, "one more", stage: Stages.Ready, labels: ["area:shop"]).Milestone = rig.Release.Milestone;
        var note = await rig.Pass();
        board.Cards[4].Stage = Stages.Merged;
        await rig.Pass();
        Assert.Contains("its ring comes with its next build", note);
        Assert.Equal(2, rig.Ops.Filed.Count);
        board.Clock = rig.Clock.GetUtcNow();
        await board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(Rc2, "fedcba0987654321")}");
        await rig.Pass();
        Assert.Equal("make shop/7 1.3.0-rc.2", rig.Ops.Filed[^1]);
    }

    // The harness died between Ops' answer that the ring is gone and the word: the next pass says it, once.
    [Fact]
    public async Task ARingThatIsGoneAndNotSaidIsSaidByTheNextPass()
    {
        using var rig = await Built();
        rig.Rig.Board.Clock = rig.Clock.GetUtcNow();
        await rig.Rig.Board.Comment(7, $"Shipped.\n{Markers.BuildShipped(Rc1, [])}");
        rig.Ops.Rings[("shop", 7)] = new RingOps.Ring { Version = "1.3.0-rc.1", Asked = "1.3.0-rc.1", State = "Done" };
        await rig.Rig.Board.Comment(7, $"Up.\n{Markers.ReleaseRing(RingUrl, Rc1)}");
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        rig.Unsay();
        await rig.Pass();
        await rig.Pass();

        Assert.Equal("up gone", rig.Words);
        Assert.Equal(["remove shop/7"], rig.Ops.Filed);
    }
}
