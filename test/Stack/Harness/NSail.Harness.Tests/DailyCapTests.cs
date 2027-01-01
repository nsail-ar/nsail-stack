// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Agents;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A worker's DailyCap: the story that already took that many jobs with an agent in a day takes
// `ruling` and one comment instead of the next, counted by kind of work since a hand last lifted a hold.
// In JobLimitTests' collection: that class counts the jobs every loop of the process ends.
[Collection(nameof(JobLimitTests))]
public sealed class DailyCapTests : IDisposable
{
    const int Story = 5;
    readonly string _root = Directory.CreateTempSubdirectory("daily-cap").FullName;
    readonly MemoryBoard _board = new();
    readonly JobHistory _history;
    readonly HarnessMetrics _metrics = new();
    readonly DevJobRunTests.Lines _logs = new();
    readonly Answers _agent = new();
    readonly JobContext _jobs;
    readonly HarnessLoop _loop;
    int _n;

    public DailyCapTests()
    {
        _history = new JobHistory(Path.Combine(_root, "history"));
        var options = new HarnessOptions
        {
            Machine = "box",
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Seats = { ["gru"] = new AgentOptions { Prompt = "build" } },
            Workers =
            {
                ["dev"] = new WorkerOptions { Type = "Develop", Seat = "gru", DailyCap = 3 },
                ["review"] = new WorkerOptions { Type = "Review", Seat = "gru" },
            },
        };
        var workspace = new Workspace(Path.Combine(_root, "ws"), "https://example.com/acme/app.git", null, 1, "Gru", "gru@example.com");
        var repo = new DevJobRunTests.FileRepository("unused");
        _jobs = new JobContext(_board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace }, _agent, options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        _loop = new HarnessLoop(null!, _board, new JobLimitTests.Locks(), workspace,
            _history, new JobStats(null), _jobs, new BuildLeases(1), null!, Options.Create(options), null!, _metrics,
            new WatchState(null), new HarnessState(Path.Combine(_root, "state")), new Logger<HarnessLoop>(_logs));
        _board.Add(Story);
    }

    public void Dispose()
    {
        _metrics.Dispose();
        Directory.Delete(_root, true);
    }

    static WorkItem Dev(string tier = "rest")
    {
        return new WorkItem(WorkKind.Dev, Story, null, tier, tier, Worker: tier == "manual" ? null : "dev");
    }

    void Ran(string holder, int count, TimeSpan ago, bool seated = true, string? result = "ok")
    {
        for (var i = 0; i < count; i++)
        {
            var started = DateTimeOffset.UtcNow - ago + TimeSpan.FromSeconds(_n++);
            _history.Record(new JobRecord($"{started:MMddHHmmss}{_n}-{holder}", holder, Story, started, started.AddMinutes(1), "handed off", "x.log", result, seated));
        }
    }

    [Fact]
    public async Task AStoryUnderItsWorkersCapStarts()
    {
        Ran("dev-5", 2, TimeSpan.FromHours(3));

        Assert.False(await _loop.Capped(Dev(), Story));
        Assert.DoesNotContain(Labels.Ruling, _board.Cards[Story].Labels);
        Assert.Empty(_board.Cards[Story].Comments);
    }

    // Every ending that counts nothing, by the word its record keeps.
    [Fact]
    public async Task JobsWhoseEndingIsNotTheStorysAreNoneOfItsTries()
    {
        var words = JobEnding.All.Where(e => e.By is not (EndedBy.Story or EndedBy.OutOfTime)).Select(e => e.Result!).Distinct().ToList();
        Assert.Contains("machine", words);
        foreach (var word in words) Ran("dev-5", 3, TimeSpan.FromHours(3), result: word);

        Assert.False(await _loop.Capped(Dev(), Story));
    }

    [Fact]
    public async Task AStoryAtItsWorkersCapTakesRulingAndOneSignedComment()
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3));

        Assert.True(await _loop.Capped(Dev(), Story));

        Assert.Contains(Labels.Ruling, _board.Cards[Story].Labels);
        var said = Assert.Single(_board.Cards[Story].Comments).Body;
        Assert.Contains("3 dev jobs", said, StringComparison.Ordinal);
        Assert.Contains("box", said, StringComparison.Ordinal);
    }

    // The why goes on the story before the label. A comment the board refuses leaves no `ruling` nobody
    // explained: the story is not started and waits the backoff, and the next try says it and labels it.
    [Fact]
    public async Task ACapWhoseCommentIsRefusedLeavesNoRulingBacksTheStoryOffAndIsSaidOnTheNextTry()
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3));
        _board.NextCommentThrows = new ProviderException("502 POST comments");

        Assert.True(await _loop.Capped(Dev(), Story));

        Assert.DoesNotContain(Labels.Ruling, _board.Cards[Story].Labels);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.Contains("#5", Assert.Single(_logs.Written, l => l.Level == LogLevel.Warning).Text, StringComparison.Ordinal);
        Assert.True(_loop.BackedOff(Dev()));

        Assert.True(await _loop.Capped(Dev(), Story));

        Assert.Contains(Labels.Ruling, _board.Cards[Story].Labels);
        Assert.Single(_board.Cards[Story].Comments);
    }

    // A label the board refuses does not hide the cap: the why stands on the story, the refusal is logged with
    // its number, and the story waits the backoff. The next try finds the why as the story's newest comment and
    // only labels: the cap is said once.
    [Fact]
    public async Task ACapWhoseLabelIsRefusedStillSaysWhyBacksTheStoryOffAndIsOnlyLabelledOnTheNextTry()
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3));
        _board.NextAddLabelsThrows = new ProviderException("502 POST labels");

        Assert.True(await _loop.Capped(Dev(), Story));

        Assert.DoesNotContain(Labels.Ruling, _board.Cards[Story].Labels);
        Assert.Contains("3 dev jobs", Assert.Single(_board.Cards[Story].Comments).Body, StringComparison.Ordinal);
        Assert.Contains("#5", Assert.Single(_logs.Written, l => l.Level == LogLevel.Warning).Text, StringComparison.Ordinal);
        Assert.True(_loop.BackedOff(Dev()));

        Assert.True(await _loop.Capped(Dev(), Story));

        Assert.Contains(Labels.Ruling, _board.Cards[Story].Labels);
        Assert.Single(_board.Cards[Story].Comments);
    }

    [Fact]
    public async Task OnlyJobsThatRanAnAgentOverThatStoryInThatKindInTheDayCount()
    {
        Ran("dev-5", 2, TimeSpan.FromHours(3));
        Ran("dev-5", 4, TimeSpan.FromHours(3), seated: false);
        Ran("dev-15", 4, TimeSpan.FromHours(3));
        Ran("review-5", 4, TimeSpan.FromHours(3));
        Ran("dev-5", 4, TimeSpan.FromHours(30));

        Assert.False(await _loop.Capped(Dev(), Story));
    }

    // Six seated runs of the story in the day, two of them its own: the rest ended on something that is not the story.
    [Fact]
    public async Task ARunTheProviderTheWallAStopOrTheMachineEndedIsNotTheStorysTry()
    {
        Ran("dev-5", 2, TimeSpan.FromHours(3), result: "failed");
        foreach (var result in new[] { HarnessLoop.ProviderResult, "quiet", HarnessLoop.StoppedResult, HarnessLoop.MachineResult, HarnessLoop.SharedResult })
        {
            Ran("dev-5", 3, TimeSpan.FromHours(3), result: result);
        }

        Assert.False(await _loop.Capped(Dev(), Story));

        Ran("dev-5", 1, TimeSpan.FromHours(2), result: "broke");

        Assert.True(await _loop.Capped(Dev(), Story));
    }

    [Fact]
    public async Task ARecordWrittenBeforeResultsWereKeptCountsAsItDid()
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3), result: null);

        Assert.True(await _loop.Capped(Dev(), Story));
    }

    // A person on GitHub, a seat on the crew's own login, or the harness for either.
    [Theory]
    [InlineData("ana", Labels.Ruling)]
    [InlineData("harness", Labels.Ruling)]
    [InlineData("harness", Labels.Unwalkable)]
    public async Task AHandsLiftStartsTheCountAgain(string by, string label)
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3));
        await _board.Lift(Story, label, DateTimeOffset.UtcNow.AddHours(-1), by);

        Assert.False(await _loop.Capped(Dev(), Story));

        Ran("dev-5", 3, TimeSpan.FromMinutes(30));

        Assert.True(await _loop.Capped(Dev(), Story));
    }

    [Theory]
    [InlineData(Labels.Stalled)]
    [InlineData(Labels.Ruling)]
    [InlineData(Labels.Unwalkable)]
    public async Task AHarnesssOwnLiftLeavesTheCountAsItWas(string label)
    {
        Ran("dev-5", 3, TimeSpan.FromHours(3));
        await _board.Lift(Story, label, DateTimeOffset.UtcNow.AddHours(-1), own: true);

        Assert.True(await _loop.Capped(Dev(), Story));
    }

    [Fact]
    public async Task AJobSentByHandARedsStoryAndAWorkerWithNoCapAreNeverCapped()
    {
        Ran("dev-5", 5, TimeSpan.FromHours(3));
        Ran("review-5", 5, TimeSpan.FromHours(3));

        Assert.False(await _loop.Capped(Dev("manual"), Story));
        Assert.False(await _loop.Capped(new WorkItem(WorkKind.Review, Story, 9, "rest", "rest", Worker: "review"), Story));

        _board.Cards[Story].Title = new HarnessOptions().Texts.MainRedTitle;

        Assert.False(await _loop.Capped(Dev(), Story));
        Assert.DoesNotContain(Labels.Ruling, _board.Cards[Story].Labels);
    }

    [Fact]
    public async Task AJobIsRecordedSeatedOnlyWhenItRanAnAgent()
    {
        _board.Cards[Story].Stage = Stages.InProgress;

        var sat = await End(new Sits(Dev(), _jobs, seat: true));
        var passed = await End(new Sits(Dev(), _jobs, seat: false));

        Assert.True(sat.Seated);
        Assert.False(passed.Seated);
        Assert.Equal(1, _history.Seated("dev-5", DateTimeOffset.UtcNow.AddHours(-1)));
    }

    [Fact]
    public async Task ASeatedJobThatEndedOnTheProviderOrWhoseSeatWasNotEquippedCountsNoTry()
    {
        _board.Cards[Story].Stage = Stages.InProgress;

        var provider = await End(new Sits(Dev(), _jobs, seat: true, ends: new ProviderTransportException("push did not reach the remote", new IOException())));
        _agent.Unequipped = true;
        var unequipped = await End(new Sits(Dev(), _jobs, seat: true));

        Assert.True(provider.Seated);
        Assert.Equal(HarnessLoop.ProviderResult, provider.Result);
        Assert.False(unequipped.Seated);
        Assert.Equal(0, _history.Seated("dev-5", DateTimeOffset.UtcNow.AddHours(-1)));
    }

    // The machine's failure is no try of the story's: what bounds it is the hold each such voyage leaves on the machine.
    [Fact]
    public async Task AVoyageThatGotNoBuildTurnDoesNotCountTowardTheCapAndWaitsItsHold()
    {
        _board.Cards[Story].Stage = Stages.InProgress;
        Ran("dev-5", 2, TimeSpan.FromHours(3));
        Assert.False(await _loop.Capped(Dev(), Story));

        await End(new Sits(Dev(), _jobs, seat: true, held: DateTimeOffset.UtcNow + DevJob.TurnlessHold));

        Assert.False(await _loop.Capped(Dev(), Story));
        Assert.True(_loop.BackedOff(Dev()));
    }

    [Fact]
    public async Task AFailureWritingAJobsEndIsLoggedAndTheJobStillEndsInMemory()
    {
        _board.Cards[Story].Stage = Stages.InProgress;
        Directory.CreateDirectory(Path.Combine(_root, "history", "jobs.json.tmp"));

        var ended = await End(new Sits(Dev(), _jobs, seat: true));

        Assert.NotNull(ended.Ended);
    }

    async Task<JobRecord> End(IJob job)
    {
        var id = $"{DateTimeOffset.UtcNow:MMddHHmmss}{_n++}-dev-5";
        await _loop.Sail(job, new RunningJob(id, job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, $"{id}.log")));
        return _history.Jobs().Last(j => j.Id == id && j.Ended is not null);
    }

    sealed class Sits(WorkItem item, JobContext jobs, bool seat, Exception? ends = null, DateTimeOffset? held = null) : IJob
    {
        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            if (seat) await jobs.RunSeat(new AgentRun("go", ".", "model", AgentAccess.Builder, 1, TimeSpan.FromMinutes(1), new Dictionary<string, string>(), logPath), ct);
            if (ends is not null) throw ends;
            return new JobOutcome("handed off", Event: held is null ? null : "HandedOff", HeldUntil: held);
        }
    }

    sealed class Answers : IAgent
    {
        public string Driver => "none";

        // The seat's doctrine did not install: the agent is never started.
        public bool Unequipped { get; set; }

        public Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            if (Unequipped) throw new InvalidOperationException("plugin did not install; the agent was not started");
            return Task.FromResult(new AgentResult(0, false, null, false, "done"));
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
}
