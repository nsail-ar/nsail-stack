// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// What Ops changes is in force on the next pass with no restart, and nothing that runs is cut or ends
// another way for it.
// In JobLimitTests' collection: that class counts the jobs every loop of the process ends.
[Collection(nameof(JobLimitTests))]
public sealed class OpsSettingsLoopTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ops-loop").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    public async Task FewerBuildTurnsCutNoneHeldAndGrantOneAtATimeOnceTheyEnd()
    {
        await using var rig = new OpsRig(_root);
        await rig.Start();
        var held = await Task.WhenAll(Enumerable.Range(1, 3).Select(n => rig.Leases.Acquire($"lane-{n}", 0, default)));
        var next = rig.Leases.Acquire("lane-4", 0, default);
        var last = rig.Leases.Acquire("lane-5", 0, default);

        await rig.Tick("""{ "Builds": 1 }""");
        await rig.NextPass();

        Assert.Equal((3, 1), (rig.Leases.Held, rig.Leases.Limit));
        rig.Leases.Release(held[0].Id);
        rig.Leases.Release(held[1].Id);
        Assert.False(next.IsCompleted);
        rig.Leases.Release(held[2].Id);
        var turn = await next.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(last.IsCompleted);
        rig.Leases.Release(turn.Id);
        await last.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task MoreAgentsRunAtOnceInSlotsOfTheirOwn()
    {
        // One build: six slots at the start, one short of seven agents.
        await using var rig = new OpsRig(_root, o => o.Builds = 1);
        for (var n = 1; n <= 9; n++) rig.Story(n, Stages.Analyze);
        await rig.Start();
        await rig.NextPass();
        var before = rig.Loop.Running.Select(r => r.Id).ToHashSet();
        Assert.Equal(5, before.Count);

        await rig.Tick("""{ "Agents": 7 }""");
        await rig.NextPass();

        var running = rig.Loop.Running;
        Assert.Equal(7, running.Count);
        Assert.Subset(running.Select(r => r.Id).ToHashSet(), before);
        Assert.Equal(7, running.Select(r => r.Slot).Distinct().Count());
    }

    [Fact]
    public async Task AWorkerTurnedOffPlansNothingMoreAndItsRunningJobEnds()
    {
        await using var rig = new OpsRig(_root, o => o.Workers["verify-pr"].Max = 1);
        rig.Ungated(1);
        rig.Ungated(2);
        await rig.Start();
        await rig.NextPass();
        var gate = Assert.Single(rig.Loop.Running);
        Assert.Equal(WorkKind.Gate, gate.Item.Kind);

        await rig.Tick("""{ "Workers.verify-pr.Enabled": false }""");
        var pass = await rig.NextPass();

        Assert.DoesNotContain(pass.Plan!.Items, i => i.Kind == WorkKind.Gate);
        Assert.Equal(gate.Id, Assert.Single(rig.Loop.Running).Id);
        rig.LetGatesGo();
        await OpsRig.Until(() => rig.Loop.Running.Count == 0, "the gate did not end");
        await OpsRig.Until(() => rig.History.Jobs().All(j => j.Ended is not null), "the gate's end was not recorded");
        var ended = Assert.Single(rig.History.Jobs());
        Assert.Equal((gate.Id, "PR #" + gate.Item.Pr + " is not open"), (ended.Id, ended.Outcome));
    }

    [Fact]
    public async Task ARunningJobKeepsTheWorkerItStartedWith()
    {
        await using var rig = new OpsRig(_root);
        rig.Ungated(1);
        await rig.Start();
        await OpsRig.Until(() => rig.Loop.Running.Count == 1, "no gate started");
        var item = rig.Loop.Running.Single().Item;

        await rig.Tick("""{ "Workers.verify-pr.Minutes": 5 }""");

        Assert.Equal(45, rig.Jobs.StepOf(item).Minutes);
        Assert.Equal(5, rig.Jobs.StepOf(item with { Pr = 99 }).Minutes);
    }

    sealed class Held(WorkItem item, JobOutcome outcome) : IJob
    {
        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorkItem Item { get; } = item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            await Go.Task.WaitAsync(ct);
            return outcome;
        }
    }

    [Theory]
    [InlineData("""{ "Workers.analyze.Enabled": false }""")]
    [InlineData("""{ "Workers.analyze.Minutes": 5, "Workers.analyze.Priority": 90 }""")]
    public async Task AJobWhoseWorkerOpsChangedEndsOnTheBoardAsItsWorkerSays(string change)
    {
        await using var rig = new OpsRig(_root, o => o.Workers["analyze"].On["Ready"] = [new ActionOptions { AddLabel = "analyzed" }, new ActionOptions { Comment = "Done." }]);
        rig.Story(1, Stages.Analyze);
        var job = new Held(new WorkItem(WorkKind.Analyze, 1, null, "analyze", "analyze", Worker: "analyze"), new JobOutcome("ruled", Event: "Ready"));
        var sailing = rig.Loop.Sail(job, new RunningJob("job-1", job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job.log")));

        await rig.Tick(change);
        job.Go.SetResult();
        await sailing.WaitAsync(TimeSpan.FromSeconds(30));

        var card = rig.Board.Cards[1];
        // The type's own Ready moves the story: this worker's does not.
        Assert.Equal(Stages.Analyze, card.Stage);
        Assert.Contains("analyzed", card.Labels);
        Assert.Contains("— Ana", Assert.Single(card.Comments).Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWorkerTurnedOnRunsItsSetupBeforeItsFirstJobAndAFailedOneHoldsItAlone(bool passes)
    {
        var said = Path.Combine(_root, "setup.txt");
        var script = Path.Combine(_root, "setup.sh");
        await File.WriteAllTextAsync(script, $"echo ran >> '{said}'\nexit {(passes ? 0 : 3)}\n");
        await using var rig = new OpsRig(_root, o =>
        {
            o.Workers["verify-pr"].Enabled = false;
            o.Workers["verify-pr"].Setup = new CommandOptions { Run = script };
        });
        rig.Ungated(1);
        rig.Story(2, Stages.Analyze);
        await rig.Start();
        await rig.NextPass();
        Assert.False(File.Exists(said));
        Assert.Equal(WorkKind.Analyze, Assert.Single(rig.Loop.Running).Item.Kind);

        await rig.Tick("""{ "Workers.verify-pr.Enabled": true }""");
        await OpsRig.Until(() => rig.Logged("setup of verify-pr").Count > 0, "the setup did not run");
        Assert.Equal(["ran"], await File.ReadAllLinesAsync(said));
        rig.Story(3, Stages.Analyze);
        await rig.NextPass();
        await rig.NextPass();

        Assert.Equal(passes ? 1 : 0, rig.Loop.Running.Count(r => r.Item.Kind == WorkKind.Gate));
        Assert.Equal(2, rig.Loop.Running.Count(r => r.Item.Kind == WorkKind.Analyze));
    }

    [Fact]
    public async Task ALongerLoadWindowKeepsTheSamplesItAsksAbout()
    {
        var samples = new LoadSamples(TimeSpan.FromMinutes(15));
        samples.Cover(TimeSpan.FromMinutes(60));
        samples.Cover(TimeSpan.FromMinutes(5));
        var now = DateTimeOffset.UtcNow;
        samples.Add(now.AddMinutes(-50), 90, 10);
        samples.Add(now, 10, 10);

        Assert.Equal(50, samples.Cpu(now, TimeSpan.FromMinutes(60)));
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Conditions.cpu-free.Cpu": { "below": 50, "minutes": 60 } }""");
        Assert.Equal(TimeSpan.FromMinutes(60), rig.Options.LoadWindow);
    }
}
