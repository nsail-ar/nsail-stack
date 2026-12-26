// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A gate's green is of the main it merged: a head whose main has since changed what it changes or
// builds on is gated again before it merges, and one whose main moved elsewhere lands as it is.
public sealed class GateLapseTests : IDisposable
{
    const string Solution = "S.slnx";
    const string Kit = "src/Kit/Kit.csproj";
    const string Other = "src/Other/Other.csproj";
    const string App = "src/App/App.csproj";
    const string Branch = "story/app-1";

    readonly string _root = Directory.CreateTempSubdirectory("lapse").FullName;

    static BuildOptions Build => new() { Solution = Solution, Roots = ["src", "test"] };

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public void ALapseTakesTheGreenAndANewVerdictStandsAfterIt()
    {
        string[] green = [Markers.Gate(true, "abc", "111")];
        string[] lapsed = [.. green, Markers.GateLapsed("abc", "222")];

        Assert.Equal(CiState.Green, Markers.GateAt(green, "abc"));
        Assert.Equal("111", Markers.GatedOn(green, "abc"));
        Assert.Null(Markers.GateAt(lapsed, "abc"));
        Assert.Null(Markers.VerdictAt(lapsed, "abc"));
        Assert.Null(Markers.GatedOn(lapsed, "abc"));
        Assert.Equal(CiState.Green, Markers.GateAt([.. lapsed, Markers.Gate(true, "abc", "222")], "abc"));
        Assert.Equal("222", Markers.GatedOn([.. lapsed, Markers.Gate(true, "abc", "222")], "abc"));
        Assert.Equal(CiState.Red, Markers.VerdictAt([.. lapsed, Markers.Gate(false, "abc")], "abc"));
        Assert.Equal(CiState.Green, Markers.GateAt([.. green, Markers.Gate(false, "abc")], "abc"));
    }

    // A thread of verdicts that name no machine reads as it did.
    [Fact]
    public void AThreadWrittenBeforeVerdictsNamedTheirMachineIsStillRead()
    {
        string[] whole = [$"green\n\n— harness\n{Markers.Gate(true, "abc", "111")}\n{Markers.GateWhole("abc")}"];

        Assert.Equal(CiState.Green, Markers.VerdictAt(whole, "abc"));
        Assert.Equal("111", Markers.GatedOn(whole, "abc"));
        Assert.True(Markers.WholeGreenAt(whole, "abc"));
        Assert.False(Markers.WholeGreenAt([Markers.Gate(true, "abc", "111")], "abc"));
        Assert.False(Markers.WholeGreenAt([.. whole, Markers.GateLapsed("abc", "222")], "abc"));
        Assert.False(Markers.WholeGreenAt([.. whole, Markers.GateLapsed("abc", "222"), Markers.Gate(true, "abc", "222")], "abc"));
    }

    // The form a Harness of the version before reads, written out: each verdict of this one matches it, and
    // who gave it is a line that Harness takes for no verdict.
    [Fact]
    public async Task AHarnessOfTheVersionBeforeReadsTheVerdictsThisOneWrites()
    {
        const string before = @"^<!-- harness:gate:(green|red|waits|lapsed):([0-9a-f]+)(?::([0-9a-f]+))? -->[ \t]*\r?$";
        const string sha = "78369e06aaaaaaaa";
        foreach (var (exit, word) in new[] { (0, "green"), (1, "red") })
        {
            var repo = new GateOnceTests.OneThread();
            var (job, log) = GateOnceTests.Gate(repo, "emma-i9");
            await job.Judge(4324, sha, GateOnceTests.UngatedMain(), "/w/slots/slot-1", new ShellResult(exit, exit == 0 ? "" : "  Failed NSail.A.T.One [3 ms]\n", TimedOut: false), log, CancellationToken.None);

            var read = System.Text.RegularExpressions.Regex.Matches(Assert.Single(repo.Said).Body, before, System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.Equal((word, sha), (Assert.Single(read).Groups[1].Value, read[0].Groups[2].Value));
        }
        Assert.DoesNotMatch(before, Markers.GateBy(sha, "emma-i9", "0.1.2446+abc"));
        Assert.Equal("said", new Markers("harness:review").Strip($"said{Markers.GateBy(sha, "a-->b", "1")}"));
    }

    [Fact]
    public void AGreenThatNamesNoMainNeverLapses()
    {
        Assert.Equal(CiState.Green, Markers.GateAt([Markers.Gate(true, "abc")], "abc"));
        Assert.Null(Markers.GatedOn([Markers.Gate(true, "abc")], "abc"));
    }

    [Theory]
    [InlineData("src/Kit/Thing.cs", "src/Kit/More.cs", true)]
    [InlineData("src/App/Page.cs", "src/Kit/Thing.cs", true)]
    [InlineData("src/Kit/Thing.cs", "src/App/Page.cs", true)]
    [InlineData("src/Kit/Thing.cs", "src/Other/Else.cs", false)]
    [InlineData("src/Kit/Thing.cs", "docs/guide.md", false)]
    [InlineData("src/Kit/Thing.cs", "Directory.Build.props", null)]
    public async Task AHeadAndMainMeetWhereOneChangedWhatTheOtherChangedOrBuildsOn(string own, string mains, bool? meets)
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, own);
        var main = await Move(origin, mains);
        await Shell.Git(origin, "checkout", "-q", "--detach", sha);
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "--no-edit", "-q", main);

        Assert.Equal(meets, await new DotNetBuilder(Build, 4).Meets(origin, gated, main));
    }

    [Fact]
    public async Task ACleanReadWhoseMainMovedUnderItsGateIsApprovedAndGatedAgain()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var main = await Move(origin, "src/Kit/More.cs");
        var (job, repo, board, workspace) = Arrange(origin, sha, gated);

        var ending = await Decide(job, workspace, sha);

        Assert.Equal("Approved", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains(Markers.GateLapsed(sha, main), StringComparison.Ordinal));
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:review:approved:{sha}", StringComparison.Ordinal));
        Assert.Contains((sha, Markers.GateContext, "pending"), repo.Statuses);
        Assert.Null(Markers.GateAt(repo.Said.Select(s => s.Body), sha));
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("gated again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACleanReadWhoseMainMovedElsewhereLands()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        await Move(origin, "src/Other/Else.cs");
        var (job, repo, _, workspace) = Arrange(origin, sha, gated);

        var ending = await Decide(job, workspace, sha);

        Assert.Equal("Clean", ending.Event);
        Assert.Equal([7], repo.Merges);
        Assert.DoesNotContain(repo.Said, s => s.Body.Contains("harness:gate:lapsed", StringComparison.Ordinal));
    }

    // A head not read holds no place, so an approved one lands before it: its green, of a tree main no
    // longer makes, stands while what landed touches nothing it changes or builds on.
    [Theory]
    [InlineData("src/Other/Else.cs", true)]
    [InlineData("src/Kit/More.cs", false)]
    public async Task AnUnreadHeadsGreenStandsWhileWhatLandedTouchesNothingOfIt(string landed, bool stands)
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var tree = (await Shell.Git(origin, "rev-parse", $"{sha}^{{tree}}")).Trim();
        await Move(origin, landed);
        var (job, repo, _, workspace) = Arrange(origin, sha, gated);
        repo.Before.Clear();
        repo.Before.Add(Note($"{Markers.Gate(true, sha, gated)}\n{Markers.GateStack(sha, tree, [])}"));

        var ending = await Decide(job, workspace, sha);

        Assert.Equal(stands ? "Clean" : "Approved", ending.Event);
        Assert.Equal(stands ? [7] : [], repo.Merges);
        Assert.Equal(!stands, repo.Said.Any(s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal)));
    }

    // The read runs beside the selected run its green owes: a clean read lands only once that run said
    // green; while it goes on the head is approved and waits; one owed past its clock with nothing said
    // takes the green back, and the head is gated again. A read that ends after the run's red, its wait
    // on main's own red, or its red by time — each of which took the green back — lands nothing.
    [Theory]
    [InlineData("going", "Approved", false, false)]
    [InlineData("green", "Clean", true, false)]
    [InlineData("lost", "Approved", false, true)]
    [InlineData("red", "Approved", false, false)]
    [InlineData("waits", "Approved", false, false)]
    [InlineData("late", "Approved", false, false)]
    public async Task ACleanReadLandsOnlyOnceItsSelectedRunIsGreen(string selected, string ended, bool lands, bool lapses)
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var tree = (await Shell.Git(origin, "rev-parse", $"{sha}^{{tree}}")).Trim();
        var (job, repo, _, workspace) = Arrange(origin, sha, gated);
        var until = selected == "lost" ? DateTimeOffset.UtcNow.AddMinutes(-1) : DateTimeOffset.UtcNow.AddMinutes(30);
        repo.Before.Clear();
        repo.Before.Add(Note($"{Markers.Gate(true, sha, gated)}\n{Markers.GateStack(sha, tree, [])}\n{Markers.SelectedOwed(sha, until)}"));
        if (selected == "green") repo.Before.Add(Note(Markers.Selected(true, sha)));
        var red = $"{Markers.GateLapsed(sha, gated)}\n{Markers.Gate(false, sha, gated)}";
        if (selected == "red") repo.Before.Add(Note($"{red}\n{Markers.GateFailed(sha, gated, new HashSet<string> { "Failed NSail.Optical.Web.Tests.HomeSchedulingCardsTests.ListsTheCards" })}\n{Markers.Selected(false, sha)}"));
        if (selected == "waits") repo.Before.Add(Note($"{Markers.GateLapsed(sha, gated)}\n{Markers.GateWaits(sha, gated)}"));
        if (selected == "late") repo.Before.Add(Note(red));

        var ending = await Decide(job, workspace, sha);

        Assert.Equal(ended, ending.Event);
        Assert.Equal(lands ? [7] : [], repo.Merges);
        Assert.Equal(!lands, repo.Said.Any(s => s.Body.Contains($"harness:review:approved:{sha}", StringComparison.Ordinal)));
        Assert.Equal(lapses, repo.Said.Any(s => s.Body.Contains(Markers.GateLapsed(sha, gated), StringComparison.Ordinal)));
    }

    // A head read clean before its selected run's clock ran out finds the lost run on its own path: the
    // green is taken back, and the review status and the story say it is gated again, as a read would.
    [Fact]
    public async Task AnApprovedHeadWhoseSelectedRunWasLostSaysItIsGatedAgain()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var tree = (await Shell.Git(origin, "rev-parse", $"{sha}^{{tree}}")).Trim();
        var (job, repo, board, _) = Arrange(origin, sha, gated);
        repo.Before.Clear();
        repo.Before.Add(Note($"{Markers.Gate(true, sha, gated)}\n{Markers.GateStack(sha, tree, [])}\n{Markers.SelectedOwed(sha, DateTimeOffset.UtcNow.AddMinutes(-1))}"));
        repo.Before.Add(Note($"read\n\n<!-- harness:review:approved:{sha} -->"));

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains(Markers.GateLapsed(sha, gated), StringComparison.Ordinal));
        Assert.Contains((sha, Markers.ReviewContext, "success"), repo.Statuses);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("said nothing by its clock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnApprovedHeadLandsWithNoSecondReadOnceItsNewGreenStands()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var main = await Move(origin, "src/Kit/More.cs");
        var (job, repo, _, _) = Arrange(origin, sha, gated);
        repo.Before.Add(Note($"read\n\n<!-- harness:review:approved:{sha} -->"));

        var lapsed = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.True(lapsed.Idle);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains(Markers.GateLapsed(sha, main), StringComparison.Ordinal));

        repo.Said.Add((7, Markers.Gate(true, sha, main)));
        await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
    }

    [Fact]
    public void AStackRidesBesideItsGreenAndGoesWithItsLapse()
    {
        string[] green = [$"{Markers.Gate(true, "abc", "111")}\n{Markers.GateStack("abc", "fee", [(6, "a6"), (9, "b9")])}"];

        var stack = Markers.StackOf(green, "abc");

        Assert.Equal("fee", stack?.Tree);
        Assert.Equal([(6, "a6"), (9, "b9")], stack?.Ahead);
        Assert.Equal(CiState.Green, Markers.GateAt(green, "abc"));
        Assert.Null(Markers.StackOf([.. green, Markers.GateLapsed("abc", "222")], "abc"));
        Assert.Empty(Markers.StackOf([$"{Markers.Gate(true, "abc", "111")}\n{Markers.GateStack("abc", "fee", [])}"], "abc")!.Value.Ahead);
        // A stack another verdict wrote is not the standing green's.
        Assert.Null(Markers.StackOf([Markers.Gate(true, "abc", "111"), Markers.GateStack("abc", "fee", [(6, "a6")])], "abc"));
        Assert.Empty(Markers.Ahead("-"));
        Assert.Equal("6-a6,9-b9", Markers.Ahead([(6, "a6"), (9, "b9")]));
    }

    // A head approved and green on the queue: the head before it, read clean too, then main as it stood.
    async Task<(ReviewJob Job, Repo Repo, string Sha, MemoryBoard Board)> Queued(string mains, Func<string, string, Task<string>> tree)
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var main = await Move(origin, mains);
        var (job, repo, board, _) = Arrange(origin, sha, gated);
        repo.Before.Clear();
        repo.Before.Add(Note($"{Markers.Gate(true, sha, gated)}\n{Markers.GateStack(sha, await tree(origin, main), [(6, "a6a6a6a6")])}"));
        repo.Before.Add(Note($"read\n\n<!-- harness:review:approved:{sha} -->"));
        repo.OtherThreads[6] = [Note("read\n\n<!-- harness:review:approved:a6a6a6a6 -->")];
        return (job, repo, sha, board);
    }

    // The tree that landing the head on main makes.
    static async Task<string> Landing(string origin, string head, string main)
    {
        await Shell.Git(origin, "checkout", "-q", "--detach", head);
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "--no-edit", "-q", main);
        var tree = (await Shell.Git(origin, "rev-parse", "HEAD^{tree}")).Trim();
        await Shell.Git(origin, "checkout", "-q", "main");
        return tree;
    }

    [Fact]
    public async Task AStackedGreenLandsOnceTheHeadBeforeItLandedAsTheTreeItTested()
    {
        var (job, repo, _, _) = await Queued("src/Kit/More.cs", (origin, main) => Landing(origin, Branch, main));
        repo.Others[6] = new PullRequest(6, "landed", false, "story/app-6", "a6a6a6a6", false);

        await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
        Assert.DoesNotContain(repo.Said, s => s.Body.Contains("harness:gate:lapsed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStackedGreenWaitsWhileTheHeadBeforeItIsOpen()
    {
        var (job, repo, _, board) = await Queued("src/Kit/More.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", false);
        board.Add(6, title: "queued", stage: Stages.Review);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.Contains("waits for #6", outcome.Summary);
        Assert.Empty(repo.Merges);
        Assert.DoesNotContain(repo.Said, s => s.Body.Contains("harness:gate:lapsed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStackThatTestedAnotherTreeLapsesWhereverMainMoved()
    {
        var (job, repo, sha, _) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "closed", false, "story/app-6", "a6a6a6a6", false);

        await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AHeadBeforeItSentBackByItsReadIsNoWait()
    {
        var (job, repo, sha, _) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", false);
        repo.OtherThreads[6] = [Note("read\n\n<!-- harness:review:findings:a6a6a6a6 -->")];

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    // A green stacked on a head nobody read clean: the approved one does not wait for that read, and is gated again.
    [Fact]
    public async Task AHeadBeforeItNotReadCleanIsNoWait()
    {
        var (job, repo, sha, board) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "unread", true, "story/app-6", "a6a6a6a6", false);
        repo.OtherThreads.Remove(6);
        board.Add(6, title: "unread", stage: Stages.Review);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    // A head read clean after this one's gate ran is in no stack that gate recorded: the first clean read
    // of this one waits for it all the same, whatever landed on main.
    [Fact]
    public async Task AFirstCleanReadWaitsForAnOlderHeadReadCleanSinceItsGate()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var tree = (await Shell.Git(origin, "rev-parse", $"{sha}^{{tree}}")).Trim();
        var (job, repo, board, workspace) = Arrange(origin, sha, gated);
        repo.Before.Clear();
        repo.Before.Add(Note($"{Markers.Gate(true, sha, gated)}\n{Markers.GateStack(sha, tree, [])}"));
        repo.Others[6] = new PullRequest(6, "older", true, "story/app-6", "a6a6a6a6", false);
        repo.OtherThreads[6] = [Note("read\n\n<!-- harness:review:approved:a6a6a6a6 -->")];
        board.Add(6, title: "older", stage: Stages.Review);

        var ending = await Decide(job, workspace, sha);

        Assert.Equal("Approved", ending.Event);
        Assert.Contains("waits for #6", ending.Summary);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:review:approved:{sha}", StringComparison.Ordinal));
        Assert.DoesNotContain(repo.Said, s => s.Body.Contains("harness:gate:lapsed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("release/1.2")]
    [InlineData("")]
    public async Task AnOlderApprovedHeadForAnotherBranchOrInConflictIsNoWait(string onto)
    {
        var (job, repo, sha, board) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", onto.Length == 0, Base: onto);
        board.Add(6, title: "queued", stage: Stages.Review);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    // A red's fix — main's, or the story that carries a merge-back that did not land — queues behind nothing.
    [Theory]
    [InlineData("CI red on main")]
    [InlineData("fix: carry release/optical/20261221's fixes to the default branch")]
    public async Task ARedsFixWaitsForNoApprovedHeadBeforeIt(string title)
    {
        var (job, repo, _, board) = await Queued("src/Kit/More.cs", (origin, main) => Landing(origin, Branch, main));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", false);
        board.Add(6, title: "queued", stage: Stages.Review);
        board.Cards[1].Title = title;

        await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
    }

    [Fact]
    public async Task AHeadBeforeItWhoseStoryIsHeldIsNoWait()
    {
        var (job, repo, sha, board) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", false);
        board.Add(6, title: "queued", stage: Stages.Review, labels: [Labels.Blocked]);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Stages.Backlog)]
    [InlineData(Stages.Released)]
    [InlineData(Stages.Qa)]
    public async Task AHeadBeforeItWhoseStoryNoGateTakesIsNoWait(string stage)
    {
        var (job, repo, sha, board) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "story/app-6", "a6a6a6a6", false);
        board.Add(6, title: "queued", stage: stage);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:gate:lapsed:{sha}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AHeadBeforeItThatNamesNoStoryIsNoWait()
    {
        var (job, repo, _, _) = await Queued("src/Other/Else.cs", (_, _) => Task.FromResult("feedfeed"));
        repo.Others[6] = new PullRequest(6, "queued", true, "feature/none", "a6a6a6a6", false);

        var outcome = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.DoesNotContain("waits for #6", outcome.Summary);
    }

    sealed class Repo(string remote, string sha) : DevJobRunTests.FileRepository(remote)
    {
        public List<PrNote> Before { get; } = [];

        // Other PRs as the provider reads them (the queued heads before this one).
        public Dictionary<int, PullRequest> Others { get; } = [];

        // Their threads, by PR.
        public Dictionary<int, List<PrNote>> OtherThreads { get; } = [];

        public List<int> Merges { get; } = [];

        public List<(string Sha, string Context, string State)> Statuses { get; } = [];

        public override Task<string> Login(CancellationToken ct = default)
        {
            return Task.FromResult("bot");
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            if (Others.ContainsKey(pr)) return Task.FromResult<IReadOnlyList<PrNote>>(OtherThreads.TryGetValue(pr, out var notes) ? notes : []);
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Before, .. Said.Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "bot"))]);
        }

        public override Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OpenPr>>([.. Others.Values.Where(o => o.Open)
                .Select(o => new OpenPr(o.Number, o.Title, o.HeadRef, o.HeadSha, o.Conflicting ? CiState.Conflict : CiState.Green, Name, "", Base: o.Base))]);
        }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(Others.TryGetValue(number, out var other) ? other : new PullRequest(number, "a story", true, Branch, sha, false));
        }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add(pr);
            return Task.CompletedTask;
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, context, state));
            return Task.CompletedTask;
        }
    }

    static PrNote Note(string body)
    {
        return new PrNote(DateTimeOffset.UtcNow, body, "bot");
    }

    // A reviewer that merges, a gate that judges, and a head green on the main it was gated on.
    (ReviewJob Job, Repo Repo, MemoryBoard Board, Workspace Workspace) Arrange(string origin, string sha, string gated)
    {
        var options = new HarnessOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app", Build = Build }],
            Seats = { ["vigia"] = new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "review" } },
            Workers =
            {
                ["review"] = new WorkerOptions { Type = "Review", Seat = "vigia" },
                ["verify-pr"] = new WorkerOptions { Type = "Verify" },
            },
        };
        var repo = new Repo(origin, sha);
        repo.Before.Add(Note(Markers.Gate(true, sha, gated)));
        var board = new MemoryBoard();
        board.Add(1, title: "a story", stage: Stages.InProgress, labels: [Labels.Review, Labels.Claimed]);
        var workspace = new Workspace(Path.Combine(_root, "ws"), repo.CloneUrl, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new ReviewJob(new WorkItem(WorkKind.Review, 1, 7, "rest", "rest", Worker: "review"), ctx, new JobHistory(Path.Combine(_root, "history")));
        return (job, repo, board, workspace);
    }

    // The clean verdict, read in the slot the reviewer read the head in.
    static async Task<Ending> Decide(ReviewJob job, Workspace workspace, string sha)
    {
        var dir = await workspace.Prepare(1, sha);
        var file = Path.Combine(dir, ".review.md");
        await File.WriteAllTextAsync(file, "VERDICT: clean\nAll good.");
        return await job.Decide(7, 1, sha, Branch, file, new AgentResult(0, false, null, false, null), new DevJobRunTests.Lines().CreateLogger("t"), CancellationToken.None);
    }

    // Two kits and an app over both, on main.
    async Task<string> Origin()
    {
        var dir = Path.Combine(_root, "origin");
        Write(dir, Solution, $"<Solution>{string.Concat(new[] { Kit, Other, App }.Select(p => $"<Project Path=\"{p}\" />"))}</Solution>");
        Write(dir, Kit, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write(dir, "src/Kit/Thing.cs", "class Thing {}");
        Write(dir, Other, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write(dir, "src/Other/Else.cs", "class Else {}");
        Write(dir, App, "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"..\\Kit\\Kit.csproj\" /><ProjectReference Include=\"..\\Other\\Other.csproj\" /></ItemGroup></Project>");
        Write(dir, "src/App/Page.cs", "class Page {}");
        Write(dir, "docs/guide.md", "# Guide");
        await Shell.Git(dir, "init", "-q", "-b", "main");
        await Commit(dir, "base");
        return dir;
    }

    // The story's branch with one file changed, and the origin back on main.
    static async Task<string> Work(string origin, string file)
    {
        await Shell.Git(origin, "checkout", "-q", "-b", Branch);
        Write(origin, file, "// the story's");
        await Commit(origin, "the story");
        var sha = await Head(origin);
        await Shell.Git(origin, "checkout", "-q", "main");
        return sha;
    }

    // Main moved by one file.
    static async Task<string> Move(string origin, string file)
    {
        Write(origin, file, "// main's");
        await Commit(origin, "main moves");
        return await Head(origin);
    }

    static async Task<string> Head(string dir)
    {
        return (await Shell.Git(dir, "rev-parse", "HEAD")).Trim();
    }

    static async Task Commit(string dir, string message)
    {
        await Shell.Git(dir, "add", ".");
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
    }

    static void Write(string dir, string path, string text)
    {
        var full = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }
}
