// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A gate that runs out its clock while the kernel reports the machine saturated is the machine's
// fault, however many at the head: said as infrastructure, with no verdict and no status. One on a calm
// machine is out of time (GateOutOfTimeTests).
public class GateTimeoutTests
{
    const int Pr = 9;
    const string Sha = "3be6af53aaaaaaaa";
    const string Main = "42055080bbbbbbbb";

    static readonly PressureReading Saturated = new(23.4, 12);
    static readonly PressureReading Calm = new(0.5, 12);
    static readonly ShellResult TimedOut = new(-1, "", TimedOut: true);

    [Fact]
    public async Task ATimeoutUnderPressureIsTheMachinesBrokeWithNoVerdictAndNoStatus()
    {
        var (job, repo) = Gate(Saturated);

        var e = await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Judge(job));

        var said = Assert.Single(repo.Said);
        Assert.Contains("broke at `3be6af53`", said.Body);
        Assert.Contains("passed the 45 min while the machine was saturated: memory full avg60 23.4 ≥ 10", said.Body);
        Assert.Contains(Markers.GateSaturated(Sha), said.Body);
        Assert.Null(Markers.GateAt([said.Body], Sha));
        Assert.Empty(repo.Statuses);
        Assert.Contains("memory full avg60 23.4 ≥ 10", e.Message);
    }

    [Fact]
    public async Task EveryTimeoutUnderPressureAtTheSameHeadIsTheMachinesAndSaidOnce()
    {
        var (job, repo) = Gate(Saturated);

        for (var i = 0; i < 3; i++) await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Judge(job));

        Assert.Null(Markers.GateAt([Assert.Single(repo.Said).Body], Sha));
        Assert.Empty(repo.Statuses);
    }

    // A test that failed under pressure is the machine's once per head, and then the PR's red.
    [Fact]
    public async Task ASecondTimeoutUnderPressureWithAFailedTestIsRed()
    {
        var (job, repo) = Gate(Saturated);
        var failing = new ShellResult(-1, "  Failed NSail.A.T.One [3 ms]\n", TimedOut: true);
        await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Judge(job, failing));

        var outcome = await Judge(job, failing);

        Assert.True(outcome.Failed);
        Assert.Equal(CiState.Red, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Equal(new[] { "failure" }, repo.Statuses.Select(s => s.State));
    }

    [Fact]
    public async Task ATimeoutOnACalmMachineIsNoneOfTheMachinesAndNoRed()
    {
        foreach (var reading in new[] { Calm, null })
        {
            var (job, repo) = Gate(reading);

            var outcome = await Judge(job);

            Assert.False(outcome.Failed);
            Assert.Equal("out of time — passed the 45 min, gated again", outcome.Summary);
            var said = Assert.Single(repo.Said);
            Assert.Contains(Markers.GateLate(Sha), said.Body);
            Assert.Null(Markers.GateAt([said.Body], Sha));
            Assert.DoesNotContain("harness:gate:saturated", said.Body);
        }
    }

    // Only the harness's own word counts: a saturated marker someone else wrote buys no second wait.
    [Fact]
    public async Task ASaturatedMarkerFromAnotherAuthorIsNotTheFirstTimeout()
    {
        var (job, repo) = Gate(Saturated);
        repo.Others.Add(new PrNote(DateTimeOffset.UtcNow, Markers.GateSaturated(Sha), "someone"));

        await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Judge(job));
    }

    // A selected run out of its clock on a saturated machine is the machine's too, every time: it
    // takes back the green it was owed by, so the head is gated again.
    [Fact]
    public async Task ASelectedRunOutOfTimeUnderPressureTakesItsGreenBackAsTheMachinesEveryTime()
    {
        var (job, repo) = Gate(Saturated);
        for (var i = 0; i < 2; i++)
        {
            await repo.Comment(Pr, $"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");

            await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Selected(job));

            var bodies = repo.Said.Select(s => s.Body).ToList();
            Assert.Contains("broke at `3be6af53`", bodies[^1]);
            Assert.Null(Markers.GateAt(bodies, Sha));
            Assert.Null(Markers.SelectedAt(bodies, Sha));
            Assert.Empty(repo.Statuses);
        }
    }

    // On a calm machine it is out of time: its green is taken back with no red, and the second in a row, the green
    // each gate said before it aside, holds the story.
    [Fact]
    public async Task ASelectedRunOutOfTimeTakesItsGreenBackWithNoRedAndTheSecondHoldsTheStory()
    {
        var (job, repo) = Gate(Calm);
        var owed = $"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}";
        await repo.Comment(Pr, owed);

        var first = await Selected(job);

        Assert.Equal(GateJob.OutOfTimeEvent, first.Event);
        Assert.Null(Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Null(Markers.SelectedAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Equal(new[] { "pending" }, repo.Statuses.Select(s => s.State));

        await repo.Comment(Pr, owed);
        var second = await Selected(job);

        Assert.Equal(GateJob.HeldEvent, second.Event);
        Assert.Null(Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
    }

    static Task<JobOutcome> Selected(GateJob job)
    {
        return job.SelectedVerdict(Pr, Sha, Main, Path.GetTempPath(), TimedOut, "Selected run.", NullLogger.Instance, CancellationToken.None);
    }

    static Task<JobOutcome> Judge(GateJob job, ShellResult? run = null)
    {
        return job.Judge(Pr, Sha, Main, Path.GetTempPath(), run ?? TimedOut, NullLogger.Instance, CancellationToken.None);
    }

    static (GateJob, PrThread) Gate(PressureReading? reading)
    {
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["gate"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        var repo = new PrThread();
        var board = new MemoryBoard();
        board.Add(5, stage: "Review");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(), new NoAgent(), options, [],
            NullLoggerFactory.Instance, new BuildLeases(1))
        {
            Pressure = new FixedPressure(reading),
        };
        return (new GateJob(new WorkItem(WorkKind.Gate, 5, Pr, "gate", "no gate at this head", Worker: "gate"), ctx), repo);
    }

    // The PR's thread as the harness wrote it, and the statuses it set.
    internal sealed class PrThread() : DevJobRunTests.FileRepository("unused")
    {
        public List<PrNote> Others { get; } = [];

        public List<(string Sha, string State)> Statuses { get; } = [];

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Others, .. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }
    }
}

// A pressure reading the test sets.
sealed class FixedPressure(PressureReading? reading) : IPressure
{
    public PressureReading? Read()
    {
        return reading;
    }
}
