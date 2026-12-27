// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A red release is fixed on its release branch, and the branch goes back to the default one by a PR
// the gate judges like a pin's: green lands with no read; red or a conflict is closed and becomes a
// story that carries the fix by hand.
public class MergeBackTests
{
    const int Pr = 5100;
    const string Sha = "7b7b7b7b7b7b7b7b";
    const string Branch = "release/shop/20261203";
    const string ShopRed = "Regression red on main (Shop)";

    sealed class BackRepo(bool conflicting = false, bool deletesHeads = false) : DevJobRunTests.FileRepository("unused")
    {
        public List<(int Pr, string Sha)> Merges { get; } = [];

        public override Task<bool> DeletesMergedHeads(CancellationToken ct = default)
        {
            return Task.FromResult(deletesHeads);
        }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, $"Merge back {Branch}", true, Branch, Sha, conflicting, "The fixes made for nsail#7, back.\n\n— harness", Base: "main"));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public ProviderException? Refusal { get; init; }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add((pr, sha));
            return Refusal is { } refusal ? Task.FromException(refusal) : Task.CompletedTask;
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    static JobContext Context(BackRepo repo, MemoryBoard board)
    {
        var options = new HarnessOptions
        {
            Machine = "box-a",
            Board = { Key = "nsail" },
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        return new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(), new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
        {
            Pressure = new FixedPressure(null),
        };
    }

    // The job a pass plans for the merge-back: no story, the PR alone. Its machine has no workspace, so
    // a job that would build throws.
    static Task<JobOutcome> Gate(BackRepo repo, MemoryBoard board)
    {
        var job = new GateJob(new WorkItem(WorkKind.Gate, null, Pr, "gate", $"merge-back of {Branch}, no gate at this head", Worker: "verify-pr"), Context(repo, board));
        return job.Run(1, Path.GetTempFileName(), CancellationToken.None);
    }

    static BackRepo Judged(bool green, bool deletesHeads = false, ProviderException? refusal = null)
    {
        var repo = new BackRepo(deletesHeads: deletesHeads) { Refusal = refusal };
        repo.Said.Add((Pr, $"**Gate (harness), {(green ? "green" : "red")}**" + (green ? "" : "\n\n```\nFailed NSail.Shop.T.One\n```") + $"\n{Markers.Gate(green, Sha, "c1c1c1c1c1c1c1c1")}"));
        return repo;
    }

    static MemoryBoard Red()
    {
        var board = new MemoryBoard();
        board.Add(7, title: ShopRed, stage: Stages.Released);
        return board;
    }

    [Fact]
    public async Task AGreenMergeBackLandsWithNoRead()
    {
        var repo = Judged(green: true);

        var outcome = await Gate(repo, Red());

        Assert.Equal((Pr, Sha), Assert.Single(repo.Merges));
        Assert.Equal($"merge-back of {Branch} landed", outcome.Summary);
        Assert.Empty(repo.Closed);
    }

    [Fact]
    public async Task AMergeBackRefusedBecauseMainMovedIsSentOnce()
    {
        var repo = Judged(green: true, refusal: new ProviderException("405 PUT /merge: Base branch was modified.", 405) { BaseMoved = true });

        var outcome = await Gate(repo, Red());

        Assert.Single(repo.Merges);
        Assert.True(outcome.Idle);
        Assert.Equal($"merge-back of {Branch} green, not merged: 405 PUT /merge: Base branch was modified.", outcome.Summary);
    }

    [Fact]
    public async Task AGreenMergeBackStaysUnmergedWhereTheMergeWouldDeleteItsBranch()
    {
        var repo = Judged(green: true, deletesHeads: true);

        var outcome = await Gate(repo, Red());

        Assert.Empty(repo.Merges);
        Assert.True(outcome.Idle);
        Assert.Contains("deletes head branches on merge", outcome.Summary);
        Assert.Empty(repo.Closed);
    }

    [Fact]
    public async Task AHeldMergeBackIsSaidOnceOnItsPrAndItsRedStory()
    {
        var repo = Judged(green: true, deletesHeads: true);
        var board = Red();

        await Gate(repo, board);
        await Gate(repo, board);

        Assert.Single(repo.Said, s => s.Pr == Pr && s.Body.Contains("would take `" + Branch + "`"));
        Assert.Single(board.Cards[7].Comments, c => c.Body.Contains($"PR #{Pr}: Green, and not merged"));
    }

    [Fact]
    public async Task ARedMergeBackIsClosedAndCarriedByAP1Story()
    {
        var repo = Judged(green: false);
        var board = Red();

        var outcome = await Gate(repo, board);

        Assert.True(outcome.Failed);
        Assert.Empty(repo.Merges);
        var (number, carry) = Assert.Single(board.Cards, c => c.Value.Title == $"fix: carry {Branch}'s fixes to the default branch");
        Assert.Equal(Stages.Ready, carry.Stage);
        Assert.Contains(Labels.P1, carry.Labels);
        Assert.Contains(carry.Comments, c => c.Body.Contains("Failed NSail.Shop.T.One"));
        Assert.Contains(board.Cards[7].Comments, c => c.Body.Contains($"#{number} carries it"));
        Assert.Contains($"#{number} carries these fixes", Assert.Single(repo.Closed).Why);
    }

    [Fact]
    public async Task AConflictingMergeBackGoesToTheStoryWithNoGate()
    {
        var repo = new BackRepo(conflicting: true);
        var board = Red();

        var outcome = await Gate(repo, board);

        Assert.True(outcome.Failed);
        var carry = Assert.Single(board.Cards, c => c.Key != 7).Value;
        Assert.Contains(carry.Comments, c => c.Body.Contains("does not merge with the default branch"));
        Assert.Single(repo.Closed);
    }

    [Fact]
    public async Task TheSameBranchRedAgainCommentsOnTheStoryAlreadyOpen()
    {
        var board = Red();

        await Gate(Judged(green: false), board);
        await Gate(Judged(green: false), board);

        var carry = Assert.Single(board.Cards, c => c.Key != 7).Value;
        Assert.Equal(2, carry.Comments.Count(c => c.Body.Contains("did not land")));
    }

    [Fact]
    public async Task ABranchGetsOneMergeBackAndLaterFixesRideIt()
    {
        var repo = new BackRepo();
        var back = new MergeBack(Context(repo, new MemoryBoard()));

        var first = await back.Ensure(Branch, 7, CancellationToken.None);
        repo.Open.Add(new PrRef(first!.Value, $"Merge back {Branch}", Branch, null, "acme/app"));
        var second = await back.Ensure(Branch, 7, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Null(second);
        var opened = Assert.Single(repo.Opened);
        Assert.Equal(Branch, opened.Branch);
        Assert.Contains("nsail#7", opened.Body);
        Assert.Null(Assert.Single(repo.Onto));
        Assert.Null(new StoryNames("nsail", ["story"]).StoryOf(opened.Title, Branch));
    }

    [Fact]
    public void AnOpenMergeBackIsPlannedAsTheGatesOwn()
    {
        var board = new Fixture().Build() with
        {
            MergeBacks = [new MergeBackPr(Pr, Sha, Branch, CiState.Green), new MergeBackPr(Pr + 1, Sha, Branch, CiState.Pending)],
        };

        var plan = SampleWorkers.Plan(board, new PlannerOptions(Gate: true));

        var gate = Assert.Single(plan.Items, i => i.Pr is not null);
        Assert.Equal((WorkKind.Gate, (int?)null, (int?)Pr), (gate.Kind, gate.Story, gate.Pr));
        Assert.Contains("green: lands", gate.Why);
    }

    [Fact]
    public void AReleaseBranchFixIsGatedAgainstItsBranch()
    {
        var job = new GateJob(new WorkItem(WorkKind.Gate, 7, Pr, "gate", "no gate at this head", Worker: "verify-pr"), Context(new BackRepo(), new MemoryBoard()));

        Assert.Equal(Branch, job.OntoOf(new PullRequest(Pr, "t", true, "story/nsail-7", Sha, false, Base: Branch)));
        Assert.Equal("main", job.OntoOf(new PullRequest(Pr, "t", true, "story/nsail-8", Sha, false)));
    }
}
