// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Agents;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Watching;
using NSail.Harness.Workers;
using NSail.Telemetry;
using OpenTelemetry.Logs;

namespace NSail.Harness.Tests;

// A job that ends on the provider's limit or its server's failure is not the story's break: nothing
// is said on the story, nothing counts toward stalled, the story goes back as a break puts it, and
// the item waits what the provider asked. A workspace the machine cannot prepare backs off the worker,
// not the story. A gate that runs out its clock on a saturated machine is the machine's ending too.
// Any other ending still breaks.
[Collection(nameof(JobLimitTests))]
public sealed class JobLimitTests : IDisposable
{
    const int Story = 5;
    static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(200);
    readonly string _root = Directory.CreateTempSubdirectory("job-limit").FullName;
    readonly MemoryBoard _board = new();
    readonly Locks _locks = new();
    readonly JobHistory _history;
    readonly JobStats _stats = new(null);
    readonly HarnessMetrics _metrics = new();
    readonly DevJobRunTests.Lines _logs = new();
    readonly Lifetime _lifetime = new();
    readonly HarnessLoop _loop;
    readonly JobContext _context;
    readonly Workspace _workspace;

    public JobLimitTests()
    {
        _history = new JobHistory(Path.Combine(_root, "history"));
        var options = new HarnessOptions { Machine = "box", WorkRoot = Path.Combine(_root, "work"), Repositories = [new RepositoryOptions { Name = "acme/app" }, new RepositoryOptions { Name = "acme/framework", Label = "area:stack", Gated = true }] };
        var workspace = _workspace = new Workspace(Path.Combine(_root, "ws"), "https://example.com/acme/app.git", null, 1, "Gru", "gru@example.com");
        var repo = new DevJobRunTests.FileRepository("unused");
        var jobs = _context = new JobContext(_board, new RepositorySet([(repo, options.Repositories[0]), (new Framework(), options.Repositories[1])]), new Dictionary<string, Workspace> { [repo.Name] = workspace }, new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        _loop = new HarnessLoop(null!, _board, _locks, workspace,
            _history, _stats, jobs, new BuildLeases(1), null!, Options.Create(options), _lifetime, _metrics,
            new WatchState(null), new HarnessState(Path.Combine(_root, "state")), new Logger<HarnessLoop>(_logs)) { Beat = Beat };
        _board.Add(Story, stage: Stages.InProgress, labels: [Labels.Claimed]);
    }

    public void Dispose()
    {
        _metrics.Dispose();
        Directory.Delete(_root, true);
    }

    static WorkItem Dev(int? pr = null)
    {
        return new WorkItem(WorkKind.Dev, Story, pr, "rest", "rest", Worker: "dev");
    }

    static GitHubException Limited(TimeSpan wait)
    {
        return new GitHubException(HttpStatusCode.Forbidden, "403 GET /repos/acme/app/pulls/287/files: API rate limit exceeded for installation", 0, wait);
    }

    static GitHubException Status(HttpStatusCode status)
    {
        return new GitHubException(status, $"{(int)status} GET /repos/acme/app/pulls?state=closed: oops");
    }

    Task<JobRecord> End(Exception e, WorkItem? item = null)
    {
        return Sail(new Throws(item ?? Dev(), e));
    }

    async Task<JobRecord> Sail(IJob job)
    {
        var id = $"job-{Guid.NewGuid():N}";
        await _loop.Sail(job, new RunningJob(id, job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, $"{id}.log")));
        return _history.Jobs().Last(j => j.Id == id && j.Ended is not null);
    }

    static ProviderTimeoutException TimedOut()
    {
        return new ProviderTimeoutException("timed out POST /repos/acme/app/statuses/abc: The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.", new TaskCanceledException());
    }

    int Broke()
    {
        return _board.Cards[Story].Comments.Count(c => c.Body.Contains(Markers.Broke, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALimitedEndingSaysNothingAndDoesNotCountTowardStalled()
    {
        await End(Limited(TimeSpan.FromMinutes(42)));

        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);

        await End(new InvalidOperationException("boom"));

        Assert.Equal(1, Broke());
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
    }

    [Fact]
    public async Task A5xxEndingSaysNothingAndDoesNotCountTowardStalled()
    {
        await End(Status(HttpStatusCode.BadGateway));
        await End(Status(HttpStatusCode.ServiceUnavailable));

        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);

        await End(new InvalidOperationException("boom"));

        Assert.Equal(1, Broke());
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
    }

    [Fact]
    public async Task AProviderEndingPutsTheStoryBackAsABreakDoes()
    {
        await End(Limited(TimeSpan.FromMinutes(3)));

        Assert.DoesNotContain(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Equal(new[] { Story }, _locks.Released);

        var review = _board.Add(6, stage: Stages.InProgress, labels: [Labels.Review]);
        await End(Status(HttpStatusCode.BadGateway), new WorkItem(WorkKind.Review, 6, 9, "rest", "rest", Worker: "review"));

        Assert.DoesNotContain(Labels.Review, review.Labels);
        Assert.Equal(Stages.InProgress, review.Stage);
        Assert.Equal(new[] { Story, 6 }, _locks.Released);
    }

    [Fact]
    public async Task ALimitedEndingHoldsItsItemAndEveryPassForTheAskedWaitUpToTheCeiling()
    {
        var before = DateTimeOffset.UtcNow;
        await End(Limited(TimeSpan.FromMinutes(3)));

        Assert.True(_loop.BackedOff(Dev()));
        var held = HarnessLoop.HeldFor(_loop.LimitedUntil, before);
        Assert.InRange(held!.Value, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(3.5));

        await End(Limited(TimeSpan.FromMinutes(50)));

        Assert.InRange(HarnessLoop.HeldFor(_loop.LimitedUntil, before)!.Value, HarnessLoop.MaxLimitBackoff, HarnessLoop.MaxLimitBackoff + TimeSpan.FromMinutes(1));
        Assert.Null(HarnessLoop.HeldFor(_loop.LimitedUntil, before + HarnessLoop.MaxLimitBackoff + TimeSpan.FromMinutes(1)));
        Assert.Equal(HarnessLoop.MaxLimitBackoff, HarnessLoop.ProviderWait(Limited(TimeSpan.FromHours(2))));
        Assert.Equal(TimeSpan.FromMinutes(4), HarnessLoop.ProviderWait(Limited(TimeSpan.FromMinutes(4))));
    }

    // A wait already past (a Retry-After of 0, a reset the clock reads as gone) still holds the item.
    [Fact]
    public async Task ALimitThatAsksNoWaitStillHoldsItsItemForTheFloor()
    {
        var before = DateTimeOffset.UtcNow;
        await End(Limited(TimeSpan.Zero));

        Assert.True(_loop.BackedOff(Dev()));
        Assert.InRange(HarnessLoop.HeldFor(_loop.LimitedUntil, before)!.Value, HarnessLoop.MinLimitBackoff, HarnessLoop.MinLimitBackoff + TimeSpan.FromSeconds(30));
        Assert.Equal(HarnessLoop.MinLimitBackoff, HarnessLoop.ProviderWait(Limited(TimeSpan.FromSeconds(30))));
    }

    [Fact]
    public async Task A5xxEndingBacksItsItemOffAsABreakAndHoldsNoPass()
    {
        await End(Status(HttpStatusCode.InternalServerError));

        Assert.True(_loop.BackedOff(Dev()));
        Assert.Null(_loop.LimitedUntil);
        Assert.Null(HarnessLoop.ProviderWait(new InvalidOperationException()));
        Assert.Equal(TimeSpan.FromMinutes(10), HarnessLoop.ProviderWait(Status(HttpStatusCode.InternalServerError)));
    }

    [Fact]
    public async Task TheHistoryAndTheMetricTellAProviderEndingFromABreak()
    {
        using var jobs = new Jobs();

        var limited = await End(Limited(TimeSpan.FromSeconds(2512)));
        var down = await End(Status(HttpStatusCode.BadGateway));
        var broke = await End(new InvalidOperationException("boom"));

        Assert.Equal(HarnessLoop.ProviderResult, limited.Result);
        Assert.Equal("rate limited — 403 GET /repos/acme/app/pulls/287/files, retry in 42m", limited.Outcome);
        Assert.Equal(HarnessLoop.ProviderResult, down.Result);
        Assert.Equal("provider failed — 502 GET /repos/acme/app/pulls?state=closed", down.Outcome);
        Assert.Equal("broke", broke.Result);
        Assert.Equal(new[] { "provider", "provider", "broke" }, jobs.Outcomes);
    }

    // A Gated repository's gate is told apart from the default one's wherever the metric is read.
    [Fact]
    public async Task TheMetricNamesTheRepositoryOfTheJobsPr()
    {
        using var jobs = new Jobs();

        await End(TimedOut());
        await End(TimedOut(), new WorkItem(WorkKind.Gate, Story, 618, "gate", "no gate at this head", PrRepo: "acme/framework", Worker: "verify-pr"));

        Assert.Equal(new[] { "acme/app", "acme/framework" }, jobs.Repositories);
    }

    [Fact]
    public async Task ATimedOutCallEndsAsAProviderFailure()
    {
        using var jobs = new Jobs();

        var first = await End(TimedOut());
        await End(TimedOut());

        Assert.Equal(HarnessLoop.ProviderResult, first.Result);
        Assert.Equal("provider failed — timed out POST /repos/acme/app/statuses/abc", first.Outcome);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.Null(_loop.LimitedUntil);
        Assert.Equal(new[] { "provider", "provider" }, jobs.Outcomes);
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ACallWhoseConnectionIsLostEndsAsAProviderFailure()
    {
        using var jobs = new Jobs();

        var ended = await End(new ProviderTransportException("connection lost POST /repos/acme/app/statuses/abc: The response ended prematurely.", new HttpRequestException()));

        Assert.Equal(HarnessLoop.ProviderResult, ended.Result);
        Assert.Equal("provider failed — connection lost POST /repos/acme/app/statuses/abc", ended.Outcome);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.Equal(new[] { "provider" }, jobs.Outcomes);
    }

    // What a reviewer or an analyst throws once it said on the story that its agent's API ended the seat.
    [Theory]
    [InlineData(null, "did not answer")]
    [InlineData(529, "answered 529")]
    public async Task ASeatItsAgentsApiEndedEndsOnTheProviderAndCountsNothing(int? status, string said)
    {
        using var jobs = new Jobs();
        var story = _board.Add(6, stage: Stages.Analyze, labels: [Labels.Analyzing]);
        var analyze = new WorkItem(WorkKind.Analyze, 6, null, "rest", "rest", Worker: "analyze");

        var first = await End(new AgentApiException(new AgentApiFailure(status), "API Error: Request timed out."), analyze);
        await End(new AgentApiException(new AgentApiFailure(status), "API Error: Request timed out."), analyze);

        Assert.Equal(HarnessLoop.ProviderResult, first.Result);
        Assert.Equal($"provider failed — the agent's API {said}", first.Outcome);
        Assert.Empty(story.Comments);
        Assert.DoesNotContain(Labels.Stalled, story.Labels);
        Assert.DoesNotContain(Labels.Ruling, story.Labels);
        Assert.DoesNotContain(Labels.Analyzing, story.Labels);
        Assert.Equal(Stages.Analyze, story.Stage);
        Assert.True(_loop.BackedOff(analyze));
        Assert.Contains(_logs.Written, l => l.Level == LogLevel.Warning && l.Text.Contains("ended on the provider"));
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.Equal(new[] { "provider", "provider" }, jobs.Outcomes);
    }

    // What a builder throws once it said on the story that its agent's API ended the round: back to Ready, no break.
    [Fact]
    public async Task ARoundItsAgentsApiEndedGoesBackToReadyOnTheProvider()
    {
        using var jobs = new Jobs();

        var first = await End(new AgentApiException(new AgentApiFailure(null), "API Error: Can't reach the API server (EAI_AGAIN)"));
        _board.Cards[Story].Labels.Add(Labels.Claimed);
        await End(new AgentApiException(new AgentApiFailure(null), "API Error: Can't reach the API server (EAI_AGAIN)"));

        Assert.Equal(HarnessLoop.ProviderResult, first.Result);
        Assert.Equal("provider failed — the agent's API did not answer", first.Outcome);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.Equal(0, Broke());
        Assert.Equal(new[] { "provider", "provider" }, jobs.Outcomes);
    }

    public static TheoryData<string> Unanswered => ["timeout", "lost"];

    // The watch's own read of the log store: nothing answers it, or its connection is lost.
    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task AWatchWhoseLogStoreDoesNotAnswerEndsOnTheProvider(string how)
    {
        using var jobs = new Jobs();
        var clients = new WatchTests.Clients(how == "timeout" ? WatchTests.NeverAnswers : WatchTests.ConnectionLost, TimeSpan.FromMilliseconds(200));
        var source = WatchTests.OpenObserve(clients);
        var watch = new WorkItem(WorkKind.Watch, null, null, "watch", "due", Worker: "watch");

        var ended = await Sail(new Searches(watch, source));

        Assert.Equal(HarnessLoop.ProviderResult, ended.Result);
        Assert.StartsWith($"provider failed — {(how == "timeout" ? "timed out" : "connection lost")} POST /api/default/_search", ended.Outcome);
        Assert.Contains(_logs.Written, l => l.Level == LogLevel.Warning && l.Text.Contains("ended on the provider"));
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.True(_loop.BackedOff(watch));
        Assert.Equal(new[] { "provider" }, jobs.Outcomes);
        Assert.Equal(2, clients.Sent);
    }

    [Fact]
    public async Task AJobTheStopCancelsIsStoppedNotBroken()
    {
        using var jobs = new Jobs();
        var job = new Waits(Dev());

        var sailing = Sail(job);
        await job.Started.Task;
        await _loop.StopAsync(CancellationToken.None);
        var stopped = await sailing;

        Assert.Equal(HarnessLoop.StoppedResult, stopped.Result);
        Assert.Equal(0, Broke());
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.DoesNotContain(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Equal(new[] { Story }, _locks.Released);
        Assert.Equal(new[] { HarnessLoop.StoppedResult }, jobs.Outcomes);
    }

    [Fact]
    public async Task AnyOtherEndingStillBreaksAndTheSecondInARowStalls()
    {
        await End(new GitHubException(HttpStatusCode.Forbidden, "403 PATCH /repos/acme/app/issues/5: Resource not accessible by integration"));

        Assert.Equal(1, Broke());
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);

        await End(Status(HttpStatusCode.NotFound));

        Assert.Equal(2, Broke());
        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);

        _board.Add(7, stage: Stages.InProgress, labels: [Labels.Claimed]);
        await End(new InvalidOperationException("boom"), new WorkItem(WorkKind.Dev, 7, null, "rest", "rest", Worker: "dev"));
        await End(new InvalidOperationException("boom"), new WorkItem(WorkKind.Dev, 7, null, "rest", "rest", Worker: "dev"));

        Assert.Contains(Labels.Stalled, _board.Cards[7].Labels);
    }

    // The harness's own lift between two breaks is no fresh start, nor its words a word between them; a hand's is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABreakBeforeALiftCountsOnlyWhenTheLiftIsTheHarnesss(bool own)
    {
        await End(new InvalidOperationException("boom"));
        await _board.Lift(Story, Labels.Unwalkable, by: own ? "harness" : "ana", own: own);

        await End(new InvalidOperationException("boom"));

        Assert.Equal(2, Broke());
        Assert.Equal(own, _board.Cards[Story].Labels.Contains(Labels.Stalled));
    }

    // A job that said it lifts the stall and broke before its ending did: the label is still on, so what it
    // said is taken back and the next lift is a hand's.
    [Fact]
    public async Task ALiftAJobAnnouncedAndNeverMadeIsWithdrawnWhenItEnds()
    {
        await _board.AddLabels(Story, Labels.Stalled);

        await Sail(new Announces(Dev(), _context, _board));

        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Contains(_board.Cards[Story].Comments, c => c.Body.Contains(Markers.LiftWithdrawn(Labels.Stalled)));
        await _board.RemoveLabel(Story, Labels.Stalled);
        Assert.NotNull(await _context.LastLift(Story));
    }

    sealed class Announces(WorkItem item, JobContext jobs, MemoryBoard board) : IJob
    {
        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            await board.Comment(Story, $"Claim.\n\n{Markers.Lifting(Labels.Stalled)}");
            jobs.Announced(item).Add(Labels.Stalled);
            throw new InvalidOperationException("boom");
        }
    }

    // The break that puts `stalled` on says the stall is the machine's; one on a story already stalled does not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondBreakMarksTheStallItPutOnAsTheMachines(bool already)
    {
        if (already) await _board.AddLabels(Story, Labels.Stalled);

        await End(new InvalidOperationException("boom"));
        await End(new InvalidOperationException("boom"));

        Assert.Equal(2, Broke());
        Assert.Equal(already ? 0 : 1, _board.Cards[Story].Comments.Count(c => c.Body.Contains(Markers.BrokeStalled, StringComparison.Ordinal)));
        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);
    }

    // GitHub's answers to a read, the same to every call; each call is counted.
    sealed class GitHubAnswers(HttpStatusCode status, string body, params (string Name, string Value)[] headers) : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            var response = new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body) };
            foreach (var (name, value) in headers) response.Headers.Add(name, value);
            return Task.FromResult(response);
        }
    }

    // The story's stage read through GitHub's board, as a Develop job's first reads are.
    GitHubAnswers StageAnswers(HttpStatusCode status, string body, params (string, string)[] headers)
    {
        var answers = new GitHubAnswers(status, body, headers);
        var gh = new GitHubClient(new HttpClient(answers) { BaseAddress = new Uri("https://api.github.com/") }) { Delay = (_, _) => Task.CompletedTask };
        var board = new GitHubBoard(gh, "acme/app", new GitHubBoardOptions { Repository = "acme/app", Project = 1 });
        _board.StageRead = board.StageOf;
        return answers;
    }

    Task<JobRecord> Develop()
    {
        return Sail(new DevJob(Dev(), _context, _history));
    }

    // What four Develop jobs on one machine read in the same second: GitHub's limit on the token, in a 200.
    [Fact]
    public async Task ADevelopWhoseStageReadGitHubLimitsInA200EndsOnTheProvider()
    {
        using var jobs = new Jobs();
        var answers = StageAnswers(HttpStatusCode.OK, RecordedAnswers.GraphQlLimited);
        var before = DateTimeOffset.UtcNow;

        var first = await Develop();
        _board.Cards[Story].Labels.Add(Labels.Claimed);
        await Develop();

        Assert.Equal(HarnessLoop.ProviderResult, first.Result);
        Assert.Equal("rate limited — GraphQL, retry in 1m", first.Outcome);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.InRange(HarnessLoop.HeldFor(_loop.LimitedUntil, before)!.Value, HarnessLoop.MinLimitBackoff, HarnessLoop.MinLimitBackoff + TimeSpan.FromSeconds(30));
        Assert.Contains(_logs.Written, l => l.Level == LogLevel.Warning && l.Text.Contains("ended on the provider"));
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.Equal(new[] { "provider", "provider" }, jobs.Outcomes);
        Assert.Equal(2, answers.Sent);
    }

    public static TheoryData<HttpStatusCode, string, string, bool> ProviderAnswers => new()
    {
        { HttpStatusCode.OK, RecordedAnswers.GraphQlLimited, "rate limited — GraphQL, retry in 1m", true },
        { HttpStatusCode.OK, """{"data":null,"errors":[{"type":"INTERNAL","message":"Something went wrong."}]}""", "provider failed — GraphQL", false },
        { HttpStatusCode.OK, """{"data":null,"errors":[{"type":"SERVICE_UNAVAILABLE","message":"Unavailable."}]}""", "provider failed — GraphQL", false },
        { HttpStatusCode.OK, """{"data":null,"errors":[{"type":"TIMEOUT","message":"Took too long."}]}""", "provider failed — GraphQL", false },
        { HttpStatusCode.Forbidden, RecordedAnswers.SecondaryLimit, "rate limited — 403 POST /graphql, retry in 1m", true },
        { HttpStatusCode.TooManyRequests, "{}", "rate limited — 429 POST /graphql, retry in 1m", true },
    };

    // GitHub's limit or its own failure, however it answers: nothing said, nothing counted, the story
    // back to Ready; a limit holds the passes too.
    [Theory]
    [MemberData(nameof(ProviderAnswers))]
    public async Task GitHubsLimitOrFailureEndsTheJobOnTheProvider(HttpStatusCode status, string body, string outcome, bool limited)
    {
        StageAnswers(status, body);

        var ended = await Develop();

        Assert.Equal(HarnessLoop.ProviderResult, ended.Result);
        Assert.Equal(outcome, ended.Outcome);
        Assert.Equal(0, Broke());
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.Equal(limited, _loop.LimitedUntil is not null);
        Assert.DoesNotContain(_logs.Written, l => l.Level == LogLevel.Error);
    }

    // A limit with no calls left is held until GitHub's reset.
    [Fact]
    public async Task ALimitInA200WithNoCallsLeftHoldsUntilTheReset()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(5);
        StageAnswers(HttpStatusCode.OK, RecordedAnswers.GraphQlLimited, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var before = DateTimeOffset.UtcNow;

        var ended = await Develop();

        Assert.Equal("rate limited — GraphQL, retry in 5m", ended.Outcome);
        Assert.InRange(HarnessLoop.HeldFor(_loop.LimitedUntil, before)!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.5));
    }

    public static TheoryData<HttpStatusCode, string> Answers403AndErrors => new()
    {
        { HttpStatusCode.OK, """{"errors":[{"type":"NOT_FOUND","message":"Could not resolve to an Issue."}]}""" },
        { HttpStatusCode.OK, """{"errors":[{"type":"FORBIDDEN","message":"Resource not accessible."}]}""" },
        { HttpStatusCode.OK, """{"errors":[{"type":"INSUFFICIENT_SCOPES","message":"Needs read:project."}]}""" },
        { HttpStatusCode.OK, """{"errors":[{"type":"UNPROCESSABLE","message":"No."}]}""" },
        { HttpStatusCode.OK, """{"errors":[{"message":"No type."}]}""" },
        { HttpStatusCode.OK, """{"errors":[{"type":"SOMETHING_NEW","message":"Unread."}]}""" },
        { HttpStatusCode.Forbidden, """{"message":"Resource not accessible by integration"}""" },
    };

    // Any other GraphQL errors answer, and a 403 that is no limit, is the story's: said, and the second stalls.
    [Theory]
    [MemberData(nameof(Answers403AndErrors))]
    public async Task AnyOtherGitHubAnswerStillBreaksAndTheSecondInARowStalls(HttpStatusCode status, string body)
    {
        StageAnswers(status, body);

        var first = await Develop();

        Assert.Equal("broke", first.Result);
        Assert.Equal(1, Broke());
        Assert.Contains(_logs.Written, l => l.Level == LogLevel.Error && l.Text.EndsWith(" failed", StringComparison.Ordinal));

        _board.Cards[Story].Labels.Add(Labels.Claimed);
        await Develop();

        Assert.Equal(2, Broke());
        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);
    }

    // A break the provider answered carries its status, the calls left and what a 2xx named beside the
    // template, as a failed pass's record does; GitHub's text never reaches the store.
    [Theory]
    [InlineData(HttpStatusCode.OK, """{"errors":[{"type":"NOT_FOUND","message":"Could not resolve to an Issue with the number of 5."}]}""", null, "Could not resolve")]
    [InlineData(HttpStatusCode.Forbidden, """{"message":"Resource not accessible by integration"}""", "4321", "Resource not accessible")]
    public async Task ABreakTheProviderAnsweredCarriesItsAnswerBesideTheTemplate(HttpStatusCode status, string body, string? remaining, string githubs)
    {
        var answers = new GitHubAnswers(status, body, remaining is null ? [] : [("x-ratelimit-remaining", remaining)]);
        var gh = new GitHubClient(new HttpClient(answers) { BaseAddress = new Uri("https://api.github.com/") }) { Delay = (_, _) => Task.CompletedTask };
        var e = await Assert.ThrowsAsync<GitHubException>(() => new GitHubBoard(gh, "acme/app", new GitHubBoardOptions { Repository = "acme/app", Project = 1 }).StageOf(Story));
        var records = new Records();
        using (var factory = LoggerFactory.Create(logging => logging.AddOpenTelemetry(telemetry =>
        {
            telemetry.AddProcessor(new LogScrubber());
            telemetry.AddProcessor(records);
        })))
        {
            HarnessLoop.LogBreak(factory.CreateLogger<HarnessLoop>(), e, Dev());
        }

        var record = Assert.Single(records.Seen);
        Assert.Equal(HarnessLoop.BrokeTemplate, record.Body);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal((int)status, record.Tag("ProviderStatus"));
        Assert.Equal(remaining is null ? null : long.Parse(remaining, System.Globalization.CultureInfo.InvariantCulture), record.Tag("RateLimitRemaining"));
        Assert.Equal(typeof(GitHubException).FullName, record.Tag("exception.type"));
        if (status == HttpStatusCode.OK)
        {
            Assert.Equal(GraphQlFailure.Errors, record.Tag(nameof(GraphQlFailure)));
            Assert.Equal(GraphQlErrorType.NOT_FOUND, record.Tag(nameof(GraphQlErrorType)));
            Assert.Equal(GraphQlMessage.Unrecognized, record.Tag(nameof(GraphQlMessage)));
        }
        else
        {
            Assert.Null(record.Tag(nameof(GraphQlFailure)));
        }
        Assert.DoesNotContain(githubs, record.Flattened, StringComparison.Ordinal);
    }

    // LogRecord instances are pooled: what a test keeps is what it read on the way out.
    sealed record Seen(string? Body, LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> Attributes, string Flattened)
    {
        public object? Tag(string key)
        {
            return Attributes.FirstOrDefault(a => a.Key == key).Value;
        }
    }

    sealed class Records : OpenTelemetry.BaseProcessor<OpenTelemetry.Logs.LogRecord>
    {
        public List<Seen> Seen { get; } = [];

        public override void OnEnd(OpenTelemetry.Logs.LogRecord data)
        {
            var attributes = (data.Attributes ?? []).ToList();
            var flattened = string.Join('|', attributes.Select(a => $"{a.Key}={a.Value}").Append(data.Body).Append(data.FormattedMessage));
            Seen.Add(new Seen(data.Body, data.LogLevel, attributes, flattened));
        }
    }

    static WorkspaceFault Fetch()
    {
        return new WorkspaceFault("fetch", new InvalidOperationException("git fetch --prune exited 1: error: cannot update the ref 'refs/remotes/origin/story/nsail-3700': unable to append to './logs/refs/remotes/origin/story/nsail-3700': Permission denied"));
    }

    [Fact]
    public async Task AWorkspaceFaultSaysNothingAndNeverStalls()
    {
        await End(Fetch());
        await End(Fetch());
        await End(Fetch());

        Assert.Empty(_board.Cards[Story].Comments);
        Assert.Equal(0, Broke());
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
    }

    [Fact]
    public async Task AWorkspaceFaultPutsTheStoryBackAsABreakDoes()
    {
        await End(Fetch());

        Assert.DoesNotContain(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Equal(new[] { Story }, _locks.Released);
    }

    [Fact]
    public async Task AWorkspaceFaultBacksOffTheWorkerNotTheStory()
    {
        await End(Fetch());

        Assert.True(_loop.BackedOff(Dev()));
        Assert.True(_loop.BackedOff(new WorkItem(WorkKind.Dev, 8, null, "rest", "rest", Worker: "dev")));
        Assert.False(_loop.BackedOff(new WorkItem(WorkKind.Dev, 8, null, "rest", "rest", Worker: "fixer")));
        Assert.False(_loop.BackedOff(new WorkItem(WorkKind.Qa, Story, null, "rest", "rest", Worker: "qa")));
    }

    [Fact]
    public async Task AWorkspaceFaultIsLoggedOnce()
    {
        await End(Fetch());
        await End(Fetch(), new WorkItem(WorkKind.Dev, 8, null, "rest", "rest", Worker: "dev"));

        var error = Assert.Single(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.Contains("dev", error.Text);
        Assert.Contains("box", error.Text);
        Assert.Contains("fetch", error.Text);
        Assert.Empty(_board.Cards[Story].Comments);
    }

    [Fact]
    public async Task TheHistoryAndTheMetricTellAMachineEndingFromABreak()
    {
        using var jobs = new Jobs();

        var machine = await End(Fetch());
        var broke = await End(new InvalidOperationException("boom"));

        Assert.Equal(HarnessLoop.MachineResult, machine.Result);
        Assert.Equal("machine fault — fetch", machine.Outcome);
        Assert.Equal("broke", broke.Result);
        Assert.Equal(new[] { "machine", "broke" }, jobs.Outcomes);
    }

    [Fact]
    public async Task AWorkspaceFaultWithNoStoryBacksOffItsWorker()
    {
        var release = new WorkItem(WorkKind.Release, null, null, "rest", "rest", Worker: "release", ProductName: "optical");

        var ended = await End(Fetch(), release);

        Assert.Equal(HarnessLoop.MachineResult, ended.Result);
        Assert.True(_loop.BackedOff(new WorkItem(WorkKind.Release, null, null, "rest", "rest", Worker: "release", ProductName: "therapy")));
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.Empty(_locks.Released);
    }

    static WorkItem Gate()
    {
        return new WorkItem(WorkKind.Gate, Story, 9, "rest", "rest", Worker: "gate");
    }

    static GateJob.MachineSaturated Saturated()
    {
        return new GateJob.MachineSaturated("it passed the 30 min while the machine was saturated: memory full avg60 23.4 ≥ 10", "memory full avg60 23.4 ≥ 10");
    }

    [Fact]
    public async Task ASaturatedGateEndsAsTheMachinesAndNeverStalls()
    {
        using var jobs = new Jobs();

        var first = await End(Saturated(), Gate());
        await End(Saturated(), Gate());

        Assert.Equal(HarnessLoop.MachineResult, first.Result);
        Assert.Equal("machine saturated — memory full avg60 23.4 ≥ 10", first.Outcome);
        Assert.Equal(new[] { "machine", "machine" }, jobs.Outcomes);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        // A gate holds no lock label and its story has a PR: as a break, it only releases the story's lock.
        Assert.Equal(Stages.InProgress, _board.Cards[Story].Stage);
        Assert.Equal(new[] { Story, Story }, _locks.Released);
        Assert.True(_loop.BackedOff(Gate()));
    }

    [Fact]
    public async Task ASaturatedGateIsLoggedOnceNamingTheMachineThePrAndTheReading()
    {
        await End(Saturated(), Gate());

        var error = Assert.Single(_logs.Written, l => l.Level == LogLevel.Error);
        Assert.Contains("box", error.Text);
        Assert.Contains("#9", error.Text);
        Assert.Contains("memory full avg60 23.4 ≥ 10", error.Text);
        Assert.DoesNotContain(_logs.Written, l => l.Text.Contains("failed", StringComparison.Ordinal));
    }

    static SharedStepException Shared(Func<Task> probe)
    {
        return new SharedStepException("the mirror fetch", "unable to append reflog: Permission denied", probe, new InvalidOperationException("unable to append reflog: Permission denied"));
    }

    [Fact]
    public async Task AFailedSharedStepPausesTheHarnessAndLabelsNothing()
    {
        var first = await End(Shared(() => Task.CompletedTask));
        await End(Shared(() => Task.CompletedTask));

        Assert.Equal(HarnessLoop.SharedResult, first.Result);
        Assert.Equal(0, Broke());
        Assert.Contains("the mirror fetch failed", _loop.Paused, StringComparison.Ordinal);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.DoesNotContain(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
    }

    // jobs.json's write lands on /dev/full, which refuses every write as a full disk does (ENOSPC).
    // The story waits in Ready, as a pass finds one it would start.
    string FullDisk()
    {
        _board.Cards[Story].Stage = Stages.Ready;
        _board.Cards[Story].Labels.Clear();
        var tmp = Path.Combine(_root, "history", "jobs.json.tmp");
        File.Delete(tmp);
        File.CreateSymbolicLink(tmp, "/dev/full");
        return tmp;
    }

    [FactWithDevFull]
    public async Task AWorkRootThatRefusesTheStartsWritePausesTheHarnessOnceAndSaysNothingOnTheStory()
    {
        FullDisk();
        var free = _workspace.Free().Free.Count;

        Assert.Null(await _loop.Start(Dev(), CancellationToken.None));

        Assert.StartsWith($"{HarnessLoop.WorkRootWrite} failed: No space left on device", _loop.Paused, StringComparison.Ordinal);
        Assert.Equal(new[] { Story }, _locks.Released);
        Assert.Equal(free, _workspace.Free().Free.Count);
        Assert.Empty(_history.Jobs());
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Empty(_board.Cards[Story].Labels);

        FullDisk();
        await _loop.LiftSharedPause();
        Assert.NotNull(_loop.Paused);

        File.Delete(Path.Combine(_root, "history", "jobs.json.tmp"));
        await _loop.LiftSharedPause();
        Assert.Null(_loop.Paused);
    }

    [FactWithDevFull]
    public async Task AHandsPauseIsNotLiftedByTheWorkRootTakingWritesAgain()
    {
        _loop.Pause("a hand");
        FullDisk();
        await _loop.Start(Dev(), CancellationToken.None);
        File.Delete(Path.Combine(_root, "history", "jobs.json.tmp"));
        await _loop.LiftSharedPause();

        Assert.Equal("a hand", _loop.Paused);
    }

    static IOException FullDiskFault()
    {
        return new IOException("No space left on device : '/w/slots/slot-1/.voyage/story.md'");
    }

    // A disk that refused a read or a write, or a git command that failed, is the machine's: said once in its log with
    // what failed, nothing on the story, and the item waits the back-off.
    [Theory]
    [InlineData(WorkKind.Gate, true)]
    [InlineData(WorkKind.Dev, false)]
    public async Task TwoFaultsOfTheMachineInARowSayNothingOnTheStoryAndStallNothing(WorkKind kind, bool disk)
    {
        Exception fault = disk ? FullDiskFault() : new GitFault("git checkout -q: fatal: unable to write new index file");
        var item = new WorkItem(kind, Story, kind is WorkKind.Gate ? 9 : null, "rest", "rest", Worker: "w");

        var first = await End(fault, item);
        var error = Assert.Single(_logs.Written, l => l.Level == LogLevel.Error).Text;
        await End(fault, item);

        Assert.Equal(HarnessLoop.MachineResult, first.Result);
        Assert.Equal($"machine fault — {fault.Message}", first.Outcome);
        Assert.Contains(fault.Message, error, StringComparison.Ordinal);
        Assert.Equal(0, Broke());
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.True(_loop.BackedOff(item));
    }

    [FactWithDevFull]
    public async Task AWriteAFullDiskRefusesIsTheMachines()
    {
        var fault = await Assert.ThrowsAnyAsync<IOException>(() => File.WriteAllTextAsync("/dev/full", "x"));

        Assert.Same(JobEnding.MachineFailed, JobEnding.Of(fault, stopping: false, lost: false, byHand: false));
    }

    [Fact]
    public async Task AGitCommandThatFailsIsTheMachines()
    {
        foreach (var fails in new Func<Task>[] { () => Shell.Git(_root, "rev-parse", "nothing^{commit}"), () => Shell.GitOut(_root, "rev-parse", "nothing^{commit}") })
        {
            var fault = await Assert.ThrowsAnyAsync<InvalidOperationException>(fails);
            Assert.Same(JobEnding.MachineFailed, JobEnding.Of(fault, stopping: false, lost: false, byHand: false));
        }
    }

    // What derives from a disk's failure and is not one: a file that is not there, a connection that dropped.
    [Fact]
    public void AFileThatIsNotThereAndADroppedConnectionAreNoFaultOfTheDisk()
    {
        foreach (var e in new Exception[] { new FileNotFoundException("no solution"), new DirectoryNotFoundException("no folder"), new IOException("reset", new System.Net.Sockets.SocketException(104)) })
        {
            Assert.Same(JobEnding.Broke, JobEnding.Of(e, stopping: false, lost: false, byHand: false));
        }
    }

    // A fault of the machine between two breaks neither counts nor starts them over.
    [Fact]
    public async Task AFaultOfTheMachineBetweenTwoBreaksLeavesThemInARow()
    {
        await End(new InvalidOperationException("boom"));
        await End(FullDiskFault());
        await End(new InvalidOperationException("boom"));

        Assert.Equal(2, Broke());
        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);
    }

    [Fact]
    public async Task AStorysOwnDoubleBreakStillStallsBesideASharedFailure()
    {
        await End(Shared(() => Task.CompletedTask));
        await End(new InvalidOperationException("boom"));
        await End(new InvalidOperationException("boom"));

        Assert.Contains(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(2, Broke());
    }

    [Fact]
    public async Task TheSharedPauseLiftsByItselfOnTheFirstPassTheStepSucceeds()
    {
        var fails = true;
        await End(Shared(() => fails ? throw new InvalidOperationException("still") : Task.CompletedTask));

        await _loop.LiftSharedPause();
        Assert.NotNull(_loop.Paused);

        fails = false;
        await _loop.LiftSharedPause();
        Assert.Null(_loop.Paused);
    }

    [Fact]
    public async Task AHandsPauseIsNotLiftedByTheSharedStepPassing()
    {
        _loop.Pause("a hand");
        await End(Shared(() => Task.CompletedTask));
        await _loop.LiftSharedPause();

        Assert.Equal("a hand", _loop.Paused);
    }

    [Fact]
    public async Task ASharedPauseIsNotLiftedWhileARestartDrains()
    {
        await End(Shared(() => Task.CompletedTask));
        _loop.Restart("a deploy");
        Environment.ExitCode = 0;
        await _loop.LiftSharedPause();

        Assert.NotNull(_loop.Paused);
    }

    [Fact]
    public async Task ARestartAskedUnderAHandsPauseShowsByWhenItRestartsAndThePauseStaysTheHands()
    {
        var job = new Ends(Dev());
        var running = new RunningJob("job-held", job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job-held.log"));
        Running()[running.Id] = running;
        var sailing = _loop.Sail(job, running);
        _loop.Pause("a hand");
        Assert.Null(_loop.RestartsBy);

        _loop.Restart("a deploy");

        Assert.Equal("a hand", _loop.Paused);
        Assert.Equal(running.Started + TimeSpan.FromMinutes(10), _loop.RestartsBy);

        // A hand's bound before the drain's end is when it restarts.
        _loop.Restart("a deploy", TimeSpan.FromMinutes(1));

        Assert.Equal("a hand", _loop.Paused);
        Assert.InRange(_loop.RestartsBy!.Value, running.Started + TimeSpan.FromMinutes(1), running.Started + TimeSpan.FromMinutes(2));

        job.Done.SetResult();
        await sailing;
        Environment.ExitCode = 0;
    }

    [Fact]
    public async Task AResumeDuringARestartsDrainLeavesTheRestartStanding()
    {
        var job = new Ends(Dev());
        var running = new RunningJob("job-held", job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job-held.log"));
        Running()[running.Id] = running;
        var sailing = _loop.Sail(job, running);
        _loop.Pause("a hand");
        _loop.Restart("a deploy");
        _loop.Resume();

        Assert.StartsWith("restart: a deploy — draining until ", _loop.Paused);
        Assert.Equal(0, _lifetime.Stops);

        job.Done.SetResult();
        await sailing;
        Assert.Equal(1, _lifetime.Stops);
        Assert.Equal(75, Environment.ExitCode);
        Environment.ExitCode = 0;
    }

    [Fact]
    public async Task AResumeDuringARestartsDrainLiftsTheSharedPauseToTheRestarts()
    {
        var job = new Ends(Dev());
        var running = new RunningJob("job-held", job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job-held.log"));
        Running()[running.Id] = running;
        var sailing = _loop.Sail(job, running);
        await End(Shared(() => Task.CompletedTask));
        _loop.Restart("a deploy");
        _loop.Resume();

        Assert.StartsWith("restart: a deploy — draining until ", _loop.Paused);
        job.Done.SetResult();
        await sailing;
        Assert.Equal(1, _lifetime.Stops);
        Environment.ExitCode = 0;
    }

    [Fact]
    public void AResumeWithNoRestartLiftsEveryPause()
    {
        _loop.Pause("a hand");
        _loop.Resume();

        Assert.Null(_loop.Paused);
        Assert.Equal(0, _lifetime.Stops);
    }

    async Task<(Task<JobRecord> Ended, string Id)> Running(Waits job)
    {
        var id = $"job-{Guid.NewGuid():N}";
        var running = new RunningJob(id, job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, $"{id}.log"));
        Running()[id] = running;
        var ended = Task.Run(async () =>
        {
            await _loop.Sail(job, running);
            return _history.Jobs().Last(j => j.Id == id && j.Ended is not null);
        });
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return (ended, id);
    }

    // No pass runs while the beats go by, as when the code host or a long plan holds one: the running
    // job's lock is renewed on the loop's own beat, never three beats apart, so it never lapses.
    [Fact]
    public async Task ARunningJobsLockIsRenewedOnItsOwnBeatWhileNoPassRuns()
    {
        var (ended, id) = await Running(new Waits(Dev()));
        using var keeping = new CancellationTokenSource();
        var keeper = _loop.KeepLocks(keeping.Token);

        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (_locks.RenewedNow.Count < 5 && DateTimeOffset.UtcNow < until) await Task.Delay(20);
        await keeping.CancelAsync();
        await keeper;

        var renewed = _locks.RenewedNow;
        Assert.True(renewed.Count >= 5);
        Assert.All(renewed, r => Assert.Equal(($"{Story}", "box", id), (r.Lock, r.Holder.Machine, r.Holder.Job)));
        var gaps = renewed.Zip(renewed.Skip(1), (a, b) => b.Holder.At - a.Holder.At);
        Assert.All(gaps, g => Assert.True(g < Beat * (Markers.ClaimLapse / Markers.ClaimBeat), $"{g.TotalMilliseconds:F0} ms between renewals"));
        Assert.Contains(id, Running().Keys);
        Assert.True(_loop.Stop(id));
        await ended.WaitAsync(TimeSpan.FromSeconds(30));
    }

    // A beat that finds the story's lock another harness's stops the job, and the job writes nothing
    // after: no comment, no label off, no stage, no lock let go. The story is that harness's now.
    [Fact]
    public async Task ARenewalThatFindsAnotherHolderStopsTheJobAndNothingOfItReachesTheBoardOrTheLocks()
    {
        var (ended, id) = await Running(new Waits(Dev()));
        _locks.Renews = false;
        using var keeping = new CancellationTokenSource();
        var keeper = _loop.KeepLocks(keeping.Token);

        var record = await ended.WaitAsync(TimeSpan.FromSeconds(30));
        await keeping.CancelAsync();
        await keeper;

        Assert.Equal(HarnessLoop.StoppedResult, record.Result);
        Assert.Equal(HarnessLoop.LostOutcome, record.Outcome);
        Assert.Empty(_board.Cards[Story].Comments);
        Assert.Contains(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.InProgress, _board.Cards[Story].Stage);
        Assert.Empty(_locks.Released);
        Assert.DoesNotContain(id, Running().Keys);
        Assert.False(_context.Lost(Dev()));
        Assert.Contains(_logs.Written, w => w.Level == LogLevel.Warning && w.Text.Contains("its lock went to another harness — the job stops and writes nothing more", StringComparison.Ordinal));
    }

    // A job that lost its lock and returned anyway takes none of its ending's actions on the board.
    [Fact]
    public async Task AJobThatLostItsLockAndEndedAnywayTakesNoneOfItsEndingsActions()
    {
        var job = new Ends(Dev());
        var running = new RunningJob("job-lost", job.Item, 1, DateTimeOffset.UtcNow, Path.Combine(_root, "job-lost.log"));
        Running()[running.Id] = running;
        var sailing = _loop.Sail(job, running);
        _locks.Renews = false;
        using var keeping = new CancellationTokenSource();
        var keeper = _loop.KeepLocks(keeping.Token);
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (!_context.Lost(job.Item) && DateTimeOffset.UtcNow < until) await Task.Delay(20);

        job.Done.SetResult();
        await sailing;
        await keeping.CancelAsync();
        await keeper;

        var record = _history.Jobs().Last(j => j.Id == running.Id);
        Assert.Equal(HarnessLoop.StoppedResult, record.Result);
        Assert.Contains(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.InProgress, _board.Cards[Story].Stage);
        Assert.Empty(_locks.Released);
    }

    // A hand's stop of a Dev: released as any stop is, its record and one comment say who, when and why, and the
    // story keeps `hand` so no harness takes it again. Nothing is counted; every other job runs on.
    [Fact]
    public async Task AHandStopsOneDevJobAndItsStoryWaitsForTheHandWithWhoAndWhySaid()
    {
        var other = await Running(new Waits(new WorkItem(WorkKind.Dev, 7, null, "rest", "rest", Worker: "dev")));
        _board.Add(7, stage: Stages.InProgress, labels: [Labels.Claimed]);
        var (ended, id) = await Running(new Waits(Dev()));

        Assert.True(_loop.Stop(id, "emma", "ya lo terminó una mano"));
        var record = await ended.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HarnessLoop.StoppedResult, record.Result);
        Assert.Matches(@"^stopped by emma at \d\d:\d\d UTC: ya lo terminó una mano$", record.Outcome);
        var comment = Assert.Single(_board.Cards[Story].Comments);
        Assert.Matches(@"^emma stopped the harness's dev job on box at \d\d:\d\d UTC: ya lo terminó una mano\. ", comment.Body);
        Assert.DoesNotContain(Markers.Broke, comment.Body);
        Assert.Contains(Labels.Hand, _board.Cards[Story].Labels);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.DoesNotContain(Labels.Claimed, _board.Cards[Story].Labels);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Equal(new[] { Story }, _locks.Released);
        Assert.Contains(Labels.Hand, Planner.Holds);
        Assert.False(_loop.Stop(id));
        Assert.False(_loop.Stop("no-such-job"));
        Assert.Contains(other.Id, Running().Keys);
        Assert.False(other.Ended.IsCompleted);
        Assert.Empty(_board.Cards[7].Comments);
        Assert.True(_loop.Stop(other.Id));
        await other.Ended.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AHandStopsAGateJobAndItsStoryWaitsForTheHandWithNoWhySaidAsAHand()
    {
        var (ended, id) = await Running(new Waits(new WorkItem(WorkKind.Gate, Story, 9, "gate", "no gate at this head", Worker: "verify-pr")));

        Assert.True(_loop.Stop(id));
        var record = await ended.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HarnessLoop.StoppedResult, record.Result);
        Assert.Matches(@"^stopped by a hand at \d\d:\d\d UTC$", record.Outcome);
        var comment = Assert.Single(_board.Cards[Story].Comments);
        Assert.Matches(@"^a hand stopped the harness's gate job on box at \d\d:\d\d UTC\. ", comment.Body);
        Assert.Contains(Labels.Hand, _board.Cards[Story].Labels);
        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(new[] { Story }, _locks.Released);
    }

    [Fact]
    public async Task AHandStopsAJobWithNoStoryAndNoBoardIsTouched()
    {
        var (ended, id) = await Running(new Waits(new WorkItem(WorkKind.Release, null, null, "manual", "by hand", ProductName: "shop")));

        Assert.True(_loop.Stop(id, "emma"));
        var record = await ended.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HarnessLoop.StoppedResult, record.Result);
        Assert.Matches(@"^stopped by emma at \d\d:\d\d UTC$", record.Outcome);
        Assert.All(_board.Cards.Values, c => Assert.Empty(c.Comments));
        Assert.All(_board.Cards.Values, c => Assert.DoesNotContain(Labels.Hand, c.Labels));
    }

    // StopJob's By and Why reach the record; an empty By is "a hand", and an id not running is not found.
    [Fact]
    public async Task StopJobsByAndWhyReachTheRecord()
    {
        var handler = new HarnessHandler(_loop, new HarnessOptions(), null!, null!, null!, null!, null!, null!, null!, null!, null!);
        var (ended, id) = await Running(new Waits(Dev()));

        await handler.Handle(new StopJob { Id = id, By = " ", Why = "ya lo terminó una mano" });
        var record = await ended.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Matches(@"^stopped by a hand at \d\d:\d\d UTC: ya lo terminó una mano$", record.Outcome);
        await Assert.ThrowsAsync<NSail.Problems.BusinessException>(() => handler.Handle(new StopJob { Id = id, By = "emma" }));
    }

    // A QA walk's hold is when the planner walks the story again, a quiet ending's included: not sooner nor
    // at the next cut. It holds the walk alone, the story's other work runs, and it goes once the board shows the story
    // out of the walks.
    [Fact]
    public async Task AQaWalksHoldIsWhenItsStoryIsWalkedAgainAndHoldsNothingElse()
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");
        var analyze = new WorkItem(WorkKind.Analyze, 7, null, "rest", "rest");
        var again = (ConcurrentDictionary<int, DateTimeOffset>)typeof(HarnessLoop).GetField("_walkAgain", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_loop)!;
        var hold = DateTimeOffset.UtcNow.AddHours(20);

        await Sail(new Answers(walk, new JobOutcome("walked: Doubt", Event: "Doubt", Report: "Meta has not answered.", HeldUntil: hold)));

        Assert.True(_loop.WalksLater(walk));
        Assert.Equal(hold, again[7]);
        Assert.False(_loop.BackedOff(analyze));
        Assert.False(_loop.WalksLater(analyze));
        Assert.Contains(_board.Cards[7].Comments, c => c.Body.Contains(WorkerTypes.QaDoubtMarker, StringComparison.Ordinal));

        await Sail(new Answers(walk, new JobOutcome("held by a doubt", Idle: true, HeldUntil: hold.AddHours(1))));

        Assert.Equal(hold.AddHours(1), again[7]);

        _loop.Unwalked([Card(7, Stages.Released)]);
        Assert.True(_loop.WalksLater(walk));
        _loop.Unwalked([Card(7, Stages.Released, Labels.Hand)]);
        Assert.False(_loop.WalksLater(walk));
    }

    static Issue Card(int n, string stage, params string[] labels)
    {
        return new Issue(n, "t", labels.ToHashSet(), stage, 0, [], -1, true, 0, 0);
    }

    // A pass plans no walk of a story walked, locked, or whose Test worker's conditions do not hold: the clock a
    // doubted walk left stays while the board shows it waiting, its lock label included.
    [Fact]
    public async Task ADoubtedWalksRecheckStaysWhileTheBoardShowsItsStoryWaiting()
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");

        await Sail(new Answers(walk, new JobOutcome("walked: Doubt", Event: "Doubt", Report: "The tenant did not answer.")));
        _loop.Unwalked([Card(7, Stages.Released)]);
        _loop.Unwalked([Card(7, Stages.Qa, Labels.Walking)]);

        Assert.True(_loop.WalksLater(walk));
    }

    // Moved out of the walks, or held by a hand, the story walks at once when it comes back.
    [Theory]
    [InlineData(Stages.Ready, null)]
    [InlineData(Stages.Released, Labels.Unwalkable)]
    public async Task ADoubtedWalksRecheckGoesWhenTheBoardShowsItsStoryOutOfTheWalks(string stage, string? hold)
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");

        await Sail(new Answers(walk, new JobOutcome("walked: Doubt", Event: "Doubt", Report: "The tenant did not answer.")));
        _loop.Unwalked([hold is null ? Card(7, stage) : Card(7, stage, hold)]);

        Assert.False(_loop.WalksLater(walk));
    }

    // A walk that started and ended NotLive (a worker's own command, which no pass reads for; a tenant the pass
    // read live and the job behind) is not started again on the next pass. A pass that reads the tenant on a
    // build that lacks the story holds the walk itself: the clock goes, and the walk is planned the pass the tenant takes the build.
    [Fact]
    public async Task ANotLiveWalkWaitsUntilAPassHoldsItOnWhatItsTenantSaid()
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest", Worker: "test");
        var plan = new Plan([walk], [], []);
        (Issue, string)[] walks = [(Card(7, Stages.Released), "test")];

        await Sail(new Answers(walk, new JobOutcome("walked: NotLive", Event: "NotLive", Report: "")));
        Assert.True(_loop.WalksLater(walk));

        Assert.Equal([walk], _loop.HoldWalks(plan, walks, LiveBuilds.Read.None).Items);
        Assert.True(_loop.WalksLater(walk));

        Assert.Empty(_loop.HoldWalks(plan, walks, new LiveBuilds.Read(new HashSet<int> { 7 }, new HashSet<int>(), [], [])).Items);
        Assert.True(_loop.WalksLater(walk));

        Assert.Empty(_loop.HoldWalks(plan, walks, new LiveBuilds.Read(new HashSet<int> { 7 }, new HashSet<int> { 7 }, [], [])).Items);
        Assert.False(_loop.WalksLater(walk));
    }

    // A pass reads for the seated walk alone: the story's scripted one stays planned, and waits its hour.
    [Fact]
    public async Task ANotLiveScriptsClockOutlastsAPassThatHoldsOnlyTheStorysSeatedWalk()
    {
        _board.Add(7, stage: Stages.Released);
        var seated = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest", Worker: "test");
        var script = seated with { Worker = "script" };

        await Sail(new Answers(script, new JobOutcome("walked: NotLive", Event: "NotLive", Report: "")));
        var held = _loop.HoldWalks(new Plan([seated, script], [], []), [(Card(7, Stages.Released), "test")], new LiveBuilds.Read(new HashSet<int> { 7 }, new HashSet<int> { 7 }, [], []));

        Assert.Equal([script], held.Items);
        Assert.True(_loop.WalksLater(script));
    }

    [Theory]
    [InlineData(Stages.Released, null, true)]
    [InlineData(Stages.Qa, Labels.Walking, true)]
    [InlineData(Stages.Ready, null, false)]
    [InlineData(Stages.Released, Labels.Unwalkable, false)]
    public async Task ANotLiveWalksClockGoesOnlyWhenTheBoardShowsItsStoryOutOfTheWalks(string stage, string? hold, bool waits)
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");

        await Sail(new Answers(walk, new JobOutcome("walked: NotLive", Event: "NotLive", Report: "")));
        _loop.Unwalked([hold is null ? Card(7, stage) : Card(7, stage, hold)]);

        Assert.Equal(waits, _loop.WalksLater(walk));
    }

    // K2: a doubt's hold is the doubt's, whatever a pass reads of the tenant.
    [Fact]
    public async Task ADoubtsHoldOutlastsAPassThatReadsItsTenantBehind()
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest", Worker: "test");

        await Sail(new Answers(walk, new JobOutcome("walked: Doubt", Event: "Doubt", Report: "The tenant did not answer.")));
        _loop.HoldWalks(new Plan([walk], [], []), [(Card(7, Stages.Released), "test")], new LiveBuilds.Read(new HashSet<int> { 7 }, new HashSet<int> { 7 }, [], []));

        Assert.True(_loop.WalksLater(walk));
    }

    // A release's job that ended with nothing to do rests on this machine, and the plan is asked with its
    // item: the release, first in line and in its cut, is not planned again while its job rests, and the
    // next one starts instead of waiting behind it pass after pass.
    [Fact]
    public async Task AReleaseWhoseJobEndedWithNothingToDoIsNotPlannedAgainWhileItRests()
    {
        var now = DateTimeOffset.UtcNow;
        var board = new Fixture().At(now).Planned("shop/v1.3", now.AddDays(-3)).Planned("clinic/v2.0", now.AddDays(3))
            .Story(3, "Merged", "area:shop").Wears(3, "shop/v1.3").Story(7, "In-Progress", "release,area:shop", title: "Shop 1.3", quiet: TimeSpan.FromHours(1)).Wears(7, "shop/v1.3")
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0").Build();
        var options = new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(SampleWorkers.Options) };
        _board.Add(7, stage: Stages.InProgress);

        List<WorkItem> Cuts()
        {
            return [.. WorkerPlanner.Make(board, SampleWorkers.Workers, options, (w, item) => _loop.May(w, item, SampleWorkers.Options, [])).Items.Where(i => i.Kind == WorkKind.Release)];
        }

        var first = Assert.Single(Cuts());
        await Sail(new Answers(first, new JobOutcome("the suite is already red at 0123abcd — waits for a new head", Idle: true)));
        var next = Assert.Single(Cuts());

        Assert.Equal((7, 9), (first.Story, next.Story));
        Assert.True(_loop.BackedOff(first));
    }

    // A walk the quota wall stopped, or one that found its story moved, walked nothing: the story is not held
    // as walked until the next cut, and takes no recheck clock either. A verdict still holds it.
    [Fact]
    public async Task AWalkThatEndedWithoutWalkingIsNotHeldAsWalked()
    {
        _board.Add(7, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");

        await Sail(new Answers(walk, new JobOutcome("walk stopped at the quota wall", DateTimeOffset.UtcNow.AddMinutes(-1))));
        await Sail(new Answers(walk, new JobOutcome("in Ready now — not walked", Idle: true)));

        Assert.False(_loop.WalkedSinceCut(walk, null));
        Assert.False(_loop.WalksLater(walk));

        await Sail(new Answers(walk, new JobOutcome("walked: Unwalkable", Event: "Unwalkable", Report: "It needs an account.")));

        Assert.True(_loop.WalkedSinceCut(walk, null));
    }

    // A story walked `unwalkable` is held as walked only while it wears the label: the hand that takes it off has
    // it walked again by the machine that walked it, before the next cut. A walk that left no label (a dead
    // walker) still waits for the cut, and so does the story while it wears the label.
    [Fact]
    public async Task AHandsLiftOfUnwalkableHasTheStoryWalkedAgainByTheMachineThatWalkedIt()
    {
        _board.Add(7, stage: Stages.Released);
        _board.Add(8, stage: Stages.Released);
        var walk = new WorkItem(WorkKind.Qa, 7, null, "rest", "rest");
        var dead = new WorkItem(WorkKind.Qa, 8, null, "rest", "rest");

        await Sail(new Answers(walk, new JobOutcome("walked: Unwalkable", Event: "Unwalkable", Report: "It needs an account.")));
        await Sail(new Answers(dead, new JobOutcome("walked: NoVerdict", Event: "NoVerdict", Failed: true, Report: "")));
        _loop.Unwalked([Card(7, Stages.Released), Card(8, Stages.Released)]);
        _loop.Unwalked([Card(7, Stages.Released, Labels.Unwalkable), Card(8, Stages.Released)]);

        Assert.True(_loop.WalkedSinceCut(walk, null));

        _loop.Unwalked([Card(7, Stages.Released), Card(8, Stages.Released)]);

        Assert.False(_loop.WalkedSinceCut(walk, null));
        Assert.True(_loop.WalkedSinceCut(dead, null));
    }

    // One closed story the board refuses to move is said by its number and left for the next pass: the
    // sweep goes on to the others, and the pass it runs in does not fail.
    [Fact]
    public async Task AClosedStoryTheBoardRefusesToMoveDoesNotStopTheSweep()
    {
        _board.Add(7, stage: Stages.Review, closedAt: DateTimeOffset.UtcNow);
        _board.Add(8, stage: Stages.Ready, closedAt: DateTimeOffset.UtcNow);
        _board.ClosedLately.AddRange([(7, Stages.Review), (8, Stages.Ready)]);
        _board.NextSetStageThrows = new ProviderException("403 the project refuses the item");

        await _loop.SweepClosed(CancellationToken.None);

        Assert.Equal(Stages.Review, _board.Cards[7].Stage);
        Assert.Equal(Stages.Closed, _board.Cards[8].Stage);
        var said = Assert.Single(_logs.Written, l => l.Level == LogLevel.Warning);
        Assert.Contains("#7", said.Text);
        Assert.Contains("403 the project refuses the item", said.Text);
    }

    // Every way a job ends, one case each: what it returns or throws, its kind, and its member of the list.
    static readonly (string Way, WorkKind Kind, object Ends, JobEnding Ending)[] Ways =
    [
        ("did its work", WorkKind.Dev, new JobOutcome("PR #9 opened", Event: "Opened"), JobEnding.Done),
        ("asked for a person", WorkKind.Dev, new JobOutcome("ruling", Event: "Ruling"), JobEnding.Done),
        ("named a wall", WorkKind.Dev, new JobOutcome("a wall", Event: "Walled"), JobEnding.Done),
        ("held for a hand", WorkKind.Dev, new JobOutcome("asks for a hand", Event: "Held"), JobEnding.Done),
        ("went wrong", WorkKind.Dev, new JobOutcome("dead voyage (exit 1)", Failed: true), JobEnding.Failed),
        ("a PR's fourth red", WorkKind.Gate, new JobOutcome("red", Event: GateJob.StalledEvent, Failed: true), JobEnding.Failed),
        ("broke", WorkKind.Dev, new InvalidOperationException("boom"), JobEnding.Broke),
        ("an answer that is no limit", WorkKind.Dev, Status(HttpStatusCode.NotFound), JobEnding.Broke),
        ("cancelled by nobody", WorkKind.Dev, new OperationCanceledException(), JobEnding.Broke),
        ("no workspace", WorkKind.Dev, Fetch(), JobEnding.WorkspaceNotPrepared),
        ("a shared step", WorkKind.Dev, Shared(() => Task.CompletedTask), JobEnding.SharedStepFailed),
        ("a saturated gate", WorkKind.Gate, Saturated(), JobEnding.Saturated),
        ("handed off with no build turn", WorkKind.Dev, new JobOutcome("no build turn", Event: "HandedOff", HeldUntil: DateTimeOffset.UtcNow + DevJob.TurnlessHold), JobEnding.NoBuildTurn),
        ("cut with no build turn", WorkKind.Dev, new JobOutcome("no build turn", Event: "Unfinished", HeldUntil: DateTimeOffset.UtcNow + DevJob.TurnlessHold), JobEnding.NoBuildTurn),
        ("a limit", WorkKind.Dev, Limited(TimeSpan.FromMinutes(3)), JobEnding.Limited),
        ("the provider's failure", WorkKind.Dev, Status(HttpStatusCode.BadGateway), JobEnding.ProviderFailed),
        ("a call nobody answered", WorkKind.Dev, TimedOut(), JobEnding.ProviderFailed),
        ("the agent's API", WorkKind.Analyze, new AgentApiException(new AgentApiFailure(529), null), JobEnding.ProviderFailed),
        ("the quota wall", WorkKind.Dev, new JobOutcome("quota", DateTimeOffset.UtcNow.AddHours(1)), JobEnding.QuotaWall),
        ("a gate out of time", WorkKind.Gate, new JobOutcome("out of time", Event: GateJob.OutOfTimeEvent, OutOfTime: true), JobEnding.GateOutOfTime),
        ("a disk that refused a write", WorkKind.Gate, FullDiskFault(), JobEnding.MachineFailed),
        ("a file the machine denied", WorkKind.Dev, new UnauthorizedAccessException("Access to the path is denied."), JobEnding.MachineFailed),
        ("a git command that failed", WorkKind.Dev, new GitFault("git checkout -q: fatal: unable to write new index file"), JobEnding.MachineFailed),
        ("main's gate out of time", WorkKind.Main, new JobOutcome("main timed out", Failed: true, OutOfTime: true), JobEnding.MainOutOfTime),
        ("a voyage out of time", WorkKind.Dev, new JobOutcome("dead voyage (timeout)", Failed: true, OutOfTime: true), JobEnding.VoyageOutOfTime),
        ("an analysis out of time", WorkKind.Analyze, new JobOutcome("no verdict", Failed: true, OutOfTime: true), JobEnding.AnalysisOutOfTime),
        ("a review out of time", WorkKind.Review, new JobOutcome("no verdict", Failed: true, OutOfTime: true), JobEnding.ReviewOutOfTime),
        ("a walk out of time", WorkKind.Qa, new JobOutcome("walked: NoVerdict", Event: "NoVerdict", Failed: true, Report: "", OutOfTime: true), JobEnding.WalkOutOfTime),
        ("a suite out of time", WorkKind.Release, new JobOutcome("suite passed", Failed: true, OutOfTime: true), JobEnding.ReleaseOutOfTime),
        ("nothing to do", WorkKind.Dev, new JobOutcome("closed", Idle: true), JobEnding.NothingToDo),
        ("nothing to do at the wall", WorkKind.Dev, new JobOutcome("closed", DateTimeOffset.UtcNow.AddHours(1), Idle: true), JobEnding.NothingToDo),
    ];

    public static TheoryData<string> EveryWay => [.. Ways.Select(w => w.Way)];

    // The member of each, and that the loop does of it what the list says: the word, the count, the wait and the hold.
    [Theory]
    [MemberData(nameof(EveryWay))]
    public async Task EveryWayAJobEndsIsOneOfTheListAndTheLoopDoesWhatTheListSaysOfIt(string way)
    {
        using var metric = new Jobs();
        var (_, kind, ends, ending) = Ways.Single(w => w.Way == way);
        var item = new WorkItem(kind, Story, kind is WorkKind.Gate or WorkKind.Review ? 9 : null, "rest", "rest", Worker: "w");
        IJob job = ends is Exception e ? new Throws(item, e) : new Answers(item, (JobOutcome)ends);

        Assert.Same(ending, ends is Exception thrown ? JobEnding.Of(thrown, stopping: false, lost: false, byHand: false) : JobEnding.Of((JobOutcome)ends, kind));
        var record = await Sail(job);

        Assert.Equal(ending.ResultOf(ends as JobOutcome), record.Result);
        Assert.Equal(ending.Metric, Assert.Single(metric.Outcomes));
        Assert.Equal(ending.Counted ? 1 : 0, CountedBy(record, item));
        Assert.Equal(ending.Waits is EndingWait.Worker, _loop.BackedOff(item with { Story = 8, Pr = null }));
        Assert.Equal(ending.Waits is EndingWait.Item or EndingWait.Limit or EndingWait.Turnless, _loop.BackedOff(item with { Worker = "another" }));
        Assert.Equal(ending.Waits is EndingWait.Limit, _loop.LimitedUntil is not null);
        Assert.Equal(ending.Waits is EndingWait.Pause, _loop.Paused is not null);
        Assert.Equal(ends is JobOutcome { QuotaUntil: not null }, _loop.AgentsOffUntil is not null);
        if (ending.By is EndedBy.Story && ending != JobEnding.Broke) return;

        Assert.DoesNotContain(Labels.Stalled, _board.Cards[Story].Labels);
        Assert.Equal(ending.Counts is EndingCount.Break ? 1 : 0, Broke());
        await Sail(job);
        Assert.Equal(ending == JobEnding.Broke, _board.Cards[Story].Labels.Contains(Labels.Stalled));
        Assert.DoesNotContain(Labels.Hand, _board.Cards[Story].Labels);
    }

    // The day's tries and the crew's jobs agree on it.
    int CountedBy(JobRecord record, WorkItem item)
    {
        var holder = JobContext.HolderOf(item);
        _history.Record(record with { Id = $"seated-{holder}", Seated = true });
        var tries = _history.Seated(holder, DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal(tries, _stats.View("24h", DateTimeOffset.UtcNow).Roles.Sum(r => r.Jobs));
        return tries;
    }

    // What ends a job that is being stopped: its lock's loss before a person's word, and that before the host's.
    [Fact]
    public void AStoppedJobsEndingIsWhoStoppedIt()
    {
        foreach (var e in new Exception[] { new OperationCanceledException(), Shared(() => Task.CompletedTask) })
        {
            Assert.Same(JobEnding.StoppedWithHost, JobEnding.Of(e, stopping: true, lost: false, byHand: false));
            Assert.Same(JobEnding.StoppedByPerson, JobEnding.Of(e, stopping: true, lost: false, byHand: true));
            Assert.Same(JobEnding.LockLost, JobEnding.Of(e, stopping: true, lost: true, byHand: true));
        }
        Assert.Same(JobEnding.Broke, JobEnding.Of(new InvalidOperationException(), stopping: true, lost: false, byHand: true));
    }

    sealed class Answers(WorkItem item, JobOutcome outcome) : IJob
    {
        public WorkItem Item => item;

        public Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            return Task.FromResult(outcome);
        }
    }

    ConcurrentDictionary<string, RunningJob> Running()
    {
        return (ConcurrentDictionary<string, RunningJob>)typeof(HarnessLoop).GetField("_running", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_loop)!;
    }

    sealed class Lifetime : IHostApplicationLifetime
    {
        public int Stops { get; private set; }
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;

        public void StopApplication()
        {
            Stops++;
        }
    }

    // A job that runs until the test ends it.
    sealed class Ends(WorkItem item) : IJob
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            await Done.Task;
            return new JobOutcome("done");
        }
    }

    sealed class Throws(WorkItem item, Exception e) : IJob
    {
        public WorkItem Item => item;

        public Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            throw e;
        }
    }

    // A job that reads its log source, as the watch does first.
    sealed class Searches(WorkItem item, ILogSource source) : IJob
    {
        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            var read = await source.Errors(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, 10, ct);
            return new JobOutcome($"{read.Count} lines");
        }
    }

    // A job that runs until its token is cancelled.
    sealed class Waits(WorkItem item) : IJob
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorkItem Item => item;

        public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new JobOutcome("never");
        }
    }

    internal sealed class Locks : IStoryLock
    {
        public List<int> Released { get; } = [];

        public Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        // Who Holder reads as holding every story.
        public LockHolder? Held { get; init; }

        public Task<LockHolder?> Holder(int story, CancellationToken ct = default)
        {
            return Task.FromResult(Held);
        }

        public Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default)
        {
            Released.Add(story);
            return Task.FromResult(true);
        }

        public Task<bool> TryAcquire(string name, LockHolder holder, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        public List<(string Lock, LockHolder Holder)> Renewed { get; } = [];

        public IReadOnlyList<(string Lock, LockHolder Holder)> RenewedNow
        {
            get { lock (Renewed) return Renewed.ToList(); }
        }

        // Whether a renewal finds the lock still the caller's.
        public bool Renews { get; set; } = true;

        public Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default)
        {
            lock (Renewed) Renewed.Add(($"{story}", owner));
            return Task.FromResult(Renews);
        }

        public Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default)
        {
            Renewed.Add((name, owner));
            return Task.FromResult(Renews);
        }

        public Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        public Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(new Dictionary<string, LockHolder>());
        }

        public Task<IReadOnlyDictionary<int, LockHolder>> Holders(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(new Dictionary<int, LockHolder>());
        }
    }

    sealed class Framework() : DevJobRunTests.FileRepository("unused")
    {
        public override string Name => "acme/framework";
    }

    // harness.jobs as the exporter reads it: the outcome and repository tags of every job that ended in this class's loop.
    sealed class Jobs : IDisposable
    {
        readonly MeterListener _listener = new();

        public List<string?> Outcomes { get; } = [];

        public List<string?> Repositories { get; } = [];

        public Jobs()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == HarnessMetrics.MeterName && instrument.Name == "harness.jobs") listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "outcome") lock (Outcomes) Outcomes.Add(tag.Value as string);
                    if (tag.Key == "repository") lock (Repositories) Repositories.Add(tag.Value as string);
                }
            });
            _listener.Start();
        }

        public void Dispose()
        {
            _listener.Dispose();
        }
    }

    // A builder this machine gave no build turn: its story goes back to the queue and is held here alone for the two
    // hours its ending asks, not the ten minutes of a break.
    [Theory]
    [InlineData("HandedOff")]
    [InlineData("Unfinished")]
    public async Task AStoryThatGotNoBuildTurnGoesBackToTheQueueAndIsHeldHereForTwoHours(string evt)
    {
        var hold = DateTimeOffset.UtcNow + DevJob.TurnlessHold;

        var ended = await Sail(new Answers(Dev(), new JobOutcome("no build turn in 50 min", Event: evt, HeldUntil: hold)));

        Assert.Equal(TimeSpan.FromHours(2), DevJob.TurnlessHold);
        Assert.Equal(Stages.Ready, _board.Cards[Story].Stage);
        Assert.Equal(hold, Backoffs(_loop)[$"#{Story}"]);
        Assert.True(_loop.BackedOff(Dev()));
        Assert.Equal(HarnessLoop.MachineResult, ended.Result);
        using var other = new JobLimitTests();
        Assert.False(other._loop.BackedOff(Dev()));
    }

    static ConcurrentDictionary<string, DateTimeOffset> Backoffs(HarnessLoop loop)
    {
        return (ConcurrentDictionary<string, DateTimeOffset>)typeof(HarnessLoop).GetField("_backoff", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(loop)!;
    }

    // A release's red is built by a seat of the release's own job: it is a building story as the developer jobs are.
    [Fact]
    public void TheBuildersOfThisMachineAreItsDeveloperJobsAndTheOneAReleaseSeats()
    {
        var release = new WorkItem(WorkKind.Release, null, null, "release", "the day's cut", "release-shop.yml");
        WorkItem[] items = [Dev(), new(WorkKind.Dev, 6, 60, "round", "round"), new(WorkKind.Review, 7, 70, "review", "green, unread"), release];
        foreach (var item in items) Running()[$"{item}"] = new RunningJob($"{item}", item, 1, DateTimeOffset.UtcNow, "x.log");

        Assert.Equal(2, _loop.Building());
        using (_context.Within(new WorkItem(WorkKind.Dev, 8, null, "red", "red"), release)) Assert.Equal(3, _loop.Building());
        Assert.Equal(2, _loop.Building());
    }
}
