// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// The story's counts a builder and an analyst read: what the thread and the label events say, and this
// machine's seated jobs as the daily cap counts them.
public class StoryCountsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory().FullName;
    readonly MemoryBoard _board = new();

    public StoryCountsTests()
    {
        _board.Add(1, title: "a story", stage: Stages.Analyze);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    static readonly WorkItem Build = new(WorkKind.Dev, 1, null, "rest", "rest", Worker: "develop");
    static readonly WorkItem Analysis = new(WorkKind.Analyze, 1, null, "rest", "rest", Worker: "analyze");

    StoryCounts Counts(int? cap = null, string machine = "dev1")
    {
        return new StoryCounts(Context(cap, machine), new JobHistory(Path.Combine(_root, machine)));
    }

    JobContext Context(int? cap = null, string machine = "dev1")
    {
        var options = new HarnessOptions
        {
            Machine = machine,
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["develop"] = new WorkerOptions { Type = "Develop", DailyCap = cap }, ["analyze"] = new WorkerOptions { Type = "Analyze", DailyCap = cap } },
        };
        IReadOnlyList<(IRepository, RepositoryOptions)> repos = [(new DevJobRunTests.FileRepository(_root), options.Repositories[0])];
        if (_routed is not null) repos = [.. repos, (_routed, new RepositoryOptions { Name = _routed.Name, Label = "area:lib" })];
        return new JobContext(_board, new RepositorySet(repos), new Dictionary<string, Workspace>(),
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
    }

    // The repository `area:lib` routes a story to, when a test gives one.
    Routed? _routed;

    sealed class Routed(string remote) : DevJobRunTests.FileRepository(remote)
    {
        public override string Name => "acme/lib";
    }

    // Seated jobs of a holder this machine ran within the day.
    void Seated(string machine, string holder, int count)
    {
        var history = new JobHistory(Path.Combine(_root, machine));
        for (var i = 0; i < count; i++)
        {
            var at = DateTimeOffset.UtcNow.AddHours(-i - 1);
            history.Record(new JobRecord($"{i}-{holder}", holder, 1, at, at.AddMinutes(1), "handed off", "x.log", "ok", true));
        }
    }

    // A stall and the comment that says it, then the harness's own lift after an analysis.
    async Task StallAndClear(string said)
    {
        await _board.AddLabels(1, Labels.Stalled);
        await _board.Comment(1, said);
        await Lifts.TakeOff(_board, 1, Labels.Stalled, new HashSet<string>(), "an analysis", new HarnessTexts());
    }

    // AC13: every cause of a stall counts, the harness's own lifts in between starting nothing over.
    [Theory]
    [InlineData("Two dead voyages in a row.\n<!-- harness:voyage -->\n<!-- harness:dead-stalled -->")]
    [InlineData("The review stalled: four reads.")]
    [InlineData("PR #7 is red again at the gate its round's words bought.")]
    [InlineData("QA found the same bug again.")]
    [InlineData("The job broke twice.\n<!-- harness:broke -->\n<!-- harness:broke-stalled -->")]
    [InlineData("The analysis died twice.\n<!-- harness:analysis-died -->")]
    public async Task EveryStallCountsWhateverCausedIt(string said)
    {
        await StallAndClear(said);
        await StallAndClear(said);
        await _board.AddLabels(1, Labels.Stalled);
        await _board.Comment(1, said);

        var line = await Counts().ForAnalyst(Analysis, 1, "a story", stalled: true, CancellationToken.None);

        Assert.Contains("stalls since a person last moved it: 3", line);
    }

    // AC13: the `stalled` that only routes a builder's `elsewhere` to the analysis is no stall.
    [Fact]
    public async Task TheStalledThatRoutesAnElsewhereIsNoStall()
    {
        await StallAndClear("Two dead voyages in a row.\n<!-- harness:voyage -->\n<!-- harness:dead-stalled -->");
        await _board.AddLabels(1, Labels.Stalled);
        await _board.Comment(1, $"The rest belongs in the Stack. — Gru\n{Markers.ElsewhereAsked}\n{Markers.Sailed}");

        var line = await Counts().ForAnalyst(Analysis, 1, "a story", stalled: false, CancellationToken.None);

        Assert.Contains("stalls since a person last moved it: 1", line);
        Assert.Contains("Voyages so far: 1", line);
    }

    // AC10: a person's lift starts the count over; the harness's never does.
    [Fact]
    public async Task OnlyAPersonsLiftStartsTheStallsOver()
    {
        await StallAndClear("The review stalled.");
        await StallAndClear("The review stalled.");
        Assert.Contains("stalls since a person last moved it: 2", await Counts().ForBuilder(Build, 1, "a story", 0, CancellationToken.None));

        await _board.Lift(1, Labels.Ruling, by: "ana");
        await _board.AddLabels(1, Labels.Stalled);

        Assert.Contains("stalls since a person last moved it: 1", await Counts().ForBuilder(Build, 1, "a story", 0, CancellationToken.None));
    }

    // AC6 and AC14: the last count is the seat's own kind of job on this machine, against the cap where it
    // applies; with none set, by hand, or on a red's story, the number alone.
    [Fact]
    public async Task TheSeatedJobsAreThisMachinesAgainstTheCapWhereItApplies()
    {
        Seated("dev1", "dev-1", 3);
        Seated("dev1", "analyze-1", 1);
        Seated("dev2", "dev-1", 5);
        var ct = CancellationToken.None;

        Assert.Equal("Voyages so far: 0 · dead in a row: 0 · stalls since a person last moved it: 0 · builds today on dev1: 3 of 6", await Counts(6).ForBuilder(Build, 1, "a story", 0, ct));
        Assert.Equal("Voyages so far: 0 · dead in a row: 0 · stalls since a person last moved it: 0 · builds today on dev2: 5 of 6", await Counts(6, "dev2").ForBuilder(Build, 1, "a story", 0, ct));
        Assert.EndsWith("builds today on dev1: 3", await Counts().ForBuilder(Build, 1, "a story", 0, ct));
        Assert.EndsWith("builds today on dev1: 3", await Counts(6).ForBuilder(Build with { Tier = "manual" }, 1, "a story", 0, ct));
        Assert.EndsWith("builds today on dev1: 3", await Counts(6).ForBuilder(Build, 1, "Regression red on main (Acme)", 0, ct));
        Assert.EndsWith("analyses today on dev1: 1 of 6", await Counts(6).ForAnalyst(Analysis, 1, "a story", false, ct));
        Assert.EndsWith("analyses today on dev1: 1", await Counts().ForAnalyst(Analysis, 1, "a story", false, ct));
    }

    // AC12: an analyst reading a stall for dead voyages reads the run that stalled it.
    [Fact]
    public async Task AnAnalystOfADeadStallReadsTheDeathsThatStalledIt()
    {
        var from = DateTimeOffset.UtcNow.AddHours(-1);
        await _board.Comment(1, $"The voyage ended with no PR. — harness\n{Markers.Voyage}\n{Markers.VoyageFrom(from)}\n{Markers.Sailed}");
        await _board.Comment(1, $"The voyage ended with no PR. — harness\n{Markers.Voyage}\n{Markers.VoyageFrom(from)}\n{Markers.Sailed}");
        await _board.AddLabels(1, Labels.Stalled);
        await _board.Comment(1, $"Two dead voyages in a row. — harness\n{Markers.Voyage}\n{Markers.DeadStalled}");

        var analyst = await Counts().ForAnalyst(Analysis, 1, "a story", stalled: true, CancellationToken.None);
        var builder = (await DevJob.DeadVoyages(Context(), 1, CancellationToken.None)).Tries;

        Assert.StartsWith("Voyages so far: 2 · dead in a row: 2 · stalls since a person last moved it: 1 · ", analyst);
        Assert.Equal(0, builder);
    }

    // A routed story's branch moves in the repository its label names: a push there between two dead voyages makes
    // the second the first of a new run, for the builder that counts them and for the analyst that reads the stall.
    [Fact]
    public async Task ARoutedStorysPushesAreReadFromTheRepositoryItIsRoutedTo()
    {
        _routed = new Routed(_root);
        _board.Cards[1].Labels.Add("area:lib");
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        _board.Clock = start.AddMinutes(20);
        await _board.Comment(1, $"The voyage ended with no PR. — harness\n{Markers.Voyage}\n{Markers.VoyageFrom(start)}\n{Markers.Sailed}");
        _routed.Pushes.Add(start.AddMinutes(30));
        _board.Clock = start.AddMinutes(60);
        await _board.Comment(1, $"The voyage ended with no PR. — harness\n{Markers.Voyage}\n{Markers.VoyageFrom(start.AddMinutes(40))}\n{Markers.Sailed}");
        var builder = (await DevJob.DeadVoyages(Context(), 1, CancellationToken.None)).Tries;
        _board.Clock = start.AddMinutes(61);
        await _board.AddLabels(1, Labels.Stalled);
        await _board.Comment(1, $"Two dead voyages in a row. — harness\n{Markers.Voyage}\n{Markers.DeadStalled}");
        _board.Clock = null;

        var analyst = await Counts().ForAnalyst(Analysis, 1, "a story", stalled: true, CancellationToken.None);

        Assert.Equal(1, builder);
        Assert.Contains("· dead in a row: 1 ·", analyst);
    }

    // A marker in words the harness did not write counts nothing.
    [Fact]
    public async Task AForeignSailedMarkerCountsNoVoyage()
    {
        _board.Actor = "mallory";
        await _board.Comment(1, $"I sailed.\n{Markers.Sailed}");
        _board.Actor = "harness";

        Assert.StartsWith("Voyages so far: 0 ·", await Counts().ForBuilder(Build, 1, "a story", 0, CancellationToken.None));
    }
}
