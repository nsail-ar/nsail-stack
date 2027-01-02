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
        // The ones the rig's jobs take, where it was given any.
        public RingLocks Locks { get; } = rig.Locks as RingLocks ?? new();
        public HandClock Clock { get; } = new(DateTimeOffset.UtcNow);
        public MemoryBoard.Card Release => rig.Board.Cards[7];

        // Whether the passes from here on are one harness's, that goes on running.
        public bool Same { get; set; }
        ReleaseRings? _same;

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

        // What a pass does with the rings, by a harness with nothing in memory (Same): the notes it leaves in the plan.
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
            var rings = _same ?? new ReleaseRings(rig.Board, Locks, Ops.Client(o.Ops, time: Clock), new Markers(o.ReviewMarker, o.MarkerAuthors), rig.Repo.Login, o, NullLogger.Instance, Clock);
            if (Same) _same = rings;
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

        // The next build of the release, said and not walked over the board.
        public async Task Says(string tag)
        {
            rig.Board.Clock = Clock.GetUtcNow();
            await rig.Board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(tag, "fedcba0987654321")}");
            rig.Board.Clock = null;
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
                return string.Join(" ", Release.Comments.Select(c => Markers.RingAskedOf(c.Body) is not null ? "asked" : Markers.ReleaseRingOf(c.Body) is not null ? "up" : Markers.RingFailedOf(c.Body) is not null ? "failed" : c.Body.Contains(Markers.RingAnew, StringComparison.Ordinal) ? "anew" : c.Body.Contains(Markers.RingWaits, StringComparison.Ordinal) ? "waits"
                    : c.Body.Contains(Markers.RingHeld, StringComparison.Ordinal) ? "held" : c.Body.Contains(Markers.RingGone, StringComparison.Ordinal) ? "gone" : "").Where(w => w.Length > 0));
            }
        }

        // The ring the release's stories are walked on, as a job reads it.
        public async Task<ReleaseRing?> WalkedAt()
        {
            return await ReleaseRing.Read(rig.Ctx, (await rig.Board.Stories()).Single(i => i.Number == 7), rig.Options.Products["shop"], CancellationToken.None);
        }

        // What a pass owes the release issues, said.
        public async Task Tell()
        {
            await ReleasePairs.Tell(rig.Board, Locks, new LockHolder("box", "releases", "Releases", Clock.GetUtcNow(), "box"), new Markers(rig.Options.ReviewMarker, rig.Options.MarkerAuthors), rig.Repo.Login, (await Tree()).Words(rig.Options.Texts),
                rig.Options.Texts, new HashSet<string>(), NullLogger.Instance, CancellationToken.None);
        }

        public async Task<JobOutcome> Ship(string tag)
        {
            return await new ShipJob(new WorkItem(WorkKind.Ship, null, null, "release", $"{tag} built", "release-shop.yml", Worker: "release", ProductName: "Shop", Tag: tag), rig.Ctx).Run(1, rig.Log, CancellationToken.None);
        }
    }

    static RingRig Ringing(RedRig rig, RingOptions? ring = null)
    {
        rig.Options.Board.ReleaseLabel = "release";
        ring ??= new RingOptions();
        if (ring.Url is null) ring.Domain = "shop.test";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"], Tenant = "https://test.shop.test", Ring = ring };
        rig.Options.Products["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"] };
        rig.Options.Ops = RingOps.Options();
        return new RingRig(rig);
    }

    internal static async Task<RingRig> RingedRig(RingOptions? ring = null, RingLocks? locks = null)
    {
        var rig = Ringing(new RedRig { Locks = locks }, ring);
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
        Assert.Equal([Stages.Released, Stages.Released, Stages.Merged, Stages.Released, Stages.Released], new[] { 41, 42, 43, 44, 45 }.Select(n => board.Cards[n].Stage));
        Assert.Equal(issue.Milestone, board.Cards[42].Milestone);
        Assert.Null(board.Cards[43].Milestone);
        Assert.Equal(M14, board.Plans[board.Cards[44].Milestone!.Value].Title);
        var tree = await rig.Tree();
        var issues = await board.Stories();
        Assert.Equal([7, 7, null, 7, 7], new[] { 41, 42, 43, 44, 45 }.Select(n => tree.ReleaseOf(issues.Single(i => i.Number == n))?.Number));
        Assert.Contains(Markers.BuildShipped(Rc1, [41, 42, 44, 45]), Said(issue));
        Assert.Contains("Planned for another version and in this build, so walked with it: #44.", Said(issue));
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
            await rig.Says(Rc2);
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

    // An Ops that is down, or that does not know the token, holds the release and fails nothing: past two hours it is said
    // once, asking nothing of a hand, and again only for a build that waits after the ring was up.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task AnOpsThatDoesNotAnswerIsWaitedForAndSaidOnceAfterAWhile(HttpStatusCode? status)
    {
        using var rig = await Built();
        void Down(bool down)
        {
            (rig.Ops.Down, rig.Ops.Unreachable) = down ? (status, status is null) : (null, false);
        }
        Down(true);

        var note = await rig.Pass();
        rig.Clock.Advance(ReleaseRings.Long - TimeSpan.FromMinutes(1));
        await rig.Pass();
        Assert.StartsWith($"release #7: its ring at `{Rc1}` waits — Ops ", note);
        Assert.Equal("", rig.Words);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await rig.Pass();
        rig.Clock.Advance(TimeSpan.FromHours(10));
        await rig.Pass();

        Assert.Equal("waits", rig.Words);
        Assert.Contains("Nothing is asked of a hand", Said(rig.Release));
        Assert.Empty(rig.Release.Labels.Intersect(Labels.Held));
        Down(false);
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        // Up at its build, an Ops that is silent again holds nothing.
        Down(true);
        rig.Clock.Advance(TimeSpan.FromHours(10));
        await rig.Pass();
        Assert.Equal("waits asked up", rig.Words);
        await rig.Says(Rc2);
        rig.Clock.Advance(ReleaseRings.Long);
        await rig.Pass();
        await rig.Pass();
        Assert.Equal("waits asked up waits", rig.Words);
    }

    // A rule of Ops that ends by itself is waited for, and past two hours said once with what it waits for: another
    // release's ring, a hotfix's ask included, or a box with no room.
    [Theory]
    [InlineData("shop/v1.3.0", "ReleaseRingLives", "")]
    [InlineData("shop/v1.2.1", "ReleaseRingLives", " hotfix")]
    [InlineData("shop/v1.3.0", "ServerHoldsNoMoreReleaseRings", "")]
    public async Task ARingRefusedForAWhileIsWaitedForAndSaidOnce(string milestone, string rule, string hotfix)
    {
        using var rig = await Built(milestone: milestone, tag: $"{milestone}-rc.1");
        if (rule == "ReleaseRingLives") rig.Ops.Rings[("shop", 6)] = new RingOps.Ring { Version = "1.4.0-rc.1", State = "Done" };
        else rig.Ops.Refuse = rule;

        var note = await rig.Pass();
        Assert.Contains($"waits ({rule})", note);
        Assert.Equal("", rig.Words);
        rig.Clock.Advance(ReleaseRings.Long);
        await rig.Pass();
        await rig.Pass();

        Assert.Equal("waits", rig.Words);
        Assert.Contains($"Ops refuses it for now ({rule})", Said(rig.Release));
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
        rig.Ops.Rings.Clear();
        rig.Ops.Refuse = null;
        await rig.Pass();
        Assert.Equal([$"make shop/7 {milestone["shop/v".Length..]}-rc.1{hotfix}"], rig.Ops.Filed);
    }

    // An Ops that reads `hotfix` makes a patch's ring beside the one of the product's open release.
    [Fact]
    public async Task AHotfixsRingIsMadeBesideTheOpenReleasesByAnOpsThatReadsIt()
    {
        using var rig = await Built(milestone: "shop/v1.2.1", tag: "shop/v1.2.1-rc.1");
        rig.Ops.Rings[("shop", 6)] = new RingOps.Ring { Version = "1.3.0-rc.1", State = "Done" };
        rig.Ops.Hotfixes = true;

        await rig.Pass();

        Assert.Equal(["make shop/7 1.2.1-rc.1 hotfix"], rig.Ops.Filed);
    }

    // The test environment takes one release at a time: the other's issue says what it waits for, and not that it is its turn.
    [Fact]
    public async Task AReleaseThatWaitsForTheTestEnvironmentSaysSoOnceAfterAWhile()
    {
        using var rig = await Built(new RingOptions { Mode = RingMode.None });
        var board = rig.Rig.Board;
        var other = board.Add(8, "Shop 1.4.0", stage: Stages.InProgress, labels: ["release", "area:shop"]);
        other.Milestone = board.Titled(M14).Number;
        board.Clock = rig.Clock.GetUtcNow();
        await board.Comment(8, $"Built.\n{Markers.ReleaseBuilt("shop/v1.4.0-rc.1", "abcdef1234567890")}");
        board.Clock = null;
        rig.Ops.Rings[("shop", 0)] = new RingOps.Ring { Version = "1.2.0", Asked = "1.2.0", Act = "Update", State = "Done" };
        await rig.Pass();
        rig.Ops.Land(0);
        await rig.Pass();

        rig.Clock.Advance(ReleaseRings.Long);
        var note = await rig.Pass();
        await rig.Pass();

        Assert.Contains($"release #8 {ReleaseRings.TestTaken}, where release #7 is walked", note);
        var said = Assert.Single(other.Comments, c => c.Body.Contains(Markers.RingWaits, StringComparison.Ordinal)).Body;
        Assert.Contains("release #7 is walked there", said);
        Assert.DoesNotContain(Labels.Hand, other.Labels);
        Assert.Equal("asked up", rig.Words);
        Assert.Equal(["update shop/test 1.3.0-rc.1"], rig.Ops.Filed);
    }

    // The records that cannot be read, nor written, leave the pass and the rings that are up as they are.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordsThatCannotBeReadHoldNoRingAndNoPass(bool walked)
    {
        using var rig = await Walked();
        if (!walked) rig.Rig.Board.Cards[3].ClosedAt = null;
        rig.Locks.NamedThrow = new ProviderException("the host stopped answering", 502);

        var note = await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1"], rig.Ops.Filed);
        if (walked)
        {
            rig.Locks.NamedThrow = null;
            await rig.Pass();
            Assert.Equal("remove shop/7", rig.Ops.Filed[^1]);
        }
        else Assert.DoesNotContain("wants none", note);
    }

    // A walk under way is let end before its ring goes or moves on, and no longer than a while: one that hangs keeps none.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AWalkUnderWayKeepsItsRingForAWhileAndNoLonger(bool closed, bool ends)
    {
        using var rig = await Walked();
        rig.Same = true;
        rig.Rig.Board.Cards[3].ClosedAt = null;
        if (closed) rig.Release.ClosedAt = DateTimeOffset.UtcNow;
        else await rig.Says(Rc2);
        // Its beat renews it, so its age says nothing.
        void Beats()
        {
            rig.Locks.Held["3"] = new LockHolder("dev2", "qa-3", nameof(WorkKind.Qa), rig.Clock.GetUtcNow(), "x");
        }
        Beats();

        var note = await rig.Pass();
        rig.Clock.Advance(ReleaseRings.Long - TimeSpan.FromMinutes(1));
        Beats();
        await rig.Pass();

        Assert.Contains("waits for the walk of #3", note);
        Assert.Single(rig.Ops.Filed);
        Assert.Equal("asked up", rig.Words);
        if (ends) rig.Locks.Held.Remove("3");
        else rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await rig.Pass();
        Assert.Equal(closed ? "remove shop/7" : "update shop/7 1.3.0-rc.2", rig.Ops.Filed[^1]);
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

    // A removal that fails while its ring is remade is asked for again now and then, and no longer than a ring is waited for;
    // lifted, it is asked for as long again.
    [Fact]
    public async Task ARemovalThatFailsWhileItsRingIsRemadeIsAskedForNowAndThenAndThenIsAHands()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Fail(7, "the container did not start");
        await rig.Pass();
        rig.Same = true;
        async Task<int> Passes(int minutes)
        {
            var before = rig.Ops.Filed.Count;
            for (var i = 0; i < minutes; i += 2)
            {
                if (rig.Ops.Of(7).State == "Waiting") rig.Ops.Fail(7, "the disk is busy");
                rig.Clock.Advance(TimeSpan.FromMinutes(2));
                await rig.Pass();
            }
            return rig.Ops.Filed.Count - before;
        }

        Assert.InRange(await Passes(54), 4, 6);
        Assert.Equal("asked failed", rig.Words);
        await Passes(60);
        Assert.Equal("asked failed held", rig.Words);
        Assert.Contains("it makes way for one made anew, and its removal fails", Said(rig.Release));
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        rig.Release.Labels.Remove(Labels.Hand);
        Assert.InRange(await Passes(50), 4, 6);
        Assert.Equal("asked failed held anew", rig.Words);
        await Passes(60);
        Assert.Equal("asked failed held anew held", rig.Words);
    }

    // The same by harnesses that restart at each pass: the bound is the issue's.
    [Fact]
    public async Task ARemovalThatFailsForEveryHarnessThatStartsIsAHandsAllTheSame()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Fail(7, "the container did not start");
        await rig.Pass();
        for (var i = 0; i < 30; i++)
        {
            rig.Ops.Fail(7, "the disk is busy");
            rig.Clock.Advance(TimeSpan.FromMinutes(5));
            await rig.Pass();
        }

        Assert.InRange(rig.Ops.Filed.Count(f => f == "remove shop/7"), 2, 13);
        Assert.Equal("asked failed held", rig.Words);
    }

    // A ring whose records never arrive is up for nobody, and is removed and updated as any that stands.
    [Theory]
    [InlineData(null)]
    [InlineData(M13)]
    public async Task ARingWithNoRecordsIsRemovedOnceItsIssueIsClosed(string? milestone)
    {
        using var rig = await Built(milestone: milestone, tag: milestone is null ? "shop/v1.3.0-preview.7" : Rc1);
        await rig.Pass();
        rig.Ops.Land(7, state: "NoRecords", reason: "no record since it started");
        rig.Release.ClosedAt = DateTimeOffset.UtcNow;

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal("remove shop/7", rig.Ops.Filed[^1]);
        Assert.Equal("asked gone", rig.Words);
        Assert.Empty(rig.Ops.Rings);
        Assert.Empty(rig.Locks.Held);
    }

    [Fact]
    public async Task ARingWithNoRecordsTakesTheNextBuild()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Land(7, state: "NoRecords", reason: "no record since it started");
        await rig.Says(Rc2);

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "update shop/7 1.3.0-rc.2"], rig.Ops.Filed);
        Assert.Equal("asked asked up", rig.Words);
        Assert.Contains(Markers.ReleaseRing(RingUrl, Rc2), Said(rig.Release));
    }

    // The next build came while the ring was still being made at the one before: nothing says it was asked for this one.
    [Fact]
    public async Task ARingStillBeingMadeAtTheBuildBeforeIsFollowedAndThenTakesTheNewOne()
    {
        using var rig = await Built();
        await rig.Pass();
        await rig.Says(Rc2);

        var note = await rig.Pass();
        Assert.Contains("on its way to `1.3.0-rc.1` (Make, Waiting)", note);
        Assert.Equal("asked", rig.Words);
        rig.Ops.Land(7);
        await rig.Pass();
        // Taken by Ops and not said: the next pass says it, at the build it is for.
        rig.Unsay();
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "update shop/7 1.3.0-rc.2"], rig.Ops.Filed);
        Assert.Equal([Rc1, Rc2], rig.Release.Comments.Select(c => Markers.RingAskedOf(c.Body)).OfType<string>());
        Assert.Equal("asked asked up", rig.Words);
    }

    // What failed at another build is not this one's failure: the test environment is updated, and a ring that was never
    // made is made anew, neither counted against this build.
    [Fact]
    public async Task AFailureOfTheTestEnvironmentAtAnotherBuildIsNotThisOnes()
    {
        using var rig = await Built(new RingOptions { Mode = RingMode.None });
        rig.Ops.Rings[("shop", 0)] = new RingOps.Ring { Version = "1.1.0", Asked = "1.2.0-rc.4", Act = "Update", State = "Failed", Reason = "months ago" };

        await rig.Pass();
        Assert.Equal("asked", rig.Words);
        rig.Ops.Fail(0, "this one");
        await rig.Pass();
        Assert.Equal("asked failed asked", rig.Words);
        rig.Ops.Land(0);
        await rig.Pass();

        Assert.Equal(["update shop/test 1.3.0-rc.1", "update shop/test 1.3.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked failed asked up", rig.Words);
        Assert.DoesNotContain("months ago", Said(rig.Release));
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    [Fact]
    public async Task ARingThatWasNotMadeAtTheBuildBeforeIsMadeAnewAtThisOne()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Fail(7, "the container did not start");
        await rig.Says(Rc2);

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        rig.Ops.Fail(7, "a first time");
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7", "make shop/7 1.3.0-rc.2", "remove shop/7"], rig.Ops.Filed);
        Assert.Equal("asked anew asked failed", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    // The new version's build is out before the ring of the one its milestone named goes: that ring takes no build of another version.
    [Fact]
    public async Task ARingAtAnotherVersionIsMadeAnewForTheOneItsMilestoneNamesNow()
    {
        const string other = "shop/v1.4.0-rc.1";
        using var rig = await Walked();
        rig.Rig.Board.Cards[3].ClosedAt = null;
        rig.Release.Milestone = rig.Rig.Board.Cards[3].Milestone = rig.Rig.Board.Titled(M14).Number;
        await rig.Says(other);

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7", "make shop/7 1.4.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked up anew asked up", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    // The hand answered a hold by taking the ring down: lifted, it is made again and no second hand is asked.
    [Fact]
    public async Task ARingAHandTookDownWhileItsReleaseWasHeldIsMadeAgainOnceLifted()
    {
        using var rig = await Built();
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();
        await rig.Says(Rc2);
        await rig.Pass();
        rig.Ops.Fail(7, "no");
        await rig.Pass();
        rig.Ops.Fail(7, "nor this time");
        await rig.Pass();
        Assert.Equal("asked up asked failed asked held", rig.Words);
        rig.Ops.Rings.Clear();
        rig.Release.Labels.Remove(Labels.Hand);

        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal("make shop/7 1.3.0-rc.2", rig.Ops.Filed[^1]);
        Assert.Equal("asked up asked failed asked held asked up", rig.Words);
        Assert.DoesNotContain(Labels.Hand, rig.Release.Labels);
    }

    // The harness stopped between the label and the word, of a ring a person took down and of one Ops refuses: the label is
    // there, and once it is lifted the word is said and nothing was made behind the person's back.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARingThatWaitsForAHandWearsTheLabelBeforeItIsSaid(bool taken)
    {
        using var rig = await Built();
        if (taken)
        {
            await rig.Pass();
            rig.Ops.Land(7);
            await rig.Pass();
            rig.Ops.Rings.Clear();
        }
        else rig.Ops.Refuse = "ProductHasNoTestRing";
        var filed = rig.Ops.Filed.Count;
        rig.Rig.Board.NextCommentThrows = new ProviderException("the board stopped answering", 502);

        await rig.Pass();
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        await rig.Pass();
        Assert.Equal(taken ? "asked up" : "", rig.Words);
        rig.Release.Labels.Remove(Labels.Hand);
        await rig.Pass();

        Assert.Equal(taken ? "asked up held" : "held", rig.Words);
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        Assert.Equal(filed, rig.Ops.Filed.Count);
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
        // It published nothing: its milestone stays open for the next one, and the ring goes all the same.
        await ReleasePairs.Keep(rig.Rig.Board, rig.Locks, new LockHolder("box", "milestones", "Milestones", DateTimeOffset.UtcNow, "box"), (await rig.Tree()).Unfiled(), [], "release", new HashSet<int>(), NullLogger.Instance, CancellationToken.None,
            published: (_, _) => Task.FromResult(false));
        Assert.All(await rig.Rig.Board.Milestones(), m => Assert.True(m.Open));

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

        if (state != "Gone") said += " anew";
        Assert.Contains("a hand took its ring down in Ops", note);
        Assert.StartsWith(up ? "asked up held" : "asked held", said);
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

    // A story that joins a release whose build is out goes in the next one, and sends it back to no analysis: not even
    // where a job that broke left it in Ready.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoryThatJoinsAReleaseWithABuildSendsItBackToNoAnalysis(bool built)
    {
        var ringed = Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() } };
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(4, "Merged", "area:shop").Wears(4, M13).Story(7, "Ready", Release).Wears(7, M13).Analyzed(7, 3);
        var run = new ReleaseRun { Builds = built ? [new ReleaseBuild(Rc1, "abcdef1234567890", DateTimeOffset.UtcNow) { Shipped = [3] }] : [] };
        var snapshot = board.Build() with { Runs = new Dictionary<int, ReleaseRun> { [7] = run } };

        Assert.Equal(built, SampleWorkers.Plan(snapshot, ringed).Items.Any(i => i.Kind == WorkKind.Release && i.Why == ReleaseJob.AskedBy(7)));
        Assert.Equal(built ? [] : [7], WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, ringed).Regrown().Select(r => r.Release));
    }

    // A release that is walked gives the fleet's turn up, and takes it in order for its next build and for its version,
    // however lately its walk touched it: of two that are walked and both ready one goes on, then the other. One whose
    // job runs keeps it.
    [Theory]
    [InlineData("walked", "first cut", 9, null)]
    [InlineData("walked", "ready", 9, null)]
    [InlineData("next build", "first cut", 9, 7)]
    [InlineData("version", "first cut", 9, 7)]
    [InlineData("next build", "ready", 7, 9)]
    [InlineData("next build", "next build", 7, 9)]
    [InlineData("version", "next build", 7, 9)]
    [InlineData("next build", "ready, due first", 9, 7)]
    [InlineData("next build", "runs", null, 7)]
    [InlineData("version", "runs", null, 7)]
    [InlineData("runs", "next build", null, 9)]
    [InlineData("walked", "next build", 9, null)]
    [InlineData("red runs", "ready", 9, null)]
    public void AReleaseThatIsWalkedGivesItsTurnUpAndTakesItInOrderForItsNextBuildAndItsVersion(string shop, string clinic, int? cuts, int? waits)
    {
        var ringed = Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new(), ["clinic"] = new() } };
        var now = DateTimeOffset.UtcNow;
        var board = new Fixture().At(now);
        var runs = new Dictionary<int, ReleaseRun>();
        void Release(int n, int story, string product, string milestone, string stands)
        {
            var ready = stands.StartsWith("ready", StringComparison.Ordinal);
            if (stands.EndsWith("due first", StringComparison.Ordinal)) board.Planned(milestone, now);
            if (stands == "runs") board.HeldBy(n, "box2", at: now);
            board.Story(n, ready ? "Ready" : "In-Progress", $"release,area:{product}", title: product, subs: stands == "red runs" ? 1 : 0, quiet: TimeSpan.FromMinutes(5)).Wears(n, milestone);
            if (stands == "red runs") board.OpenSubIssues(n, 1).Story(5, "Analyze", $"area:{product}", title: "Regression red on main (Shop)", parent: n, quiet: TimeSpan.FromHours(72)).HeldBy(5, "box2", at: now);
            if (stands != "version") board.Story(story, stands == "walked" ? "QA" : "Merged", $"area:{product}").Wears(story, milestone);
            if (!ready && stands != "first cut") runs[n] = new() { Builds = [new ReleaseBuild($"{milestone}.0-rc.1", "abcdef1234567890", now) { Shipped = [story] }] };
        }
        Release(7, 3, "shop", M13, shop);
        Release(9, 4, "clinic", "clinic/v2.0", clinic);

        var plan = SampleWorkers.Plan(board.Build() with { Runs = runs }, ringed);

        Assert.Equal(cuts is { } one ? [one] : [], plan.Items.Where(i => i.Kind == WorkKind.Release && i.Why == ReleaseJob.AskedBy(i.Story ?? 0)).Select(i => i.Story!.Value));
        Assert.Equal(waits is null ? [] : [waits == 7 ? "release #7 (shop) waits its turn behind release #9 (clinic): one release cuts at a time" : "release #9 (clinic) waits its turn behind release #7 (shop): one release cuts at a time"],
            plan.Notes.Where(n => n.Contains("waits its turn", StringComparison.Ordinal)));
    }

    // The same, taken by the job off the board as it stands: the release cuts while another product's is walked, and its
    // next build and its version wait while that one's are cut. The walk moved that one a moment ago, and its product's
    // Ring may be configured on another machine alone.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABuildAndAVersionWaitForTheCutOfAnotherReleaseAndNotForItsWalk(bool here)
    {
        using var rig = await RingedRig(locks: new RingLocks());
        if (here) rig.Rig.Options.Products["clinic"].Ring = new RingOptions { Domain = "clinic.test" };
        var board = rig.Rig.Board;
        var other = board.Add(9, "Clinic 2.0", stage: Stages.InProgress, labels: ["release", "area:clinic"]);
        other.Milestone = board.Titled("clinic/v2.0").Number;
        other.TouchedAt = DateTimeOffset.UtcNow;
        await board.Comment(9, $"Built.\n{Markers.ReleaseBuilt("clinic/v2.0.0-rc.1", "abcdef1234567890")}");
        await Lands(rig.Rig, 41);
        Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        board.Cards[41].Stage = Stages.Ready;
        await FixedOnTheLine(rig.Rig, 41, line: Line13);
        const string behind = "release #7 waits its turn behind release #9 (Clinic 2.0): one release cuts at a time";

        rig.Locks.Held["9"] = new LockHolder("box2", "release-9", nameof(WorkKind.Release), DateTimeOffset.UtcNow);
        var build = await rig.Rig.Run(Asked());
        Assert.Equal((behind, true, 1), (build.Summary, build.Idle, rig.Rig.Repo.Dispatched.Count));
        await board.Comment(9, $"Built.\n{Markers.ReleaseBuilt("clinic/v2.0.0-rc.2", "bbcdef1234567890")}");
        rig.Locks.Held.Remove("9");
        await rig.Rig.Run(Asked());
        await Out(rig.Rig, Rc2);
        await rig.Ship(Rc2);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;

        rig.Locks.Held["9"] = new LockHolder("box2", "release-9", nameof(WorkKind.Release), DateTimeOffset.UtcNow);
        var version = await rig.Rig.Run(Asked());
        Assert.Equal((behind, true, 2), (version.Summary, version.Idle, rig.Rig.Repo.Dispatched.Count));
        rig.Locks.Held.Remove("9");
        await rig.Rig.Run(Asked());
        Assert.EndsWith("version = 1.3.0 }", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // A story left open under a closed red of the milestone is the release's: its build carries it, and the version waits
    // for its walk as for any other's.
    [FactOn("linux")]
    public async Task TheVersionWaitsForTheWalkOfAStoryLeftUnderAClosedRedOfTheMilestone()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await Lands(rig.Rig, 21);
        var red = board.Add(30, RedRig.ShopRed, stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: ["p1"]);
        red.Milestone = issue.Milestone;
        red.Children.Add(21);

        await rig.Builds(Rc1);
        var both = await rig.Rig.Run(Asked());
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var left = await rig.Rig.Run(Asked());

        Assert.Equal([21, 41], issue.Comments.Select(c => Markers.BuildShippedOf(c.Body)).Single(s => s is not null)!.Value.Stories.Order());
        Assert.EndsWith($"its build `{Rc1}` waits for the walk of #21, #41", both.Summary);
        Assert.EndsWith($"its build `{Rc1}` waits for the walk of #21", left.Summary);
        Assert.Single(rig.Rig.Repo.Dispatched);
        board.Cards[21].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Run(Asked());
        Assert.EndsWith("version = 1.3.0 }", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // Between the turn taken and the word that its cut started, or was pressed, nothing on the issue tells a next build
    // or a version from a release that is walked: its job's lock does, and another's job that asks right then waits.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReleaseWhoseJobTookTheTurnKeepsItBeforeItSaysAnything(bool version)
    {
        using var rig = await RingedRig(locks: new RingLocks());
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        if (version) board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        else await FixedOnTheLine(rig.Rig, 41, line: Line13);
        var other = Issue(rig.Rig, n: 12);
        rig.Locks.Held["7"] = new LockHolder("box", "release-7", nameof(WorkKind.Release), DateTimeOffset.UtcNow);
        var said = issue.Comments.Count;
        (JobOutcome Outcome, int Said, int Pressed)? asked = null;
        rig.Locks.LetGo = async name =>
        {
            if (name != ReleaseJob.TurnLock) return;
            rig.Locks.LetGo = null;
            var outcome = await new ReleaseJob(Asked(12), rig.Rig.Ctx, new JobHistory(Path.Combine(rig.Rig.Root, "other"))).Run(2, rig.Rig.Log, CancellationToken.None);
            asked = (outcome, issue.Comments.Count, rig.Rig.Repo.Dispatched.Count);
        };

        await rig.Rig.Run(Asked());

        Assert.Equal((said, 1), (asked?.Said, asked?.Pressed));
        Assert.Equal($"release #12 waits its turn behind release #7 ({(await board.Stories()).Single(i => i.Number == 7).Title}): one release cuts at a time", asked?.Outcome.Summary);
        Assert.Equal(Stages.Ready, other.Stage);
        Assert.Equal(2, rig.Rig.Repo.Dispatched.Count);
        Assert.EndsWith(version ? "version = 1.3.0 }" : "version = 1.3.0-rc.2 }", rig.Rig.Repo.Dispatched[^1].Inputs);
    }

    // The version of a release issue that was closed unpublished after a build is asked for again by another: its builds
    // are numbered on from the first one's, and the line's branch goes to them where nothing of it is lost. One that
    // holds what the build does not stands where it is, a person's.
    [TheoryOn("linux")]
    [InlineData("walked")]
    [InlineData("returned")]
    [InlineData("diverged")]
    public async Task AVersionAskedForAgainAfterItsReleaseWasClosedUnpublishedIsBuiltAnew(string how)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        var first = Issue(rig.Rig, M13, scope: 41);
        var line = await rig.Builds(Rc1);
        if (how == "diverged") line = await FixedOnTheLine(rig.Rig, 41, line: Line13);
        first.ClosedAt = DateTimeOffset.UtcNow;
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        await Lands(rig.Rig, 42);
        var issue = Issue(rig.Rig, M13, n: 12, scope: 42);

        await rig.Rig.Run(Asked(12));
        await Out(rig.Rig, Rc2, 12);
        var built = Pressed(issue);
        Assert.Equal(how == "diverged" ? line : built, await rig.Rig.Head(Line13));
        await rig.Ship(Rc2);
        var tip = how == "returned" ? await FixedOnTheLine(rig.Rig, 42, line: Line13) : built;
        if (how != "returned") board.Cards[42].ClosedAt = DateTimeOffset.UtcNow;
        var next = await rig.Rig.Run(Asked(12));

        Assert.Contains(Rc2, Said(issue));
        Assert.Equal(how == "diverged" ? 2 : 3, rig.Rig.Repo.Dispatched.Count);
        if (how == "diverged") Assert.Contains($"`{Line13}`, at `{line[..8]}`, does not hold `{Rc2}`, the build before this one, at `{built[..8]}`", next.Summary);
        else Assert.Equal($"{{ tested_sha = {tip}, version = {(how == "returned" ? "1.3.0-rc.3" : "1.3.0")} }}", rig.Rig.Repo.Dispatched[^1].Inputs);
        Assert.Equal(how == "diverged", issue.Labels.Contains(Labels.Hand));
        if (how == "diverged") Assert.Equal(line, await rig.Rig.Head(Line13));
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
        Assert.Equal(Rc1, (await rig.WalkedAt())?.Tag);
        await rig.Rig.Board.Comment(7, $"Built.\n{Markers.ReleaseBuilt(Rc2, "bbcdef1234567890")}");
        rig.Locks.Held["3"] = new LockHolder("dev2", "qa-3", nameof(WorkKind.Qa), DateTimeOffset.UtcNow, "x");

        var waiting = await rig.Pass();

        Assert.Contains("its ring waits for the walk of #3", waiting);
        Assert.Null(await rig.WalkedAt());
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
        Assert.Equal(Rc2, (await rig.WalkedAt())?.Tag);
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
    // whatever the default branch took since. What only the test tenant proves holds the close and not it.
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
        // The fix's own commit is on the remote and in no clone yet.
        var fix = await rig.Rig.Commit("app#41: fix(shop): the price (#88)", "side");
        rig.Rig.Repo.Merged[^2] = rig.Rig.Repo.Merged[^2] with { MergeSha = fix };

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
    public async Task AStoryOfAnotherVersionThatABuildCarriesIsWalkedWithItAndKeepsItsMilestone()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 44);
        board.Cards[44].Milestone = board.Titled(M14).Number;
        Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;

        var waiting = await rig.Rig.Run(Asked());

        Assert.Contains("waits for the walk of #44", waiting.Summary);
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Equal((Stages.Released, board.Titled(M14).Number), (board.Cards[44].Stage, board.Cards[44].Milestone));
        board.Cards[44].ClosedAt = DateTimeOffset.UtcNow;
        await rig.Rig.Run(Asked());
        Assert.EndsWith("version = 1.3.0 }", rig.Rig.Repo.Dispatched[^1].Inputs);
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

    // The milestone changed after a build: that build is of another version, and the one the issue asks for now is cut
    // from the default branch as any first build, whatever its stories closed as.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReleaseWhoseMilestoneWasChangedAfterABuildStartsWithABuildOfItsNewVersion(bool analyzed)
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        if (analyzed) await board.Comment(7, $"Read.\n{Markers.ReleaseAnalyzed("1.3.0")}");
        var built = await rig.Builds(Rc1);
        var head = await Lands(rig.Rig, 45);
        issue.Milestone = board.Titled(M14).Number;
        board.Cards[45].Milestone = issue.Milestone;
        board.Cards[45].ClosedAt = DateTimeOffset.UtcNow;

        var outcome = await rig.Rig.Run(Asked());
        if (analyzed)
        {
            Assert.Equal(Stages.Analyze, issue.Stage);
            Assert.Single(rig.Rig.Repo.Dispatched);
            await board.Comment(7, $"Read again.\n{Markers.ReleaseAnalyzed("1.4.0")}");
            issue.Stage = Stages.Ready;
            outcome = await rig.Rig.Run(Asked());
        }
        await Out(rig.Rig, "shop/v1.4.0-rc.1");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal([$"{{ tested_sha = {built}, version = 1.3.0-rc.1 }}", $"{{ tested_sha = {head}, version = 1.4.0-rc.1 }}"], rig.Rig.Repo.Dispatched.Select(d => d.Inputs));
        Assert.Equal((built, head), (await rig.Rig.Head(Line13), await rig.Rig.Head("release/shop/1.4")));
        Assert.Equal("1.4.0-rc.1", Assert.Single((await rig.Tree()).Ringed()).Version);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
    }

    // The milestone changed while the press was out: the build it brings opens the line of its own version.
    [FactOn("linux")]
    public async Task ABuildThatComesOutAfterItsMilestoneWasChangedOpensItsOwnLine()
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        await rig.Rig.Run(Asked());
        issue.Milestone = rig.Rig.Board.Titled(M14).Number;

        await Out(rig.Rig, Rc1);

        Assert.Equal(Pressed(issue), await rig.Rig.Head(Line13));
        Assert.NotEqual(0, (await Shell.Run("git", ["rev-parse", "-q", "--verify", "refs/heads/release/shop/1.4"], rig.Rig.Remote)).ExitCode);
        Assert.Empty((await rig.Tree()).Ringed());
        Assert.Empty((await rig.Tree()).Unshipped());
    }

    // The ring of the version it was goes, whatever the new milestone is, and the issue says once why its build counts no more.
    [Theory]
    [InlineData(M14)]
    [InlineData("Sprint 12")]
    [InlineData(null)]
    public async Task ARingAtABuildOfAnotherVersionThanItsMilestoneNamesIsRemovedAndSaidOnce(string? milestone)
    {
        using var rig = await Walked();
        rig.Release.Milestone = milestone is null ? null : rig.Rig.Board.Titled(milestone).Number;

        await rig.Tell();
        await rig.Tell();
        await rig.Pass();
        rig.Ops.Land(7);
        await rig.Pass();

        Assert.Equal(["make shop/7 1.3.0-rc.1", "remove shop/7"], rig.Ops.Filed);
        Assert.Equal("asked up gone", rig.Words);
        Assert.Single(rig.Release.Comments, c => c.Body.Contains(Markers.ReleaseOther(Rc1), StringComparison.Ordinal));
        Assert.Empty(rig.Locks.Held);
        var issue = (await rig.Rig.Board.Stories()).Single(i => i.Number == 7);
        var tree = await rig.Tree();
        Assert.False(tree.AllWalked(issue));
        Assert.Empty(tree.Ringed());
    }

    // What merged into the line after the last build is brought by the next one, whoever closed its story.
    [FactOn("linux")]
    public async Task AFixOnTheLineWhoseStoryAHandClosedGoesOutInTheNextBuildBeforeTheVersion()
    {
        using var rig = await RingedRig();
        var board = rig.Rig.Board;
        await Lands(rig.Rig, 41);
        Issue(rig.Rig, M13, scope: 41);
        var first = await rig.Builds(Rc1);
        var tip = await FixedOnTheLine(rig.Rig, 41, line: Line13);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;

        await rig.Rig.Run(Asked());
        await Out(rig.Rig, Rc2);
        await rig.Ship(Rc2);
        await rig.Rig.Run(Asked());

        Assert.Equal([$"{{ tested_sha = {first}, version = 1.3.0-rc.1 }}", $"{{ tested_sha = {tip}, version = 1.3.0-rc.2 }}", $"{{ tested_sha = {tip}, version = 1.3.0 }}"], rig.Rig.Repo.Dispatched.Select(d => d.Inputs));
    }

    // A harness whose product has no Ring yet reads nothing of the walk: it takes no release another one gave a build, or pressed one for.
    [TheoryOn("linux")]
    [InlineData(true, Stages.InProgress)]
    [InlineData(false, Stages.InProgress)]
    [InlineData(true, Stages.Ready)]
    public async Task AReleaseWithABuildIsLeftAloneWhereItsProductHasNoRing(bool built, string stage)
    {
        using var rig = await RingedRig();
        await Lands(rig.Rig, 41);
        var issue = Issue(rig.Rig, M13, scope: 41);
        if (built) await rig.Builds(Rc1);
        else await rig.Rig.Run(Asked());
        rig.Rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var o = rig.Rig.Options;
        (issue.Stage, o.Products["shop"].Ring) = (stage, null);
        var said = issue.Comments.Count;

        var outcome = await rig.Rig.Run(Asked());
        var repos = new RepositorySet([(rig.Rig.Repo, o.Repositories[0]), (rig.Rig.LibRepo, o.Repositories[1])]);
        var reader = new SnapshotReader(rig.Rig.Board, repos, rig.Locks, o);
        var issues = await rig.Rig.Board.Stories();
        await reader.ReadDispatched(issues, []);
        var tree = new ReleaseIssues(issues, "release", ReleaseIssues.Products(o), new HashSet<int>(), _ => false)
        {
            Prefixes = ReleaseIssues.PrefixesOf(o.Workers.Values.Where(w => w.Type == "Release")), WalkedElsewhere = await reader.ReadWalkedElsewhere(issues),
        };
        var (due, notes) = tree.Plan(Worker.Compile(o), new Dictionary<string, string>());

        Assert.True(outcome.Idle, outcome.Summary);
        Assert.Contains("no Ring of Shop is configured here", outcome.Summary);
        Assert.Equal(said, issue.Comments.Count);
        Assert.Single(rig.Rig.Repo.Dispatched);
        Assert.Empty(due);
        Assert.Contains(notes, n => n.StartsWith("release #7 ", StringComparison.Ordinal) && n.Contains("no Ring of Shop is configured here", StringComparison.Ordinal));
    }

    // What a build brought and wears no product's label, or two, is walked for its release's product, there where the release
    // is and not on the default product, whether its releases have rings or not; one of another product alone is that one's.
    [TheoryOn("linux")]
    [InlineData("area:kit", RingMode.Own, true)]
    [InlineData("area:shop area:clinic", RingMode.Own, true)]
    [InlineData("area:kit", RingMode.None, true)]
    [InlineData("area:clinic", RingMode.Own, false)]
    [InlineData("area:kit", null, true)]
    [InlineData("area:shop area:clinic", null, true)]
    public async Task AStoryOfNoOneProductIsWalkedForItsReleases(string labels, RingMode? mode, bool shops)
    {
        using var rig = await RingedRig(new RingOptions { Mode = mode ?? RingMode.Own });
        var (board, o) = (rig.Rig.Board, rig.Rig.Options);
        o.Products["clinic"].Default = true;
        await Lands(rig.Rig, 41);
        await Lands(rig.Rig, 44);
        board.Cards[44].Labels = [.. labels.Split(' '), "p1"];
        Issue(rig.Rig, M13, scope: 41);
        await rig.Builds(Rc1);
        if (labels == "area:clinic") board.Cards[44].Milestone = board.Cards[7].Milestone;
        if (mode is null) o.Products["shop"].Ring = null;

        var tree = await rig.Tree();
        var story = (await board.Stories()).Single(i => i.Number == 44);
        var walked = ReleaseRing.LabelsOf(tree, story, o);
        var on = ReleaseRing.WalkedOn(tree, story, o.Products["shop"], o);
        var (asked, _) = await ReleaseRing.Of(rig.Rig.Ctx, 44, story.Labels, CancellationToken.None);

        Assert.Equal(shops ? [.. labels.Split(' ').Where(l => l == "area:kit"), "area:shop", "p1"] : [.. labels.Split(' '), "p1"], walked.Order());
        Assert.Equal(walked.Order(), asked.Order());
        Assert.Equal(shops ? "Shop" : "Clinic", QaJob.ProductOf(walked, o.Products)?.Name);
        Assert.Equal(shops && mode == RingMode.Own ? 7 : null, on?.Number);
    }

    // The walker's user and password go nowhere the configuration does not allow: a ring Ops names there is a hand's.
    [Fact]
    public async Task ARingAtAnAddressItsProductDoesNotAllowIsAHandsAndNobodyIsWalkedThere()
    {
        using var rig = await Built(new RingOptions { Mode = RingMode.Own });
        rig.Rig.Options.Products["shop"].Ring!.Domain = "rings.example";
        await rig.Pass();
        rig.Ops.Land(7);

        var note = await rig.Pass();

        Assert.Contains("at an address its product's `Ring` does not allow (https, under `rings.example`)", note);
        Assert.Equal("asked held", rig.Words);
        Assert.Contains(Labels.Hand, rig.Release.Labels);
        Assert.Contains(RingUrl, Said(rig.Release));
        // A word written while another domain was allowed is read by what is allowed now, and one of another login never.
        await rig.Rig.Start();
        await rig.Rig.Board.Comment(7, $"Up.\n{Markers.ReleaseRing(RingUrl, Rc1)}");
        Assert.Null(await rig.WalkedAt());
        rig.Rig.Options.Products["shop"].Ring!.Domain = "shop.test";
        Assert.Equal(RingUrl, (await rig.WalkedAt())?.Url);
    }

    // A hand moved the release out of its columns with a build out: said, not undone, and its ring's age goes on being told.
    [Theory]
    [InlineData(Stages.Qa)]
    [InlineData(Stages.Backlog)]
    [InlineData(Stages.Analyze)]
    public async Task AReleaseWithABuildThatAHandMovedAwayIsSaidInThePlan(string stage)
    {
        using var rig = await Walked();
        rig.Rig.Board.Cards[3].ClosedAt = null;
        rig.Release.Stage = stage;
        rig.Clock.Advance(TimeSpan.FromHours(3));

        var (due, notes) = (await rig.Tree()).Plan(Worker.Compile(rig.Rig.Options), new Dictionary<string, string>());
        var ring = await rig.Pass();

        Assert.Empty(due);
        Assert.Contains(notes, n => n.StartsWith("release #7 ", StringComparison.Ordinal) && n.Contains($"its build `{Rc1}` is out, and it stands in {stage}", StringComparison.Ordinal));
        Assert.Contains("3.0 h since it was asked for", ring);
        Assert.Equal(stage, rig.Release.Stage);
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
        await rig.Says(Rc2);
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
