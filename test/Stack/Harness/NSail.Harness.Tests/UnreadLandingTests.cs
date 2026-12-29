// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A release red's fix lands on its green with no read when every failed test was stale and it touches
// only test projects (its cold read filed after it as a story), or when it is the harness's own revert of
// a complex red's culprits. Anything else is read.
public sealed class UnreadLandingTests
{
    const string Red = "Regression red on main (Shop)";
    const string Tip = "1111111111111111111111111111111111111111";
    const string Culprit = "2222222222222222222222222222222222222222";
    const string Test = "Shop.E2E.KeyCapTests.SaveShowsNoKeyCap";

    sealed class Repo() : DevJobRunTests.FileRepository("")
    {
        public IReadOnlyList<string> Changed { get; set; } = ["test/Apps/Shop/NSail.Shop.E2E/KeyCapTests.cs"];

        public List<int> Merges { get; } = [];

        public string Onto { get; set; } = "main";

        public string Head { get; set; } = "story/app-1";

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "app#1: the key cap test asks for none", true, Head, Tip, false, Base: Onto));
        }

        public List<PrNote> Notes { get; } = [];

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Notes]);
        }

        public override Task<IReadOnlyList<string>> Files(int pr, CancellationToken ct = default)
        {
            return Task.FromResult(Changed);
        }

        public override Task<CiState> Ci(string branch, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(CiState.Green);
        }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add(pr);
            return Task.CompletedTask;
        }
    }

    static (ReviewJob Job, Repo Repo, MemoryBoard Board) Arrange(params string[] said)
    {
        return Arrange(gate: false, said);
    }

    // gate: the harness's own gate judges the PR, its verdict read off the PR's thread.
    static (ReviewJob Job, Repo Repo, MemoryBoard Board) Arrange(bool gate, string[] said, bool lined = false)
    {
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Seats = { ["vigia"] = new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "review" } },
            Workers = { ["review"] = new WorkerOptions { Type = "Review", Seat = "vigia" } },
        };
        if (gate) options.Workers["verify-pr"] = new WorkerOptions { Type = "Verify" };
        var repo = new Repo();
        var board = new MemoryBoard();
        var card = board.Add(1, title: Red, stage: Stages.Review, labels: ["p1", "area:shop"]);
        card.Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-30), $"Shop's suite went red.\n<!-- harness:failed {Test} -->", "harness"));
        foreach (var body in said) card.Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-10), body, "harness"));
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        if (lined) repos.Lines();
        var ctx = new JobContext(board, repos, new Dictionary<string, Workspace>(),
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        return (new ReviewJob(new WorkItem(WorkKind.Review, 1, 7, "andon", "rest", Worker: "review"), ctx, new JobHistory(Path.Combine(Path.GetTempPath(), "unread-" + Guid.NewGuid().ToString("N")))), repo, board);
    }

    static string Sorted(string sort)
    {
        return $"Ready.\n\n<!-- harness:triage {Test}={sort} -->";
    }

    [Fact]
    public async Task AnObviousFixThatTouchesOnlyTestsLandsWithNoReadAndItsReviewIsFiled()
    {
        const string said = "the notes say \"a key cap | > is drawn only where the page asks for one\" -->";
        var (job, repo, board) = Arrange($"Ready.\n\n{RedTriage.Marker(new Triage([new TriagedTest(Test, RedTriage.Obvious, Said: said)]))}");

        await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
        var review = Assert.Single(board.Cards, c => c.Key != 1).Value;
        Assert.StartsWith("review: PR #7", review.Title, StringComparison.Ordinal);
        Assert.Equal(Stages.Ready, review.Stage);
        Assert.Contains("area:shop", review.Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("Merged with no read", StringComparison.Ordinal)
            && c.Body.Contains($"`{Test}`: {said}", StringComparison.Ordinal));
    }

    // The gate's early green owes its selected run: the landing waits for that run's word, as a read one does.
    [Fact]
    public async Task AnObviousFixWhoseSelectedRunIsStillOwedWaitsForItAndLandsOnItsGreen()
    {
        var (job, repo, board) = Arrange(gate: true, [$"Ready.\n\n{RedTriage.Marker(new Triage([new TriagedTest(Test, RedTriage.Obvious, Said: "asked for")]))}"]);
        repo.Notes.Add(new PrNote(DateTimeOffset.UtcNow, $"green\n{Markers.Gate(true, Tip)}\n{Markers.SelectedOwed(Tip, DateTimeOffset.UtcNow.AddMinutes(30))}", "harness"));

        var outcome = await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.Equal("unread — waits for its selected run", outcome.Summary);
        Assert.Empty(repo.Merges);
        Assert.Single(board.Cards);

        repo.Notes.Add(new PrNote(DateTimeOffset.UtcNow, $"selected run green\n{Markers.Selected(true, Tip)}", "harness"));
        await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
    }

    // A named test gone by its name at the head, or a PR onto a release branch, is read whatever the sort.
    [Theory]
    [InlineData("gone")]
    [InlineData("onto a release branch")]
    public async Task AnObviousFixIsReadWhenANamedTestIsGoneOrItIsNotOntoTheDefaultBranch(string which)
    {
        var (job, repo, board) = Arrange($"Ready.\n\n{RedTriage.Marker(new Triage([new TriagedTest(Test, RedTriage.Obvious, Said: "asked for")]))}");
        if (which == "gone") repo.Notes.Add(new PrNote(DateTimeOffset.UtcNow, $"green\n{Markers.NamedGone(Tip)}", "harness"));
        else repo.Onto = "release/shop/20261222";

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AnObviousSortOnADiffBeyondTheTestsIsRefusedAndRead()
    {
        var (job, repo, board) = Arrange(Sorted(RedTriage.Obvious));
        repo.Changed = ["test/Apps/Shop/NSail.Shop.E2E/KeyCapTests.cs", "src/Apps/Shop/NSail.Shop.Web/Pages/Save.razor"];

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
        Assert.Single(board.Cards);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("is no obvious fix", StringComparison.Ordinal) && c.Body.Contains("Save.razor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusalIsSaidOncePerPr()
    {
        var (job, repo, board) = Arrange(Sorted(RedTriage.Obvious), $"PR #7 is no obvious fix.\n{Markers.ObviousRefused(7)}");
        repo.Changed = ["src/Apps/Shop/NSail.Shop.Web/Pages/Save.razor"];

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("is no obvious fix", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARedAfterTheSortIsNotSorted()
    {
        var (job, repo, board) = Arrange(Sorted(RedTriage.Obvious), "Again red.\n<!-- harness:failed Shop.E2E.Other.Test -->");

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
    }

    [Fact]
    public async Task TheHarnesssRevertLandsWithNoReadWhileItIsTheHead()
    {
        var (job, repo, board) = Arrange(Sorted($"complex:{Culprit}"), $"Complex.\n{Markers.Revert(Tip)}");

        await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
        Assert.Single(board.Cards);
    }

    // The carry of a fix from its line's branch, as the harness picked it: its gate is its proof.
    [Fact]
    public async Task TheCarryTheHarnessPickedLandsWithNoReadWhileItIsTheHead()
    {
        var (job, repo, board) = Arrange($"Picked.\n{Markers.Carry(Tip)}");
        repo.Head = "story/app-1-carry";

        var outcome = await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
        Assert.Equal("Clean", outcome.Event);
        Assert.Single(board.Cards);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("Merged with no read: PR #7", StringComparison.Ordinal) && c.Body.Contains("carried from its line's branch", StringComparison.Ordinal));
    }

    // The carry's PR is on its story for the day a hand closes it: the job that opened it may have died before its
    // word, and the review that reads the carry says it then, once.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReviewOfACarrySaysItsPrOnTheStoryWhereNothingSaidIt(bool said)
    {
        var (job, repo, board) = Arrange(said ? [$"Picked.\n{Markers.Carry(Tip)}", $"The carry is PR #7.\n{Markers.CarryPr(7)}"] : [$"Picked.\n{Markers.Carry(Tip)}"]);
        repo.Head = "story/app-1-carry";

        await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Single(board.Cards[1].Comments, c => Markers.CarryPrIn(c.Body) == 7);
    }

    // `no-carry` put on the story while its carry was open: the carry is closed with the reason and never landed, picked
    // clean or not, and the merge into the line is the story's landing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheOpenCarryOfAStoryThatTookNoCarryIsClosedAndNeverLanded(bool picked)
    {
        var (job, repo, board) = Arrange(gate: false, picked ? [$"Picked.\n{Markers.Carry(Tip)}"] : [], lined: true);
        repo.Head = "story/app-1-carry";
        repo.Merged.Add(new PrRef(5, "app#1: fix", "story/app-1", DateTimeOffset.UtcNow.AddHours(-2), "acme/app", Culprit, "release/shop/1.3"));
        board.Cards[1].Labels.Add(Labels.NoCarry);

        var outcome = await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

        Assert.Empty(repo.Merges);
        Assert.Equal("Clean", outcome.Event);
        var closed = Assert.Single(repo.Closed);
        Assert.Equal(7, closed.Pr);
        Assert.Contains("wears `no-carry`", closed.Why);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("its merge into `release/shop/1.3` (#5) is its landing", StringComparison.Ordinal) && c.Body.EndsWith(Markers.Carried([5]), StringComparison.Ordinal));
    }

    // A builder's push on the carry, the same marker on the story's own branch, or a carry no pick opened.
    [Theory]
    [InlineData("story/app-1-carry", Culprit)]
    [InlineData("story/app-1", Tip)]
    [InlineData("story/app-1-carry", null)]
    public async Task ACarryAHandMovedOrABranchThatIsNoCarryIsRead(string head, string? picked)
    {
        var (job, repo, board) = picked is null ? Arrange() : Arrange($"Picked.\n{Markers.Carry(picked)}");
        repo.Head = head;

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
    }

    [Fact]
    public async Task ARevertSomeoneMovedIsRead()
    {
        var (job, repo, board) = Arrange(Sorted($"complex:{Culprit}"), $"Complex.\n{Markers.Revert(Culprit)}");

        // The read itself needs a workspace this test has none of: only the landing is asserted.
        await Record.ExceptionAsync(() => job.Run(1, Path.GetTempFileName(), CancellationToken.None));

        Assert.Empty(repo.Merges);
        Assert.Contains(Labels.Review, board.Cards[1].Labels);
    }
}
