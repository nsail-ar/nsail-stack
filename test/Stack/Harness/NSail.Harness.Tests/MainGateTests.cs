// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// main's head is judged whenever it moves past what the gate last judged, before anything else; its
// red reopens a landed red-main story only at a head that holds the story's merge.
public class MainGateTests
{
    const string Red = "CI red on main: Foo";

    [Fact]
    public void AMovedMainIsGatedFirst()
    {
        var board = new Fixture().Story(1, "Ready", "p1").Build() with { MainSha = "bbb", MainGated = "aaa" };

        var plan = SampleWorkers.Plan(board, new PlannerOptions(Gate: true));

        Assert.Equal(WorkKind.Main, plan.Items[0].Kind);
        Assert.Equal("bbb", plan.Items[0].Sha);
    }

    [Fact]
    public void AJudgedHeadIsNotGatedAgain()
    {
        var board = new Fixture().Build() with { MainSha = "aaa", MainGated = "aaa" };

        Assert.DoesNotContain(SampleWorkers.Plan(board, new PlannerOptions(Gate: true)).Items, i => i.Kind == WorkKind.Main);
    }

    [Fact]
    public void AGateOfMainAlreadyRunningIsNotSentTwice()
    {
        var board = new Fixture().Build() with { MainSha = "bbb", MainGated = "aaa" };
        board = board with { Flight = board.Flight with { MainGating = true } };

        Assert.DoesNotContain(SampleWorkers.Plan(board, new PlannerOptions(Gate: true)).Items, i => i.Kind == WorkKind.Main);
    }

    // The harness files as "harness"; "fleet" is another harness of the fleet; `area:stack` routes a story
    // to a second repository.
    static MainGateJob Job(MemoryBoard board, DevJobRunTests.FileRepository repo, string head, DevJobRunTests.Lines? logs = null)
    {
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }, new RepositoryOptions { Name = "acme/stack", Label = "area:stack" }],
            MarkerAuthors = ["fleet"],
            RedLabels = [.. RedLabels],
        };
        var repos = new RepositorySet([(repo, options.Repositories[0]), (new DevJobRunTests.FileRepository(repo.CloneUrl), options.Repositories[1])]);
        var ctx = new JobContext(board, repos, new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], logs ?? new DevJobRunTests.Lines(), new BuildLeases(1));
        return new MainGateJob(new WorkItem(WorkKind.Main, null, null, "main", "main moved", Sha: head), ctx);
    }

    static async Task ReportRed(MemoryBoard board, MainHistory main, Merge? merge, string head)
    {
        var job = Job(board, new DevJobRunTests.FileRepository(main.Dir) { Landed = merge }, head);
        await job.ReportRed(head, main.Dir, null, "red", "Foo", new HashSet<string> { "Foo" }, "gate.log", CancellationToken.None);
    }

    static async Task<JobOutcome> Green(MemoryBoard board, MainHistory main, DevJobRunTests.FileRepository repo, string head, DevJobRunTests.Lines? logs = null)
    {
        return await Job(board, repo, head, logs).Green(head, main.Dir, CancellationToken.None);
    }

    static int Closings(MemoryBoard board, int story)
    {
        var said = new HarnessTexts().MainRedFixed.Split('{')[0];
        return board.Cards[story].Comments.Count(c => c.Body.Contains(said, StringComparison.Ordinal));
    }

    static ProviderException Refused()
    {
        return new ProviderException("GitHub 403: API rate limit exceeded", 403, 0, TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(Stages.Merged)]
    [InlineData(Stages.Released)]
    [InlineData(Stages.Qa)]
    public async Task ARedAtAHeadOlderThanTheFixOnlyComments(string stage)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: stage).Author = "harness";

        await ReportRed(board, main, main.Merge, main.Parent);

        var comment = Assert.Single(board.Cards[1].Comments);
        Assert.Contains($"does not hold this story's merge `{main.Fix[..8]}`", comment.Body, StringComparison.Ordinal);
        Assert.Equal(stage, board.Cards[1].Stage);
    }

    [Fact]
    public async Task ARedAtAHeadThatHoldsTheFixReopensTheStory()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";

        await ReportRed(board, main, main.Merge, main.Fix);

        var comment = Assert.Single(board.Cards[1].Comments);
        Assert.DoesNotContain("does not hold", comment.Body, StringComparison.Ordinal);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
    }

    [Fact]
    public async Task ARedOnAStoryWithNoMergeReopensIt()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Qa).Author = "harness";

        await ReportRed(board, main, null, main.Parent);

        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
    }

    [Fact]
    public async Task ARedWithNoOpenStoryFilesOneInReady()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();

        await ReportRed(board, main, null, main.Fix);

        var (n, card) = Assert.Single(board.Cards);
        Assert.StartsWith(Red, card.Title);
        Assert.Equal(Stages.Ready, card.Stage);
        Assert.Equal(RedLabels, card.Labels);

        await ReportRed(board, main, null, main.Fix);

        Assert.Single(board.Cards);
        Assert.Single(board.Cards[n].Comments);
    }

    // The marks as given, newest commit first as the repository returns them; every status written is kept.
    sealed class Marked(string remote, params StatusMark[] marks) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public List<(string Sha, string State)> Written { get; } = [];

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Assert.Equal(Markers.GateContext, context);
            Written.Add((sha, state));
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<StatusMark>>(marks);
        }
    }

    static StatusMark Mark(string sha, bool ok, bool pending = false, string context = Markers.GateContext)
    {
        return new StatusMark(sha, context, ok, DateTimeOffset.UtcNow, pending);
    }

    static Task<JobOutcome> RedAt(MemoryBoard board, MainHistory main, string head, Marked repo, bool timedOut = false)
    {
        return Job(board, repo, head).Red(head, main.Dir, null, new ShellResult(1, "Foo", timedOut), "gate.log", CancellationToken.None);
    }

    // The head's own mark while its gate runs: its verdict is written once the red is told.
    static StatusMark Running(string sha)
    {
        return Mark(sha, ok: false, pending: true);
    }

    [Fact]
    public async Task ARedAtAHeadMainLeftBehindFilesNothingOnceALaterHeadIsGreen()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: StackLookAlike, stage: Stages.Ready, labels: ["area:stack"]).Author = "someone";
        var repo = new Marked(main.Dir, Mark(main.Fix, ok: true), Running(main.Parent));

        var outcome = await RedAt(board, main, main.Parent, repo);

        // An idle ending backs off every gate of main on this machine, the newer head's with it.
        Assert.False(outcome.Quiet);
        Assert.False(outcome.Failed);
        Assert.Null(outcome.Event);
        Assert.Contains("green at a later head", outcome.Summary, StringComparison.Ordinal);
        Assert.Single(board.Cards);
        Assert.Empty(board.Cards[1].Comments);
        Assert.Equal([(main.Parent, "failure")], repo.Written);
    }

    [Fact]
    public async Task ARedAtAHeadMainLeftBehindSaysNothingOnTheOpenRedStoryOnceALaterHeadIsGreen()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Ready).Author = "harness";

        var outcome = await RedAt(board, main, main.Parent, new Marked(main.Dir, Mark(main.Fix, ok: true), Running(main.Parent)));

        Assert.False(outcome.Quiet);
        Assert.Empty(board.Cards[1].Comments);
    }

    // Marks that name no green gate at a commit newer than the red head.
    public static TheoryData<string> NoGreenSince => ["the head is the newest", "a later head still judged", "a later head red", "another context green later", "an older head green", "the head not among the marks"];

    [Theory]
    [MemberData(nameof(NoGreenSince))]
    public async Task ARedWithNoLaterGreenHeadIsFiledAndItsHeadMarkedRed(string marks)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        var head = marks == "an older head green" ? main.Fix : main.Parent;
        StatusMark[] given = marks switch
        {
            "the head is the newest" => [Running(head)],
            "a later head still judged" => [Running(main.Fix), Running(head)],
            "a later head red" => [Mark(main.Fix, ok: false), Running(head)],
            "another context green later" => [Mark(main.Fix, ok: true, context: "harness/suite/shop"), Running(head)],
            "an older head green" => [Running(head), Mark(main.Parent, ok: true)],
            _ => [Mark(main.Fix, ok: true)],
        };
        var repo = new Marked(main.Dir, given);

        var outcome = await RedAt(board, main, head, repo);

        Assert.True(outcome.Failed);
        Assert.False(outcome.Idle);
        var (_, card) = Assert.Single(board.Cards);
        Assert.StartsWith(Red, card.Title);
        Assert.Equal(Stages.Ready, card.Stage);
        Assert.Equal([(head, "failure")], repo.Written);
    }

    // A gate out of its time may be the machine's own slowness: its red is told on the board, and the head
    // keeps its pending mark, which lapses to a second gate.
    [Fact]
    public async Task ARedByTheClockIsFiledAndItsHeadLeftUnmarked()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        var repo = new Marked(main.Dir, Running(main.Fix));

        var outcome = await RedAt(board, main, main.Fix, repo, timedOut: true);

        Assert.True(outcome.Failed);
        Assert.Equal($"main timed out at {main.Fix[..8]}", outcome.Summary);
        var (_, card) = Assert.Single(board.Cards);
        Assert.StartsWith(Red, card.Title);
        Assert.Contains("timed out", card.Body, StringComparison.Ordinal);
        Assert.Empty(repo.Written);
    }

    [Fact]
    public async Task ARunOutOfTimeEndsOutOfTimeAndOneWithAFailedTestAsTheStorys()
    {
        using var main = await MainHistory.Create();
        var late = await RedAt(new MemoryBoard(), main, main.Fix, new Marked(main.Dir, Running(main.Fix)), timedOut: true);
        var passed = await RedAt(new MemoryBoard(), main, main.Parent, new Marked(main.Dir, Mark(main.Fix, ok: true), Running(main.Parent)), timedOut: true);
        var red = await Job(new MemoryBoard(), new Marked(main.Dir, Running(main.Fix)), main.Fix)
            .Red(main.Fix, main.Dir, null, new ShellResult(1, "  Failed NSail.A.T.One [3 ms]\n", TimedOut: true), "gate.log", CancellationToken.None);

        Assert.Same(JobEnding.MainOutOfTime, JobEnding.Of(late, WorkKind.Main));
        Assert.Equal("failed", JobEnding.MainOutOfTime.ResultOf(late));
        Assert.Same(JobEnding.MainOutOfTime, JobEnding.Of(passed, WorkKind.Main));
        Assert.Equal("ok", JobEnding.MainOutOfTime.ResultOf(passed));
        Assert.Same(JobEnding.Failed, JobEnding.Of(red, WorkKind.Main));
    }

    // The red mark holds the head for every harness: a red no story tells is not marked, and its head's
    // pending lapses to another harness's gate.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARedWhoseReportBreaksLeavesItsHeadUnmarked(bool open)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        if (open) board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";
        board.NextSetStageThrows = Refused();
        var repo = new Marked(main.Dir, Running(main.Fix));

        await Assert.ThrowsAsync<ProviderException>(() => RedAt(board, main, main.Fix, repo));

        Assert.Empty(repo.Written);
    }

    static readonly HashSet<string> RedLabels = ["red", "p1"];

    const string StackLookAlike = "CI red on main (nsail-stack): NSail.Messaging.Tests red";

    // A story named like main's red that the gate did not file for this repository's main.
    public static TheoryData<string, string, string?> LookAlikes => new()
    {
        { StackLookAlike, "someone", "area:stack" },
        { Red, "someone", null },
        { Red, "fleet", "area:stack" },
        { Red, "", null },
    };

    [Theory]
    [MemberData(nameof(LookAlikes))]
    public async Task AnOlderLookAlikeIsPassedOverForTheGatesOwnRedStory(string title, string author, string? area)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: title, stage: Stages.Ready, labels: area is null ? [] : [area]).Author = author;
        board.Add(2, title: Red, stage: Stages.Ready).Author = "fleet";

        await ReportRed(board, main, null, main.Fix);

        Assert.Empty(board.Cards[1].Comments);
        Assert.Single(board.Cards[2].Comments);
        Assert.Equal(2, board.Cards.Count);
    }

    [Theory]
    [MemberData(nameof(LookAlikes))]
    public async Task ARedWithOnlyALookAlikeOpenFilesItsOwnStory(string title, string author, string? area)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: title, stage: Stages.Merged, labels: area is null ? [] : [area]).Author = author;

        await ReportRed(board, main, main.Merge, main.Fix);

        Assert.Empty(board.Cards[1].Comments);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        var (_, filed) = Assert.Single(board.Cards, c => c.Key != 1);
        Assert.Equal(Red, filed.Title);
        Assert.Equal(Stages.Ready, filed.Stage);
    }

    [Fact]
    public async Task ARedAtAHeadThatHoldsALookAlikesMergeReportsOnlyOnTheRealStory()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: StackLookAlike, stage: Stages.Merged, labels: ["area:stack"]).Author = "someone";
        board.Add(2, title: Red, stage: Stages.InProgress).Author = "harness";

        await ReportRed(board, main, main.Merge, main.Fix);

        Assert.Empty(board.Cards[1].Comments);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Single(board.Cards[2].Comments);
        Assert.Equal(2, board.Cards.Count);
    }

    [Fact]
    public async Task AGreenHeadThatHoldsALookAlikesMergeLeavesItOpenAndClosesTheRealStory()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: StackLookAlike, stage: Stages.Merged, labels: ["area:stack"]).Author = "someone";
        board.Add(2, title: Red, stage: Stages.Merged).Author = "harness";

        var outcome = await Green(board, main, new DevJobRunTests.FileRepository(main.Dir) { Landed = main.Merge }, main.Fix);

        Assert.False(outcome.Failed);
        Assert.Null(board.Cards[1].ClosedAt);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Empty(board.Cards[1].Comments);
        Assert.NotNull(board.Cards[2].ClosedAt);
        Assert.Equal(Stages.Closed, board.Cards[2].Stage);
        Assert.Equal(1, Closings(board, 2));
    }

    [Fact]
    public async Task AGreenHeadThatHoldsTheFixClosesTheStoryOnce()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";

        var outcome = await Green(board, main, new DevJobRunTests.FileRepository(main.Dir) { Landed = main.Merge }, main.Fix);

        Assert.False(outcome.Failed);
        Assert.Equal(Stages.Closed, board.Cards[1].Stage);
        Assert.NotNull(board.Cards[1].ClosedAt);
        Assert.Equal(1, Closings(board, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClosePartwayRefusedIsFinishedByTheNextGreenGateWithoutASecondComment(bool stageWrite)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";
        if (stageWrite) board.NextSetStageThrows = Refused();
        else board.NextCloseThrows = Refused();
        var repo = new DevJobRunTests.FileRepository(main.Dir) { Landed = main.Merge };
        var logs = new DevJobRunTests.Lines();

        var first = await Green(board, main, repo, main.Fix, logs);

        Assert.True(first.Failed);
        Assert.Contains("could not close #1", first.Summary, StringComparison.Ordinal);
        Assert.Contains(logs.Written, l => l.Level == LogLevel.Error && l.Text.Contains("red main fixed but not closed", StringComparison.Ordinal));
        Assert.Null(board.Cards[1].ClosedAt);

        var second = await Green(board, main, repo, main.Fix);

        Assert.False(second.Failed);
        Assert.Equal(Stages.Closed, board.Cards[1].Stage);
        Assert.NotNull(board.Cards[1].ClosedAt);
        Assert.Equal(1, Closings(board, 1));
    }

    [Fact]
    public async Task ANewFixAfterAPartialCloseIsSaidAgain()
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";
        board.NextCloseThrows = Refused();
        var repo = new DevJobRunTests.FileRepository(main.Dir) { Landed = main.Merge };
        await Green(board, main, repo, main.Fix);

        repo.Landed = new Merge(main.Fix, DateTimeOffset.UtcNow.AddMinutes(1));
        await Green(board, main, repo, main.Fix);

        Assert.Equal(2, Closings(board, 1));
        Assert.NotNull(board.Cards[1].ClosedAt);
    }

    public static TheoryData<string> Unfixed => ["open PR", "no merge", "head without the merge"];

    [Theory]
    [MemberData(nameof(Unfixed))]
    public async Task ARedStoryWithoutTheFixOnTheGreenHeadStaysOpenAndUntouched(string why)
    {
        using var main = await MainHistory.Create();
        var board = new MemoryBoard();
        board.Add(1, title: Red, stage: Stages.Merged).Author = "harness";
        var repo = new DevJobRunTests.FileRepository(main.Dir) { Landed = why == "no merge" ? null : main.Merge };
        if (why == "open PR") repo.Open.Add(new PrRef(7, "nsail#1: fix", "story/nsail-1", null, "acme/app"));

        var outcome = await Green(board, main, repo, why == "head without the merge" ? main.Parent : main.Fix);

        Assert.False(outcome.Failed);
        Assert.Null(board.Cards[1].ClosedAt);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Empty(board.Cards[1].Comments);
    }
}
