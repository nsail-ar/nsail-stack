// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// What a change from Ops does to a loop that runs: the next pass plans with the new workers and slots,
// a worker turned on runs its Setup first, and a job of a worker turned off ends as its worker says.
[Collection(nameof(JobLimitTests))]
public sealed class OpsSettingsLoopTests : IDisposable
{
    const int Story = 5;
    readonly string _root = Directory.CreateTempSubdirectory("ops-settings-loop").FullName;
    readonly MemoryBoard _board = new();
    readonly JobHistory _history;
    readonly HarnessOptions _options;
    readonly OpsSettings _settings;
    readonly Workspace _workspace;
    readonly HarnessLoop _loop;

    public OpsSettingsLoopTests()
    {
        _history = new JobHistory(Path.Combine(_root, "history"));
        _options = new HarnessOptions
        {
            Machine = "box",
            Agents = 5,
            Builds = 3,
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers =
            {
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Command = "gate.sh", On = { ["Executed"] = [new ActionOptions { AddLabel = "gated-here" }] } },
                ["ready"] = new WorkerOptions { Type = "Verify", Target = "main", Command = "main.sh", Enabled = false, Setup = new CommandOptions { Run = "touch", Args = ["set-up"] } },
                ["unready"] = new WorkerOptions { Type = "Verify", Target = "main", Command = "main.sh", Enabled = false, Setup = new CommandOptions { Run = "false" } },
            },
        };
        _settings = new OpsSettings(_options, Path.Combine(_root, "work"));
        _workspace = new Workspace(Path.Combine(_root, "ws"), "https://example.com/acme/app.git", null, _options.MostLanes, "Gru", "gru@example.com");
        var repo = new DevJobRunTests.FileRepository("unused");
        var jobs = new JobContext(_board, new Repositories.RepositorySet([(repo, _options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = _workspace },
            new NoAgent(), _options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        _loop = new HarnessLoop(null!, _board, new JobLimitTests.Locks(), _workspace, _history, new JobStats(null), jobs, new BuildLeases(1), null!,
            Options.Create(_options), new Lifetime(), new HarnessMetrics(), new WatchState(null), new HarnessState(Path.Combine(_root, "state")),
            NullLogger<HarnessLoop>.Instance, _settings) { Beat = TimeSpan.FromMilliseconds(200) };
        _board.Add(Story, stage: Stages.Review, labels: [Labels.Claimed]);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    void Take(params (string Path, object Value)[] changes)
    {
        _settings.Take(changes.ToDictionary(c => c.Path, c => JsonSerializer.SerializeToElement(c.Value)));
    }

    [Fact]
    public async Task The_next_pass_plans_with_the_new_workers_and_a_slot_for_every_lane()
    {
        await _loop.SetUp();
        Take(("Agents", 7), ("Workers.verify-pr.Enabled", false));
        _loop.Refit();
        Assert.Equal(10, _workspace.Count);
        Assert.Empty(_loop.Workers);

        Take(("Agents", 7), ("Builds", 1), ("Workers.verify-pr.Enabled", false));
        _loop.Refit();
        Assert.Equal(1, _options.Builds);
        Assert.Equal(10, _workspace.Count);
    }

    [Fact]
    public async Task A_worker_Ops_turns_on_runs_its_Setup_before_its_first_job_and_a_failed_one_holds_only_itself()
    {
        await _loop.SetUp();
        Assert.False(File.Exists(Path.Combine(_options.WorkRoot, "set-up")));

        Take(("Workers.ready.Enabled", true), ("Workers.unready.Enabled", true));
        _loop.Refit();
        var waited = DateTimeOffset.UtcNow;
        while (_loop.SettingUp && DateTimeOffset.UtcNow - waited < TimeSpan.FromSeconds(30)) await Task.Delay(50);

        Assert.True(File.Exists(Path.Combine(_options.WorkRoot, "set-up")));
        Assert.Equal(["unready"], _loop.Unready);
        Assert.Contains(_loop.Workers, w => w.Name == "ready");
    }

    [Fact]
    public async Task A_job_of_a_worker_turned_off_while_it_runs_ends_as_its_worker_says()
    {
        await _loop.SetUp();
        var hold = new TaskCompletionSource();
        var item = new WorkItem(WorkKind.Gate, Story, 50, "rest", "rest", Worker: "verify-pr");
        var sailing = _loop.Sail(new Held(item, hold.Task), new RunningJob("job-k1", item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job-k1.log")));

        Take(("Workers.verify-pr.Enabled", false));
        _loop.Refit();
        hold.SetResult();
        await sailing;

        Assert.Contains("gated-here", _board.Cards[Story].Labels);
    }

    sealed class Lifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;

        public void StopApplication()
        {
        }
    }

    sealed class Held(WorkItem item, Task until) : IJob
    {
        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            await until;
            return new JobOutcome("gated");
        }
    }
}
