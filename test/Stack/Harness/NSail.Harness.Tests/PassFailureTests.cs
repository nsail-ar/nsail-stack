// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Locks;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.Logging;
using NSail.Harness.GitHub;
using NSail.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace NSail.Harness.Tests;

// A pass whose read fails starts nothing, and its record carries what the provider answered in the
// only kinds the log scrubber lets reach the store: the status and the rate limit left as numbers,
// the call as an enum, and what a failed 2xx GraphQL answer named as enums beside the template. The
// provider's body stays in the exception's message, which never travels. A pass that fails with no
// status, a timeout or a lost connection, carries the call alone.
[Collection(nameof(PassFailureTests))]
public class PassFailureTests
{
    const string Template = HarnessLoop.FailedAnswered;

    sealed class Answer(HttpStatusCode status, string body, string? remaining) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body) };
            if (remaining is not null) response.Headers.Add("x-ratelimit-remaining", remaining);
            return Task.FromResult(response);
        }
    }

    static async Task<Exception> StatusesFailing(HttpStatusCode status, string body, string? remaining = null)
    {
        var http = new HttpClient(new Answer(status, body, remaining));
        GitHubClient.Configure(http, "t");
        var o = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        var repo = new GitHubRepository(new GitHubClient(http) { Delay = (_, _) => Task.CompletedTask }, o.Repositories[0], o.Names(), "t");
        return await Assert.ThrowsAsync<GitHubException>(() => repo.Statuses());
    }

    [Fact]
    public void ASweepReleasesThisMachinesDeadLocksAndNeverAnotherMachinesOrAStartingOne()
    {
        var now = DateTimeOffset.UtcNow;
        var mine = new LockHolder("box", "j", "Dev", now, "aaaa");

        // An earlier run of this machine left it: nothing of that run is alive to hold it.
        Assert.NotNull(HarnessLoop.SweepReason(mine with { Instance = "bbbb" }, "box", "aaaa", false, now));
        Assert.Null(HarnessLoop.SweepReason(mine with { Machine = "other", Instance = "bbbb" }, "box", "aaaa", false, now));
        Assert.Null(HarnessLoop.SweepReason(mine, "box", "aaaa", true, now));
        Assert.NotNull(HarnessLoop.SweepReason(mine, "box", "aaaa", false, now));
        Assert.NotNull(HarnessLoop.SweepReason(mine with { Instance = "bbbb", At = now.AddHours(-6) }, "box", "aaaa", false, now));
        Assert.NotNull(HarnessLoop.SweepReason(mine with { Machine = "other", At = now.AddHours(-6) }, "box", "aaaa", true, now));
        // Another machine's job of six hours whose harness renewed its lock a beat ago: alive, never swept.
        Assert.Null(HarnessLoop.SweepReason(mine with { Machine = "other", Job = "1208224727-dev-4441", At = now - Markers.ClaimBeat }, "box", "aaaa", true, now));
        // Another machine's lock lapses as a cut's claim does: two missed beats stand, three do not.
        Assert.Null(HarnessLoop.SweepReason(mine with { Machine = "other", At = now - Markers.ClaimBeat * 2 }, "box", "aaaa", false, now));
        Assert.Equal("not renewed by other for over 30 minutes", HarnessLoop.SweepReason(mine with { Machine = "other", At = now - Markers.ClaimLapse - TimeSpan.FromSeconds(1) }, "box", "aaaa", false, now));
    }

    // What keeps another machine's lock from lapsing while its job runs, however long: each beat
    // renews every running job's story lock and cut lock as alive now; a job that holds neither renews nothing.
    [Fact]
    public async Task ABeatRenewsEveryRunningJobsLocksAsShownAliveNow()
    {
        var now = DateTimeOffset.UtcNow;
        var started = now.AddHours(-6);
        var locks = new JobLimitTests.Locks();
        RunningJob[] running =
        [
            new("j1", new WorkItem(WorkKind.Dev, 4441, null, "rest", "rest"), 1, started, "j1.log"),
            new("j2", new WorkItem(WorkKind.Release, null, null, "rest", "rest", ProductName: "Acme"), 2, started, "j2.log"),
            new("j3", new WorkItem(WorkKind.Gate, null, 12, "rest", "rest"), 3, started, "j3.log"),
        ];

        await HarnessLoop.RenewLocks(locks, running, "box", "aaaa", now, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);

        Assert.Equal(
            [("4441", new LockHolder("box", "j1", "Dev", now, "aaaa")), ("release-acme", new LockHolder("box", "j2", "Release", now, "aaaa"))],
            locks.Renewed);
        Assert.All(locks.Renewed, r => Assert.Null(HarnessLoop.SweepReason(r.Holder with { Machine = "other" }, "box", "aaaa", false, now.Add(Markers.ClaimLapse))));
    }

    // A gate past its verdict let its story go for the review beside its selected run: the beat renews
    // that lock no more, and does not read it as lost.
    [Fact]
    public async Task ABeatLeavesTheLockAGateLetGo()
    {
        var now = DateTimeOffset.UtcNow;
        var locks = new JobLimitTests.Locks { Renews = false };
        var gate = new WorkItem(WorkKind.Gate, 4441, 12, "rest", "rest");
        RunningJob[] running = [new("j1", gate, 1, now.AddHours(-1), "j1.log")];

        var lost = await HarnessLoop.RenewLocks(locks, running, "box", "aaaa", now, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None, item => ReferenceEquals(item, gate));

        Assert.Empty(lost);
        Assert.Empty(locks.Renewed);
    }

    // A lock a sweep took while its job ran is not this job's to renew: the machine that lost it says so,
    // and the job is returned to be stopped.
    [Fact]
    public async Task ABeatThatFindsAJobsLockTakenSaysAnotherHarnessMayBeBuildingIt()
    {
        var now = DateTimeOffset.UtcNow;
        var locks = new JobLimitTests.Locks { Renews = false };
        var log = new DevJobRunTests.Lines();
        RunningJob[] running = [new("j1", new WorkItem(WorkKind.Dev, 4441, null, "rest", "rest"), 1, now.AddHours(-6), "j1.log")];

        var lost = await HarnessLoop.RenewLocks(locks, running, "box", "aaaa", now, log, CancellationToken.None);

        Assert.Equal(running, lost);
        Assert.Contains(log.Written, w => w.Level == Microsoft.Extensions.Logging.LogLevel.Warning && w.Text.Contains("#4441's lock is no longer this job's", StringComparison.Ordinal));
    }

    [Fact]
    public void ALimitedPassWaitsWhatItWasAskedBetweenTheFloorAndTheCeiling()
    {
        var o = new HarnessOptions { Mode = HarnessMode.Live };
        var busy = TimeSpan.FromSeconds(o.BusyFloorSeconds);

        Assert.Equal(TimeSpan.FromSeconds(o.IdlePollSeconds), HarnessLoop.NextWait(true, o));
        Assert.Equal(busy, HarnessLoop.NextWait(false, o));
        Assert.Equal(TimeSpan.FromMinutes(8), HarnessLoop.LimitHold(TimeSpan.FromMinutes(8)));
        Assert.Equal(HarnessLoop.MaxLimitBackoff, HarnessLoop.LimitHold(TimeSpan.FromMinutes(50)));
        Assert.Equal(HarnessLoop.MinLimitBackoff, HarnessLoop.LimitHold(TimeSpan.FromSeconds(1)));
        Assert.Equal(HarnessLoop.MinLimitBackoff, HarnessLoop.LimitHold(TimeSpan.Zero));
    }

    // Limited at 02:18 with the reset at 02:30: nothing goes out before 02:28 (the ceiling), a wake
    // from a job's end or the API included. GitHub may ban an integration that calls while limited.
    [Fact]
    public async Task AWakeInsideALimitSendsNothingUntilTheWaitEnds()
    {
        var hub = new FakeGitHub { RestLimitedFor = TimeSpan.FromMinutes(12) };
        using var harness = new FakeGitHub.Harness(hub);
        var before = DateTimeOffset.UtcNow;

        var limited = await harness.Start();
        var sent = hub.Count;
        harness.Loop.Wake();
        harness.Loop.Wake();
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.NotNull(limited.Error);
        Assert.Equal(sent, hub.Count);
        Assert.Same(limited, harness.Loop.Last);
        Assert.InRange(HarnessLoop.HeldFor(harness.Loop.LimitedUntil, before)!.Value, HarnessLoop.MaxLimitBackoff - TimeSpan.FromSeconds(5), HarnessLoop.MaxLimitBackoff + TimeSpan.FromSeconds(5));
    }

    // A reset the clock reads as gone asks for no wait: the client sends again at once, the second
    // refusal reaches the pass with a zero wait, and the floor still holds the passes after it.
    [Fact]
    public async Task ALimitWhoseResetReadsAsGoneStillHoldsThePassesForTheFloor()
    {
        var hub = new FakeGitHub { RestLimitedFor = TimeSpan.FromMinutes(-1) };
        using var harness = new FakeGitHub.Harness(hub);
        var before = DateTimeOffset.UtcNow;

        var limited = await harness.Start();
        var sent = hub.Count;
        harness.Loop.Wake();
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.NotNull(limited.Error);
        Assert.Equal(sent, hub.Count);
        Assert.InRange(HarnessLoop.HeldFor(harness.Loop.LimitedUntil, before)!.Value, HarnessLoop.MinLimitBackoff - TimeSpan.FromSeconds(5), HarnessLoop.MinLimitBackoff + TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task APassWhoseMergedReadIsRefusedOnceReadsOnPastIt()
    {
        var hub = new FakeGitHub { Locked = [1], MergedRefused = 1 };
        using var harness = new FakeGitHub.Harness(hub);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(2, hub.Calls.Count(c => c.Call == "POST /graphql Merged"));
    }

    const string CutOnTime = """{"data":null,"errors":[{"message":"Something went wrong while executing your query. This may be the result of a timeout, or it could be a GitHub bug. Please include `0000:0000:0000:0000:0000` when reporting this issue."}]}""";

    // GitHub cuts the open-PR read on time and answers 200 with the cut in `errors`: its 502, sent again as one.
    [Fact]
    public async Task APassWhoseOpenPrsReadGitHubCutOnTimeReadsOnPastIt()
    {
        var hub = new FakeGitHub { Prs = 2, OpenPrsAnswers = new([CutOnTime]) };
        using var harness = new FakeGitHub.Harness(hub);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(2, hub.Calls.Count(c => c.Call == "POST /graphql OpenPrs"));
    }

    // An `errors` answer that is not a cut, or a cut on every send, still fails the pass whole.
    [Theory]
    [InlineData("""{"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository with the name 'acme/app'."}]}""", 1)]
    [InlineData(CutOnTime, 3)]
    public async Task AnOpenPrsReadThatStillFailsStartsNothing(string body, int sends)
    {
        var hub = new FakeGitHub { Prs = 2, OpenPrsAnswers = new(Enumerable.Repeat(body, 3)) };
        using var harness = new FakeGitHub.Harness(hub);

        var pass = await harness.Start();

        Assert.NotNull(pass.Error);
        Assert.Null(pass.Plan);
        Assert.Empty(pass.Started);
        Assert.Equal(sends, hub.Calls.Count(c => c.Call == "POST /graphql OpenPrs"));
    }

    [Fact]
    public async Task OutsideALimitAWakeRunsTheNextPassAtOnce()
    {
        var hub = new FakeGitHub();
        using var harness = new FakeGitHub.Harness(hub);

        var first = await harness.Start();
        harness.Loop.Wake();
        var next = await harness.NextPass(first, TimeSpan.FromSeconds(5));

        Assert.Null(next.Error);
        Assert.Null(harness.Loop.LimitedUntil);
    }

    [Fact]
    public async Task A502TravelsAsItsStatusAndCallAndNeverAsGitHubsBody()
    {
        var e = await StatusesFailing(HttpStatusCode.BadGateway, "Something went wrong while executing your query", "4980");

        var (pass, record) = Failed(e, PassCall.Statuses);

        Assert.Equal(Template, record.Body);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal(502, record.Tag("ProviderStatus"));
        Assert.Equal(PassCall.Statuses, record.Tag("ProviderCall"));
        Assert.Equal(4980L, record.Tag("RateLimitRemaining"));
        Assert.Equal(typeof(GitHubException).FullName, record.Tag("exception.type"));
        Assert.DoesNotContain("Something went wrong", record.Flattened, StringComparison.Ordinal);
        Assert.DoesNotContain("POST /graphql", record.Flattened, StringComparison.Ordinal);
        Assert.All(record.Attributes.Where(a => a.Key is not "{OriginalFormat}" and not "exception.type" and not "exception.stacktrace"),
            a => Assert.IsNotType<string>(a.Value));
        Assert.Null(pass.Plan);
        Assert.Empty(pass.Started);
        Assert.Contains("Something went wrong", pass.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(record.Attributes, a => AnswerKeys.Contains(a.Key));
    }

    static readonly string[] AnswerKeys = [nameof(GraphQlFailure), nameof(GraphQlErrorType), nameof(GraphQlMessage)];

    public static TheoryData<string, GraphQlFailure, GraphQlErrorType?, GraphQlMessage?, string> TwoHundreds => new()
    {
        { "<html>Unicorn! This page is taking too long to load.</html>", GraphQlFailure.NotAnAnswer, null, null, "Unicorn" },
        { """{"data":null,"errors":[{"message":"Something went wrong while executing your query. This may be the result of a timeout, or it could be a GitHub bug."}]}""", GraphQlFailure.Errors, GraphQlErrorType.None, GraphQlMessage.Timeout, "Something went wrong" },
        { """{"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository with the name 'acme/x'."}]}""", GraphQlFailure.Errors, GraphQlErrorType.NOT_FOUND, GraphQlMessage.Unrecognized, "Could not resolve" },
        { """{"errors":[{"type":"SOMETHING_NEW","message":"A sentence nobody has read yet."},{"type":"NOT_FOUND","message":"second"}]}""", GraphQlFailure.Errors, GraphQlErrorType.Unknown, GraphQlMessage.Unrecognized, "nobody has read" },
    };

    // The record names which 200 failed the read, in closed values only, under the template and the
    // exception type the watch groups it by.
    [Theory]
    [MemberData(nameof(TwoHundreds))]
    public async Task A200ThatFailsAReadNamesItsFailureAndNeverGitHubsText(string body, GraphQlFailure failure, GraphQlErrorType? type, GraphQlMessage? message, string githubs)
    {
        var e = await StatusesFailing(HttpStatusCode.OK, body, "4900");

        var (pass, record) = Failed(e, PassCall.Statuses);

        Assert.Equal(Template, record.Body);
        Assert.Equal(typeof(GitHubException).FullName, record.Tag("exception.type"));
        Assert.Equal(PassCall.Statuses, record.Tag("ProviderCall"));
        Assert.Equal(200, record.Tag("ProviderStatus"));
        Assert.Equal(failure, record.Tag(nameof(GraphQlFailure)));
        Assert.Equal(type, record.Tag(nameof(GraphQlErrorType)));
        Assert.Equal(message, record.Tag(nameof(GraphQlMessage)));
        Assert.Equal(type is null ? 1 : 3, record.Attributes.Count(a => AnswerKeys.Contains(a.Key)));
        Assert.DoesNotContain(githubs, record.Flattened, StringComparison.Ordinal);
        Assert.All(record.Attributes.Where(a => a.Key is not "{OriginalFormat}" and not "exception.type" and not "exception.stacktrace"),
            a => Assert.IsNotType<string>(a.Value));
        Assert.Empty(pass.Started);
        Assert.Contains(githubs, pass.Error, StringComparison.Ordinal);
    }

    // The console and the file log read the formatted line: a value the answer did not carry is written
    // as the template formatter writes it, never left as a gap.
    [Fact]
    public async Task AnErrorsAnswerWritesItsMissingCallsLeftAsNullOnTheConsole()
    {
        var e = await StatusesFailing(HttpStatusCode.OK, """{"errors":[{"type":"NOT_FOUND","message":"gone"}]}""", "4900");
        var console = new Lines();

        using var metrics = new HarnessMetrics();
        HarnessLoop.Failed(console, metrics, e, PassCall.Statuses, DateTimeOffset.UtcNow);

        Assert.Equal("pass failed — nothing started: Statuses answered 200, (null) calls left", Assert.Single(console.Written));
    }

    sealed class Lines : ILogger
    {
        public List<string> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Written.Add(formatter(state, exception));
        }
    }

    [Fact]
    public async Task A403OnARateLimitReadsApartByTheCallsLeft()
    {
        var e = await StatusesFailing(HttpStatusCode.Forbidden, "API rate limit exceeded", "0");

        var (_, record) = Failed(e, PassCall.Stories);

        Assert.Equal(403, record.Tag("ProviderStatus"));
        Assert.Equal(0L, record.Tag("RateLimitRemaining"));
        Assert.Equal(PassCall.Stories, record.Tag("ProviderCall"));
        Assert.DoesNotContain(record.Attributes, a => AnswerKeys.Contains(a.Key));
    }

    [Fact]
    public async Task AClosedSweepAnsweredMalformedFailsAsGitHubsStatus()
    {
        var http = new HttpClient(new Answer(HttpStatusCode.OK, "", null));
        GitHubClient.Configure(http, "t");
        var board = new GitHubBoard(new GitHubClient(http) { Delay = (_, _) => Task.CompletedTask }, "acme/app", new GitHubBoardOptions { Repository = "acme/app", Project = 1 });
        var e = await Assert.ThrowsAsync<GitHubException>(() => board.ClosedSince(DateTimeOffset.UtcNow.AddDays(-1)));
        using var passes = new Passes();

        var (_, record) = Failed(e, PassCall.Closed, passes.Metrics);

        Assert.Equal(Template, record.Body);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal(200, record.Tag("ProviderStatus"));
        Assert.Equal(PassCall.Closed, record.Tag("ProviderCall"));
        Assert.Equal(200, Assert.Single(passes.Seen).Status);
    }

    [Fact]
    public async Task AFailedPassCountsItsStatus()
    {
        var e = await StatusesFailing(HttpStatusCode.BadGateway, "bad gateway");
        using var passes = new Passes();

        Failed(e, PassCall.Statuses, passes.Metrics);

        var counted = Assert.Single(passes.Seen);
        Assert.Equal("failed", counted.Outcome);
        Assert.Equal(502, counted.Status);
    }

    public static TheoryData<Exception> Timeouts => [new TaskCanceledException("timed out"), new ProviderTimeoutException("timed out GET /repos/acme/app/statuses/abc: canceled", new TaskCanceledException()), new ProviderTransportException("connection lost GET /repos/acme/app/statuses/abc: The response ended prematurely.", new HttpRequestException())];

    [Theory]
    [MemberData(nameof(Timeouts))]
    public void ATimeoutLogsItsPhaseAndCountsAsBeforeWithNoStatus(Exception timeout)
    {
        using var passes = new Passes();

        var (pass, record) = Failed(timeout, PassCall.Chores, passes.Metrics);

        Assert.Equal("pass failed — nothing started", record.Body);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal(PassCall.Chores, record.Tag("ProviderCall"));
        Assert.DoesNotContain(record.Attributes, a => a.Key is "ProviderStatus" or "RateLimitRemaining" || AnswerKeys.Contains(a.Key));
        Assert.DoesNotContain("/repos/acme/app", record.Flattened, StringComparison.Ordinal);
        Assert.DoesNotContain("timed out", record.Flattened, StringComparison.Ordinal);
        Assert.Empty(pass.Started);
        var counted = Assert.Single(passes.Seen);
        Assert.Equal("failed", counted.Outcome);
        Assert.False(counted.Tagged);
    }

    [Fact]
    public void AGoodPassCountsOkWithNoStatus()
    {
        using var passes = new Passes();

        passes.Metrics.Passed(failed: false);

        var counted = Assert.Single(passes.Seen);
        Assert.Equal("ok", counted.Outcome);
        Assert.False(counted.Tagged);
    }

    static (Pass Pass, Seen Record) Failed(Exception e, PassCall call, HarnessMetrics? metrics = null)
    {
        var records = new Recorder();
        using var factory = LoggerFactory.Create(logging =>
        {
            logging.AddOpenTelemetry(telemetry =>
            {
                telemetry.AddProcessor(new LogScrubber());
                telemetry.AddProcessor(records);
            });
        });
        using var own = metrics is null ? new HarnessMetrics() : null;
        var pass = HarnessLoop.Failed(factory.CreateLogger<HarnessLoop>(), metrics ?? own!, e, call, DateTimeOffset.UtcNow);
        return (pass, Assert.Single(records.Seen));
    }

    // LogRecord instances are pooled: what a test keeps is what it read on the way out.
    sealed record Seen(string? Body, LogLevel Level, IReadOnlyList<KeyValuePair<string, object?>> Attributes, string Flattened)
    {
        public object? Tag(string key)
        {
            return Attributes.FirstOrDefault(a => a.Key == key).Value;
        }
    }

    sealed class Recorder : BaseProcessor<LogRecord>
    {
        public List<Seen> Seen { get; } = [];

        public override void OnEnd(LogRecord data)
        {
            var attributes = (data.Attributes ?? []).ToList();
            var flattened = string.Join('|', attributes.Select(a => $"{a.Key}={a.Value}").Append(data.Body).Append(data.FormattedMessage).Append(data.Exception?.ToString()));
            Seen.Add(new Seen(data.Body, data.LogLevel, attributes, flattened));
        }
    }

    // harness.passes as the exporter reads it, by name and with its tags. Only HarnessLoop counts a
    // pass, and the classes that run one share this class's collection, so none runs while it listens.
    sealed class Passes : IDisposable
    {
        readonly MeterListener _listener = new();

        public HarnessMetrics Metrics { get; } = new();

        public List<(string? Outcome, int? Status, bool Tagged)> Seen { get; } = [];

        public Passes()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == HarnessMetrics.MeterName && instrument.Name == "harness.passes") listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                string? outcome = null;
                int? status = null;
                var tagged = false;
                foreach (var tag in tags)
                {
                    if (tag.Key == "outcome") outcome = tag.Value as string;
                    if (tag.Key == "status")
                    {
                        tagged = true;
                        status = tag.Value as int?;
                    }
                }
                lock (Seen) Seen.Add((outcome, status, tagged));
            });
            _listener.Start();
        }

        public void Dispose()
        {
            _listener.Dispose();
            Metrics.Dispose();
        }
    }
}
