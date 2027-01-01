// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// What the reviewer's verdict file does to the PR, the story and the board.
public class ReviewDecideTests : IDisposable
{
    const string Sha = "abc1234";
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-decide-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    sealed class Repo(string remote) : DevJobRunTests.FileRepository(remote)
    {
        public List<PrNote> Before { get; } = [];

        public List<int> Merges { get; } = [];

        public List<(string Sha, string Context, string State)> Statuses { get; } = [];

        public string? HeadSha { get; set; }

        public string Base { get; set; } = "";

        public string Head { get; set; } = "story/app-1";

        // What the code host's CI says of the head.
        public CiState State { get; set; } = CiState.Pending;

        public override Task<CiState> Ci(string branch, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(State);
        }

        public override Task<string> Login(CancellationToken ct = default)
        {
            return Task.FromResult("bot");
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Before, .. Said.Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "bot"))]);
        }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "a story", true, Head, HeadSha ?? Sha, false, Base: Base));
        }

        public ProviderException? Refusal { get; set; }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add(pr);
            return Refusal is { } refusal ? Task.FromException(refusal) : Task.CompletedTask;
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, context, state));
            return Task.CompletedTask;
        }
    }

    (ReviewJob Job, Repo Repo, MemoryBoard Board) Arrange(string title = "a story", WorkerOptions? worker = null, bool gate = false, IAgent? seat = null, AgentOptions? reviewer = null)
    {
        Directory.CreateDirectory(_root);
        var options = new HarnessOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Seats = { ["vigia"] = reviewer ?? new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "review" } },
            Workers =
            {
                ["review"] = worker ?? new WorkerOptions { Type = "Review", Seat = "vigia" },
                ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Enabled = false },
            },
        };
        if (gate) options.Workers["verify-pr"] = new WorkerOptions { Type = "Verify" };
        var repo = new Repo(Path.Combine(_root, "remote.git"));
        var board = new MemoryBoard();
        board.Add(1, title: title, stage: Stages.InProgress, labels: [Labels.Review, Labels.Claimed]);
        var workspace = new Workspace(Path.Combine(_root, "ws"), repo.CloneUrl, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            seat ?? new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new ReviewJob(new WorkItem(WorkKind.Review, 1, 7, "rest", "rest", Worker: "review"), ctx, new JobHistory(Path.Combine(_root, "history")));
        return (job, repo, board);
    }

    async Task<Ending> Decide(ReviewJob job, string? verdict, AgentResult? result = null)
    {
        var file = Path.Combine(_root, ".review.md");
        if (verdict is not null) await File.WriteAllTextAsync(file, verdict);
        return await job.Decide(7, 1, Sha, "story/app-1", file, result ?? new AgentResult(0, false, null, false, null), new DevJobRunTests.Lines().CreateLogger("t"), CancellationToken.None);
    }

    [Fact]
    public async Task NoVerdictFileStallsTheStoryAndMergesNothing()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, null);

        Assert.True(ending.Failed);
        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Review, board.Cards[1].Labels);
        Assert.Equal(Stages.Analyze, board.Cards[1].Stage);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("died without a verdict"));
    }

    // The selected run's red may stall the story while it is read: the read's approval lifts no such stall,
    // from a reviewer that merges or one that does not.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ACleanReadWhoseGateWentRedLiftsNoStallThatRedPutOn(bool stalled, bool merge)
    {
        var (job, repo, board) = Arrange(worker: new WorkerOptions { Type = "Review", Seat = "vigia", Merge = merge }, gate: true);
        await repo.Comment(7, $"{Markers.Gate(true, Sha, "c1c1c1c1")}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        await repo.Comment(7, $"{Markers.GateLapsed(Sha, "c1c1c1c1")}\n{Markers.Gate(false, Sha)}");
        if (stalled) await board.AddLabels(1, Labels.Stalled);

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal(stalled ? null : "Approved", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.Equal(stalled, board.Cards[1].Labels.Contains(Labels.Stalled));
    }

    [Fact]
    public async Task AQuotaRefusalWithoutAVerdictFreesTheStoryWithoutStallingIt()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, null, new AgentResult(1, false, null, true, null));

        Assert.False(ending.Failed);
        Assert.Empty(repo.Merges);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Review, board.Cards[1].Labels);
    }

    // The agent's API did not answer (a time-out, no status) or failed (a 5xx): no verdict, and not the PR's.
    [Theory]
    [InlineData(null, "did not answer")]
    [InlineData(529, "answered 529")]
    public async Task NoVerdictBecauseTheAgentsApiDidNotAnswerEndsOnTheProviderAndStallsNothing(int? status, string said)
    {
        var (job, repo, board) = Arrange();

        var e = await Assert.ThrowsAsync<AgentApiException>(() => Decide(job, null, new AgentResult(1, false, null, false, "API Error", new AgentApiFailure(status))));

        Assert.NotNull(HarnessLoop.ProviderWait(e));
        Assert.StartsWith($"provider failed — the agent's API {said}", HarnessLoop.ProviderOutcome(e));
        Assert.Empty(repo.Merges);
        Assert.Empty(repo.Said);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal(Stages.InProgress, board.Cards[1].Stage);
        var thread = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("The review of PR #7 ended on the provider", thread);
        Assert.Contains($"the agent's API {said}", thread);
        Assert.DoesNotContain("died without a verdict", thread);
    }

    // Three tries into one outage, however each reads: the story hears it once.
    [Fact]
    public async Task ThreeReviewsIntoOneOutageLeaveOneComment()
    {
        var (job, _, board) = Arrange();
        board.Actor = "bot";

        foreach (int? status in new int?[] { 529, null, 529 })
        {
            await Assert.ThrowsAsync<AgentApiException>(() => Decide(job, null, new AgentResult(1, false, null, false, "API Error", new AgentApiFailure(status))));
        }

        Assert.Contains("the agent's API answered 529", Assert.Single(board.Cards[1].Comments).Body);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AReadThatUsedAllItsTurnsSaysSo()
    {
        var (job, _, board) = Arrange();

        var ending = await Decide(job, null, new AgentResult(1, false, null, false, null) { TurnsSpent = true });

        Assert.Equal("no verdict — stalled", ending.Summary);
        Assert.StartsWith("The seat used all its turns. The review of PR #7 died without a verdict", Assert.Single(board.Cards[1].Comments).Body);
    }

    // The gate's second run out of time in a row holds the story while it is read, and leaves no red: the read's
    // approval lifts no such hold either.
    [Fact]
    public async Task ACleanReadWhoseGateRanOutOfTimeTwiceLiftsNoHold()
    {
        var (job, repo, board) = Arrange(gate: true);
        board.Actor = "bot";
        await repo.Comment(7, $"{Markers.Gate(true, Sha, "c1c1c1c1")}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        await repo.Comment(7, $"{Markers.GateLapsed(Sha, "c1c1c1c1")}\n{Markers.GateLate(Sha)}");
        await board.HoldForHand(1, "For a hand.", CancellationToken.None);

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.NotEqual("Approved", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.True(await board.HeldForHand(1, new Markers("harness:review"), "bot"));
    }

    // The reviewer's process ended with no result line (killed, crashed): a read with no verdict, stalled as any other.
    [Fact]
    public async Task NoVerdictBecauseTheReviewersProcessLeftNoResultStallsTheStory()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, null, new AgentResult(137, false, null, false, null, new AgentApiFailure(null, 137)));

        Assert.True(ending.Failed);
        Assert.Equal("no verdict — stalled", ending.Summary);
        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal(Stages.Analyze, board.Cards[1].Stage);
        var thread = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("died without a verdict", thread);
        Assert.DoesNotContain("ended on the provider", thread);
    }

    [Fact]
    public async Task AReadItsClockEndedIsOutOfTimeAndStallsTheStory()
    {
        var (job, _, board) = Arrange();

        var ending = await Decide(job, null, new AgentResult(-1, true, null, false, null));

        Assert.Same(JobEnding.ReviewOutOfTime, JobEnding.Of(ending.Outcome(null), WorkKind.Review));
        Assert.Equal(EndingHold.Stalled, JobEnding.ReviewOutOfTime.Holds);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task CleanMergesTheReadHeadAndEndsClean()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal("Clean", ending.Event);
        Assert.Equal([7], repo.Merges);
        Assert.Single(repo.Said);
        Assert.Contains($"harness:review:clean:{Sha}", repo.Said[0].Body);
        Assert.DoesNotContain("VERDICT", repo.Said[0].Body);
        Assert.DoesNotContain(Labels.Review, board.Cards[1].Labels);
    }

    [Fact]
    public async Task ACleanStorysPrRefusedBecauseMainMovedIsSentOnce()
    {
        var (job, repo, board) = Arrange();
        repo.Refusal = new ProviderException("405 PUT /merge: Base branch was modified.", 405) { BaseMoved = true };

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal([7], repo.Merges);
        Assert.True(ending.Failed);
        Assert.Equal("clean, merge refused — back to Ready", ending.Summary);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
    }

    // Merged into a line's branch, the fix is owed to main: the story is not Merged yet.
    [Theory]
    [InlineData("release/shop/1.4", false, "Carry")]
    [InlineData("release/shop/1.4", true, "Clean")]
    [InlineData("release/shop/20261222", false, "Clean")]
    public async Task CleanOnAPrIntoALinesBranchEndsInCarryUnlessTheStoryWearsNoCarry(string onto, bool noCarry, string ends)
    {
        var (job, repo, board) = Arrange();
        repo.Base = onto;
        if (noCarry) board.Cards[1].Labels.Add(Labels.NoCarry);

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal(ends, ending.Event);
        Assert.Equal([7], repo.Merges);
        Assert.Equal(ends == "Carry", board.Cards[1].Comments.Any(c => c.Body.Contains("Merged into `release/shop/1.4`: PR #7", StringComparison.Ordinal) && c.Body.Contains("owed to `main`", StringComparison.Ordinal)));
        Assert.Equal(noCarry, board.Cards[1].Comments.Any(c => c.Body.EndsWith(Markers.Carried([7]), StringComparison.Ordinal)));
    }

    [Fact]
    public void ACarrySendsTheStoryBackToReadyAndReleasesItsClaim()
    {
        var actions = Workers.WorkerTypes.All["Review"].Defaults["Carry"];

        Assert.Contains(actions, a => a.MoveTo == Stages.Ready);
        Assert.Contains(actions, a => a.RemoveLabel == Labels.Claimed);
    }

    [Fact]
    public async Task CleanOnAHeadThatMovedDuringTheReadMergesNothing()
    {
        var (job, repo, _) = Arrange();
        repo.HeadSha = "def5678";

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Null(ending.Event);
        Assert.Empty(repo.Merges);
    }

    [Fact]
    public async Task FindingsSendTheStoryToAnotherRound()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, "VERDICT: findings\n1. a bug");

        Assert.Equal("Findings", ending.Event);
        Assert.False(ending.Failed);
        Assert.Empty(repo.Merges);
        Assert.DoesNotContain(Labels.Review, board.Cards[1].Labels);
    }

    [Fact]
    public async Task FindingsOnTheFourthReadStallTheStory()
    {
        var (job, repo, board) = Arrange();
        foreach (var sha in new[] { "a1", "b2", "c3" }) repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"x\n\n<!-- harness:review:findings:{sha} -->", "bot"));

        var ending = await Decide(job, "VERDICT: findings\n1. still a bug");

        Assert.True(ending.Failed);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal(Stages.Analyze, board.Cards[1].Stage);
    }

    // A story the analysis sent back after its fourth read gets no rounds anew: its next findings stall it
    // again. One a hand sent back does.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FindingsAfterAFourthReadStallAgainUnlessAHandLiftedTheHold(bool own)
    {
        var (job, repo, board) = Arrange();
        board.Actor = "bot";
        foreach (var sha in new[] { "a1", "b2", "c3", "d4" }) repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"x\n\n<!-- harness:review:findings:{sha} -->", "bot"));
        await board.Lift(1, Labels.Stalled, DateTimeOffset.UtcNow.AddMinutes(-30), own ? "bot" : "ana", own);

        var ending = await Decide(job, "VERDICT: findings\n1. still a bug");

        Assert.Equal(own, ending.Failed);
        Assert.Equal(own, board.Cards[1].Labels.Contains(Labels.Stalled));
    }

    // A builder's words answering findings at an unchanged head send it back for a read, and that read
    // counts: words-only rounds that keep drawing findings stall at the same cap.
    [Fact]
    public async Task FindingsOnTheFourthReadOfOneHeadAnsweredInWordsStallTheStory()
    {
        var (job, repo, board) = Arrange();
        for (var i = 0; i < 3; i++)
        {
            repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"x\n\n<!-- harness:review:findings:{Sha} -->", "bot"));
            repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"The EXPLAIN.\n\n— Gru\n<!-- harness:review:answered:{Sha} -->", "bot"));
        }

        var ending = await Decide(job, "VERDICT: findings\n1. still no EXPLAIN");

        Assert.True(ending.Failed);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("Fourth read with findings"));
    }

    // A head read twice with findings and never answered (two harnesses' reads) is one round.
    [Fact]
    public async Task TwoReadsOfOneHeadWithNoAnswerBetweenAreOneRound()
    {
        var (job, repo, board) = Arrange();
        foreach (var sha in new[] { "a1", "a1", "b2", Sha }) repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"x\n\n<!-- harness:review:findings:{sha} -->", "bot"));

        var ending = await Decide(job, "VERDICT: findings\n1. still a bug");

        Assert.Equal("Findings", ending.Event);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task ARulingSendsTheStoryBackToAnalyzeWithTheWordsOnIt()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, "VERDICT: ruling\nThe criteria contradict.");

        Assert.Equal("Ruling", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("The criteria contradict."));
    }

    [Fact]
    public async Task AReleaseRedsCrackGoesBackToItsBuilderAndWaitsForNoHand()
    {
        var (job, _, board) = Arrange("Regression red on main (Acme)");

        var ending = await Decide(job, "VERDICT: ruling\nThe fix belongs in the Stack.");

        Assert.Equal("Findings", ending.Event);
        Assert.DoesNotContain(Labels.Ruling, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("waits for no hand") && c.Body.Contains("The fix belongs in the Stack."));
    }

    [Fact]
    public async Task AnUnknownFirstLineIsNoVerdict()
    {
        var (job, repo, board) = Arrange();

        var ending = await Decide(job, "looks fine to me");

        Assert.True(ending.Failed);
        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
    }

    const string ShopRed = "Regression red on main (Shop)";

    // A red release gives its own work the first turn and holds no merge: a clean read lands
    // whatever stands red.
    [Theory]
    [InlineData("In-Progress", "a story")]
    [InlineData("In-Progress", ShopRed)]
    [InlineData("Released", "a story")]
    public async Task ACleanReadLandsWhateverReleaseIsRed(string stage, string title)
    {
        var (job, repo, board) = Arrange(title);
        board.Add(9, title: ShopRed, stage: stage);

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal("Clean", ending.Event);
        Assert.Equal([7], repo.Merges);
    }

    [Fact]
    public async Task AFixLandedOnTheDefaultBranchOpensNothing()
    {
        var (job, repo, _) = Arrange(ShopRed);

        await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Empty(repo.Opened);
    }

    // The head as a lapsed green left it: gated green, read clean, approved.
    static void Approve(Repo repo)
    {
        repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), $"<!-- harness:gate:green:{Sha} -->", "bot"));
        repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddMinutes(-30), $"All good.\n\n<!-- harness:review:approved:{Sha} -->", "bot"));
    }

    [Fact]
    public async Task AnApprovedHeadLandsWithNoSecondRead()
    {
        var (job, repo, board) = Arrange(gate: true);
        Approve(repo);

        var outcome = await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        Assert.Equal("Clean", outcome.Event);
        Assert.Equal([7], repo.Merges);
        Assert.Empty(repo.Said);
        Assert.Contains("Merged: PR #7", Assert.Single(board.Cards[1].Comments).Body);
    }

    [Fact]
    public async Task CleanFromAWorkerThatDoesNotMergeMarksTheHeadAndLeavesTheMergeToAHand()
    {
        var (job, repo, board) = Arrange(worker: new WorkerOptions { Type = "Review", Seat = "vigia", Merge = false });

        var ending = await Decide(job, "VERDICT: clean\nAll good.");

        Assert.Equal("Approved", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.Equal([(Sha, Markers.ReviewContext, "success")], repo.Statuses);
        Assert.Contains($"harness:review:approved:{Sha}", repo.Said[0].Body);
        Assert.Equal(Stages.InProgress, board.Cards[1].Stage);
    }

    [Fact]
    public async Task AStallMovesTheStoryOnlyWhereTheWorkersStalledEventSays()
    {
        var worker = new WorkerOptions { Type = "Review", Seat = "vigia" };
        worker.On["Stalled"] = [];
        var (job, _, board) = Arrange(worker: worker);

        await Decide(job, null);

        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal(Stages.InProgress, board.Cards[1].Stage);
    }

    // A reviewer that keeps the prompt it was given, reads its checkout as it is told to, and reports findings.
    sealed class Reader(Func<AgentRun, Task<string>>? reads = null) : IAgent
    {
        public string Prompt { get; private set; } = "";

        public string Read { get; private set; } = "";

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            Prompt = run.Prompt;
            if (reads is not null) Read = await reads(run);
            await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".review.md"), "VERDICT: findings\nOne.", ct);
            return new AgentResult(0, false, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    const string Release = "release/shop/1.4";

    // The remote: main, a release branch holding a commit main does not, and the story's branch one commit
    // past the release's. The story's head.
    async Task<string> Remote(Repo repo)
    {
        var origin = repo.CloneUrl;
        Directory.CreateDirectory(origin);
        await Shell.Git(origin, "init", "-q", "-b", "main");
        await Commit(origin, "base.txt");
        await Shell.Git(origin, "checkout", "-q", "-b", Release);
        await Commit(origin, "cut.txt");
        await Shell.Git(origin, "checkout", "-q", "-b", "story/app-1");
        await Commit(origin, "fix.txt");
        var sha = (await Shell.Git(origin, "rev-parse", "HEAD")).Trim();
        await Shell.Git(origin, "checkout", "-q", "main");
        repo.HeadSha = sha;
        repo.State = CiState.Green;
        return sha;
    }

    static async Task Commit(string dir, string file)
    {
        await File.WriteAllTextAsync(Path.Combine(dir, file), file);
        await Shell.Git(dir, "add", file);
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", file);
    }

    // What the PR changes, read the way the prompt's last word says: from where the head left that ref.
    static async Task<string> Changed(AgentRun run)
    {
        var from = (await Shell.Git(run.WorkDir, "merge-base", run.Prompt.Split(' ')[^1], "HEAD")).Trim();
        return (await Shell.Git(run.WorkDir, "diff", "--name-only", from, "HEAD")).Trim();
    }

    // A release red's fix merges into the release's branch: read from main, the release's own commits
    // would pass for the PR's.
    [Fact]
    public async Task TheReviewerIsToldTheBranchThePrMergesIntoAndItsCheckoutHoldsIt()
    {
        var seat = new Reader(Changed);
        var (job, repo, _) = Arrange(seat: seat, reviewer: new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "PR #__PR__ against origin/__BASE__" });
        await Remote(repo);
        repo.Base = Release;

        await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        Assert.Equal($"PR #7 against origin/{Release}", seat.Prompt);
        Assert.Equal("fix.txt", seat.Read);
    }

    // A carry is read against the merge it carries, which its line holds: the reviewer is told which.
    [Theory]
    [InlineData("story/app-1-carry", true)]
    [InlineData("story/app-1", false)]
    public async Task TheReviewerOfACarryIsToldTheLineMergeItCarries(string head, bool carry)
    {
        var seat = new Reader();
        var (job, repo, _) = Arrange(seat: seat, reviewer: new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "PR #__PR__ __AGAINST__." });
        await Remote(repo);
        await Shell.Git(repo.CloneUrl, "branch", "-f", head, "story/app-1");
        repo.Head = head;
        repo.Merged.Add(new PrRef(5, "a story", "story/app-1", DateTimeOffset.UtcNow.AddHours(-1), "acme/app", "1234567", Release));

        await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        Assert.Equal(carry
            ? $"PR #7 against its story, app#1 (`.voyage/story.md`), as the carry of what merged into `{Release}` as `1234567` (PR #5): the same change, on `origin/main`."
            : "PR #7 against its story, app#1 (`.voyage/story.md`).", seat.Prompt);
    }

    [Fact]
    public async Task APrThatNamesNoBaseIsReadAgainstTheDefaultBranch()
    {
        var seat = new Reader(Changed);
        var (job, repo, _) = Arrange(seat: seat, reviewer: new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "PR #__PR__ against origin/__BASE__" });
        await Remote(repo);

        await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        Assert.Equal("PR #7 against origin/main", seat.Prompt);
        Assert.Equal("cut.txt\nfix.txt", seat.Read);
    }

    // The prompt a reviewer gets on a PR already read with findings at each of its head's last commits before it.
    async Task<(string Prompt, string Last)> PromptAfter(int reads, string prompt, string narrow = "Narrow: read __READS__, since __LAST__.\n", string onto = "")
    {
        var seat = new Reader();
        var (job, repo, _) = Arrange(seat: seat, reviewer: new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = prompt, NarrowPrompt = narrow });
        await Remote(repo);
        repo.Base = onto;
        var last = "";
        for (var back = reads; back > 0; back--)
        {
            last = (await Shell.Git(repo.CloneUrl, "rev-parse", $"story/app-1~{back}")).Trim();
            repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-back), $"One.\n\n<!-- harness:review:findings:{last} -->", "bot"));
        }

        await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        return (seat.Prompt, last);
    }

    // The scope a narrow read carries comes before what the prompt says of the report.
    [Fact]
    public async Task ANarrowReadsWordsGoWhereThePromptPlacesThem()
    {
        var (prompt, last) = await PromptAfter(2, "Review.\n\n__NARROW__\n\nReport.");

        Assert.Equal($"Review.\n\nNarrow: read 2, since {last}.\n\nReport.", prompt);
    }

    [Fact]
    public async Task APromptThatPlacesNoNarrowWordsGetsThemLast()
    {
        var (prompt, last) = await PromptAfter(2, "Review.\n\nReport.");

        Assert.Equal($"Review.\n\nReport.\n\nNarrow: read 2, since {last}.\n", prompt);
    }

    [Fact]
    public async Task AReadThatIsNotNarrowLeavesThePlaceOfTheNarrowWordsEmpty()
    {
        var (prompt, _) = await PromptAfter(1, "Review.\n\n__NARROW__\n\nReport.");

        Assert.Equal("Review.\n\n\n\nReport.", prompt);
    }

    [Theory]
    [InlineData("Review.\n\n__NARROW__\n\nReport.")]
    [InlineData("Review.\n\nReport.")]
    public async Task ANarrowReadsWordsNameTheBranchThePrMergesIntoWhereverTheyLand(string prompt)
    {
        var (said, _) = await PromptAfter(2, prompt, narrow: "Narrow: what origin/__BASE__ brought is context.", onto: Release);

        Assert.Contains($"Narrow: what origin/{Release} brought is context.", said);
    }
}
