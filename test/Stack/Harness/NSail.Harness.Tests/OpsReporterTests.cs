// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A report carries the ended jobs Ops has not accepted yet, as many as fit under the body's limit;
// only an accepted post settles them, on disk, so a refusal or a restart loses none.
public sealed class OpsReporterTests : IDisposable
{
    const string Token = "s3cret-ops-token";

    readonly string _root = Directory.CreateTempSubdirectory("ops-reporter").FullName;
    readonly DateTimeOffset _start = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    sealed class Ops : HttpMessageHandler
    {
        public List<HttpStatusCode> Answers { get; } = [];
        public List<string> Bodies { get; } = [];
        public List<string?> Tokens { get; } = [];
        public string? Reply { get; set; }
        public string Type { get; set; } = "application/json";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            Tokens.Add(request.Headers.Authorization?.Parameter);
            var answer = Answers.Count >= Bodies.Count ? Answers[Bodies.Count - 1] : HttpStatusCode.OK;
            return new HttpResponseMessage(answer) { Content = new StringContent(Reply ?? "", Encoding.UTF8, Type) };
        }

        public IReadOnlyList<EndedJob> Jobs(int post)
        {
            return JsonSerializer.Deserialize<HarnessReport>(Bodies[post], JsonSerializerOptions.Web)!.Jobs!;
        }
    }

    sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    sealed class Warnings : ILogger<OpsReporter>
    {
        public int Count { get; private set; }
        public List<string> Texts { get; } = [];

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
            if (logLevel != LogLevel.Warning) return;
            Count++;
            Texts.Add(formatter(state, exception));
        }
    }

    JobHistory History()
    {
        return new JobHistory(_root);
    }

    static OpsReporter Reporter(JobHistory history, string root, Ops ops, Warnings? log = null, IBoard? board = null, string? signer = null)
    {
        var options = new HarnessOptions { Machine = "box", Ops = new OpsOptions { Url = "https://ops.example.com/", Token = Token } };
        if (signer is not null) options.Ops.Signers["ops-1"] = signer;
        return Reporter(options, history, root, ops, log, board);
    }

    static OpsReporter Reporter(HarnessOptions options, JobHistory history, string root, Ops ops, Warnings? log = null, IBoard? board = null)
    {
        options.WorkRoot = root;
        var loop = new HarnessLoop(null!, null!, null!, null!, history, null!, null!, null!, null!, Options.Create(options), null!, new HarnessMetrics(), new WatchState(null), new HarnessState(null), NullLogger<HarnessLoop>.Instance);
        return new OpsReporter(null!, options, new Clients(ops), new OpsLedger(root, history), board ?? new MemoryBoard(), new OpsSettings(options, NullLogger<OpsSettings>.Instance), loop, log ?? new Warnings());
    }

    // Forty workers of long names, each with the conditions and the numbers a worker may set.
    static HarnessOptions Forty()
    {
        var options = new HarnessOptions { Machine = "box", Repositories = [new RepositoryOptions { Name = "acme/app" }], Ops = new OpsOptions { Url = "https://ops.example.com/", Token = Token } };
        foreach (var name in new[] { "cpu-free", "memory-free", "night", "quota" }) options.Conditions[name] = new WhenOptions { Cpu = new LoadCondition { Below = 60 }, Schedule = new ScheduleCondition { Start = "0 22 * * *", End = "0 6 * * *", TimeZone = "America/Montevideo" } };
        for (var n = 0; n < 40; n++)
        {
            options.Workers[$"a-worker-of-the-fleet-{n}"] = new WorkerOptions
            {
                Type = "Verify", Command = "gate.sh", Priority = n * 10, Enabled = n % 2 == 0, DailyCap = 12, Max = 3, Minutes = 240,
                When = new WhenOptions { Use = ["cpu-free", "memory-free", "night"], Schedule = new ScheduleCondition { Start = "0 22 * * *", End = "0 6 * * *", TimeZone = "America/Montevideo" } },
            };
        }
        return options;
    }

    static Task<HarnessReport> Read(int running = 0, Pass? last = null)
    {
        var item = new WorkItem(WorkKind.Dev, 42, null, "p1", "work", Worker: "dev");
        var jobs = Enumerable.Range(1, running).Select(n => new RunningJob($"1109100000-dev-{n}", item, n, DateTimeOffset.UtcNow, $"/work/logs/{n}.log")
        {
            Doing = new string('x', JobActivity.LineCap),
            LastWrote = DateTimeOffset.UtcNow,
        }).ToList();
        return Task.FromResult(new HarnessReport { Machine = "box", Status = new HarnessStatus { Repository = "acme/app", Machine = "box", Running = jobs, Last = last } });
    }

    static Pass Passed(BoardView? board, string? error = null)
    {
        return new Pass(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2), null, [], [], error) { Board = board };
    }

    // Stories in several stages, each hold once, a gate red and one green, and a closed story.
    static BoardView Board()
    {
        var snapshot = new Fixture()
            .Story(1, "Backlog")
            .Story(2, "Backlog", labels: "blocked")
            .Story(4107, "Ready", labels: "ruling", title: "the report carries the board")
            .Story(4, "In-Progress", labels: "claimed,stalled")
            .Pr(4, 40, gate: CiState.Red)
            .Story(5, "In-Progress")
            .Pr(5, 50, ci: CiState.Red, gate: CiState.Green)
            .Story(6, "QA", labels: "unwalkable,ruling")
            .Story(7, "Closed", labels: "ruling")
            .Build();
        return BoardViews.Of(snapshot);
    }

    // The board with a story held by a hand and blocked besides.
    static BoardView Held()
    {
        var view = Board();
        return view with { Held = [.. view.Held, new HeldStory(8, "story 8", "Review", Labels.Blocked), new HeldStory(8, "story 8", "Review", Labels.Hand)] };
    }

    static HarnessReport Body(Ops ops, int post)
    {
        return JsonSerializer.Deserialize<HarnessReport>(ops.Bodies[post], JsonSerializerOptions.Web)!;
    }

    void Ran(JobHistory history, int count, int from = 0)
    {
        for (var n = from; n < from + count; n++)
        {
            var started = _start.AddMinutes(n);
            history.Record(new JobRecord($"job-{n}", "Dev #42", 42, started, started.AddMinutes(38),
                "opened a PR for the story after a long round of building, testing and reading the thread", $"/work/logs/job-{n}.log", "failed"));
        }
    }

    [Fact]
    public async Task AReportCarriesTheEndedJobsWithTheirSevenFieldsAndNoLog()
    {
        var history = History();
        Ran(history, 1);
        history.Record(new JobRecord("job-running", "Dev #7", 7, _start, null, null, "/work/logs/job-running.log"));
        var ops = new Ops();

        await Reporter(history, _root, ops).Tick(_ => Read(), default);

        var job = Assert.Single(ops.Jobs(0));
        Assert.Equal(new EndedJob("job-0", "Dev #42", 42, _start, _start.AddMinutes(38), "opened a PR for the story after a long round of building, testing and reading the thread", "failed"), job);
        Assert.DoesNotContain("job-0.log", ops.Bodies[0]);
        Assert.DoesNotContain("logPath", ops.Bodies[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AReportCarriesTheBoardItsLastPassReadWithEveryStageCounted()
    {
        var ops = new Ops();
        var board = Board();

        await Reporter(History(), _root, ops).Tick(_ => Read(last: Passed(board)), default);

        var sent = Body(ops, 0).Status.Last!.Board!;
        Assert.Equal("acme/app", sent.Repository);
        Assert.Equal(board.ReadAt, sent.ReadAt);
        Assert.Equal(
            [new("Backlog", 2), new("Analyze", 0), new("Ready", 1), new("In-Progress", 2), new("Review", 0), new("Merged", 0), new("Released", 0), new("QA", 1)],
            sent.Stages);
    }

    [Fact]
    public async Task AReportNamesEveryHeldStoryOncePerHoldAndNoOther()
    {
        var ops = new Ops();

        await Reporter(History(), _root, ops).Tick(_ => Read(last: Passed(Board())), default);

        Assert.Equal(
            [
                new HeldStory(2, "story 2", "Backlog", "blocked"),
                new HeldStory(4, "story 4", "In-Progress", "stalled"),
                new HeldStory(4, "story 4", "In-Progress", "gate"),
                new HeldStory(6, "story 6", "QA", "ruling"),
                new HeldStory(6, "story 6", "QA", "unwalkable"),
                new HeldStory(4107, "the report carries the board", "Ready", "ruling"),
            ],
            Body(ops, 0).Status.Last!.Board!.Held.OrderBy(h => h.Story));
        Assert.Contains("\"hold\":\"ruling\"", ops.Bodies[0]);
    }

    // A story gated on another machine while it wears `ruling` + `screened`.
    static readonly DateTimeOffset Renewed = new(2026, 12, 23, 14, 2, 0, TimeSpan.Zero);

    static BoardView LockedOnRuling()
    {
        return BoardViews.Of(new Fixture()
            .Story(6441, "Review", labels: "ruling,screened,allow-protected", title: "the gate runs elsewhere")
            .HeldBy(6441, "box2", "gate-6441", Renewed)
            .Story(6442, "In-Progress", labels: "claimed")
            .HeldBy(6442, "box2", "dev-6442", Renewed)
            .Story(6443, "Ready", labels: "ruling")
            .Build());
    }

    [Fact]
    public async Task AStoryAnotherMachineLockedReadsItsLockFirstThenItsRulingAndStillReachesTheRulings()
    {
        var ops = new Ops();
        var board = new MemoryBoard();
        board.Add(6441, "the gate runs elsewhere", stage: "Review", labels: "ruling,screened,allow-protected")
            .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "lift the screen?", "harness", 21));

        await Reporter(History(), _root, ops, board: board).Tick(_ => Read(last: Passed(LockedOnRuling())), default);

        Assert.Equal(
            [
                new HeldStory(6441, "the gate runs elsewhere", "Review", BoardViews.Locked) { Lock = new HeldLock("box2", "gate-6441", Renewed) },
                new HeldStory(6441, "the gate runs elsewhere", "Review", "ruling"),
                new HeldStory(6443, "story 6443", "Ready", "ruling"),
            ],
            Body(ops, 0).Status.Last!.Board!.Held);
        Assert.Contains(Body(ops, 0).Rulings!, r => r.Story == 6441);
    }

    [Fact]
    public async Task BeforeAnyPassOrAfterAFailedReadTheReportCarriesNoBoard()
    {
        var ops = new Ops();
        var reporter = Reporter(History(), _root, ops);

        await reporter.Tick(_ => Read(), default);
        await reporter.Tick(_ => Read(last: Passed(null, error: "502 Bad Gateway")), default);

        Assert.Null(Body(ops, 0).Status.Last);
        Assert.Null(Body(ops, 1).Status.Last!.Board);
        Assert.DoesNotContain("stages", ops.Bodies[1]);
    }

    [Fact]
    public void ABodyWithoutABoardStillReads()
    {
        const string body = """
            {"machine":"box","version":"1.0","status":{"repository":"acme/app","machine":"box","running":[],
             "last":{"at":"2026-11-09T10:00:00+00:00","took":"00:00:02","plan":null,"wouldTake":[],"started":[],"error":null}},
             "jobs":[]}
            """;

        var report = JsonSerializer.Deserialize<HarnessReport>(body, JsonSerializerOptions.Web)!;

        Assert.Equal("box", report.Machine);
        Assert.Null(report.Status.Last!.Board);
    }

    [Fact]
    public async Task AJobWhoseOutcomeOutweighsTheLimitStillGoesWithItsOutcomeCut()
    {
        var history = History();
        Ran(history, 1);
        history.Record(new JobRecord("job-huge", "Dev #42", 42, _start, _start.AddMinutes(5), "failed: push refused: " + new string('é', 200_000), "/work/logs/job-huge.log", "broke"));
        Ran(history, 1, from: 1);
        var ops = new Ops();

        await Reporter(history, _root, ops).Tick(_ => Read(running: 16), default);

        Assert.Equal(["job-0", "job-huge", "job-1"], ops.Jobs(0).Select(j => j.Id));
        var huge = ops.Jobs(0)[1];
        Assert.Equal(OpsReporter.OutcomeChars, huge.Outcome!.Length);
        Assert.StartsWith("failed: push refused: ", huge.Outcome);
        Assert.True(Encoding.UTF8.GetByteCount(ops.Bodies[0]) <= new OpsOptions().MaxBytes);
    }

    [Fact]
    public async Task ALimitConfiguredTooLowStillCarriesJobs()
    {
        var history = History();
        Ran(history, 3);
        var ops = new Ops();
        var options = new HarnessOptions { Machine = "box", Ops = new OpsOptions { Url = "https://ops.example.com/", Token = Token, MaxBytes = 0 } };

        await Reporter(options, history, _root, ops).Tick(_ => Read(running: 16, last: Passed(Board())), default);

        Assert.Equal(["job-0", "job-1", "job-2"], ops.Jobs(0).Select(j => j.Id));
        Assert.NotNull(Body(ops, 0).Status.Last!.Board);
    }

    [Fact]
    public async Task AnAcceptedReportSettlesItsJobsAndTheNextOneCarriesOnlyNewOnes()
    {
        var history = History();
        Ran(history, 2);
        var ops = new Ops();
        var reporter = Reporter(history, _root, ops);

        await reporter.Tick(_ => Read(), default);
        Ran(history, 1, from: 2);
        await reporter.Tick(_ => Read(), default);
        await reporter.Tick(_ => Read(), default);

        Assert.Equal(["job-0", "job-1"], ops.Jobs(0).Select(j => j.Id));
        Assert.Equal(["job-2"], ops.Jobs(1).Select(j => j.Id));
        Assert.Empty(ops.Jobs(2));
    }

    [Theory]
    [InlineData("<html><body>Sign in</body></html>", "text/html")]
    [InlineData("""["jobs"]""", "application/json")]
    public async Task ASuccessWhoseBodyIsNotOpsReplySettlesNoJobAndCostsOneWarningWithItsStatusAndContentType(string page, string type)
    {
        var history = History();
        Ran(history, 2);
        var ops = new Ops { Reply = page, Type = type };
        var warnings = new Warnings();
        var reporter = Reporter(history, _root, ops, warnings);

        await reporter.Tick(_ => Read(), default);
        ops.Reply = null;
        await reporter.Tick(_ => Read(), default);
        await reporter.Tick(_ => Read(), default);

        Assert.Equal(["job-0", "job-1"], ops.Jobs(1).Select(j => j.Id));
        Assert.Empty(ops.Jobs(2));
        var warned = Assert.Single(warnings.Texts);
        Assert.Contains("200", warned, StringComparison.Ordinal);
        Assert.Contains(type, warned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterRefusalsTheReportsCatchUpInPiecesUnderTheLimitUntilNothingIsOwed()
    {
        var history = History();
        Ran(history, 400);
        var ops = new Ops();
        ops.Answers.AddRange([HttpStatusCode.ServiceUnavailable, HttpStatusCode.Forbidden]);
        var reporter = Reporter(history, _root, ops);

        for (var tick = 0; tick < 12; tick++)
        {
            await reporter.Tick(_ => Read(last: Passed(Board())), default);
        }

        Assert.All(ops.Bodies, b => Assert.True(Encoding.UTF8.GetByteCount(b) <= new OpsOptions().MaxBytes));
        var accepted = Enumerable.Range(2, ops.Bodies.Count - 2).SelectMany(ops.Jobs).Select(j => j.Id).ToList();
        Assert.Equal(Enumerable.Range(0, 400).Select(n => $"job-{n}"), accepted);
        Assert.True(ops.Jobs(2).Count < 400, "the first accepted report is one piece, not all of them");
        Assert.Empty(ops.Jobs(ops.Bodies.Count - 1));
        Assert.All(ops.Bodies, b => Assert.Equal(6, JsonSerializer.Deserialize<HarnessReport>(b, JsonSerializerOptions.Web)!.Status.Last!.Board!.Held.Count));
    }

    [Fact]
    public async Task AJobTrimmedOffTheListIsNoLongerOwed()
    {
        var history = History();
        Ran(history, 10);
        var ops = new Ops();
        ops.Answers.Add(HttpStatusCode.ServiceUnavailable);
        var reporter = Reporter(history, _root, ops);

        await reporter.Tick(_ => Read(), default);
        var later = 10 + (int)JobHistory.Keep.TotalMinutes;
        Ran(history, 500, from: later);
        for (var tick = 0; tick < 6; tick++)
        {
            await reporter.Tick(_ => Read(), default);
        }

        var sent = Enumerable.Range(1, ops.Bodies.Count - 1).SelectMany(ops.Jobs).Select(j => j.Id).ToList();
        Assert.Equal(500, sent.Count);
        Assert.DoesNotContain("job-9", sent);
        Assert.Equal($"job-{later}", sent[0]);
    }

    [Fact]
    public async Task AHarnessNeverAcceptedOwesEveryEndedJobItsListHolds()
    {
        var history = History();
        Ran(history, 500);
        var ops = new Ops();
        var reporter = Reporter(history, _root, ops);

        for (var tick = 0; tick < 6; tick++)
        {
            await reporter.Tick(_ => Read(), default);
        }

        var sent = Enumerable.Range(0, ops.Bodies.Count).SelectMany(ops.Jobs).Select(j => j.Id).ToList();
        Assert.Equal(Enumerable.Range(0, 500).Select(n => $"job-{n}"), sent);
        Assert.True(ops.Jobs(0).Count < 500, "a full list goes across pieces");
    }

    [Fact]
    public async Task ARefusingOpsCostsOneWarningPerTickAndTheReporterKeepsTicking()
    {
        var history = History();
        Ran(history, 1);
        var ops = new Ops();
        ops.Answers.AddRange([HttpStatusCode.InternalServerError, HttpStatusCode.Unauthorized, HttpStatusCode.BadGateway]);
        var warnings = new Warnings();
        var reporter = Reporter(history, _root, ops, warnings);

        for (var tick = 0; tick < 3; tick++)
        {
            await reporter.Tick(_ => Read(), default);
        }
        await reporter.Tick(_ => throw new HttpRequestException("connection refused"), default);

        Assert.Equal(4, warnings.Count);
        Assert.Equal(3, ops.Bodies.Count);
        Assert.All(ops.Bodies, b => Assert.Single(JsonSerializer.Deserialize<HarnessReport>(b, JsonSerializerOptions.Web)!.Jobs!));
    }

    [Fact]
    public async Task ALongQueueGoesWithoutItsPlannedItemsAndTheReportKeepsTheAndonAndWhatItWouldTake()
    {
        var item = new WorkItem(WorkKind.Dev, 5512, null, "rest", "rest", Worker: "develop");
        var andon = new Andon("Optical", 5488, DateTimeOffset.UtcNow, "the cut");
        var plan = new Plan([.. Enumerable.Repeat(item, 2000)], [], ["a note"]) { Andon = [andon] };
        var last = new Pass(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2), plan, [item], [], null);
        var ops = new Ops();

        await Reporter(History(), _root, ops).Tick(_ => Read(last: last), default);

        Assert.True(Encoding.UTF8.GetByteCount(ops.Bodies[0]) <= new OpsOptions().MaxBytes);
        var sent = Body(ops, 0).Status.Last!;
        Assert.Empty(sent.Plan!.Items);
        Assert.Equal(5488, Assert.Single(sent.Plan.Andon).Story);
        Assert.Equal(5512, Assert.Single(sent.WouldTake).Story);
    }

    [Fact]
    public async Task EverySlotBusyAndAFullPieceOfJobsStayUnderTheCeilingWithNoToken()
    {
        var history = History();
        Ran(history, 500);
        var ops = new Ops();
        var (board, read) = Asked();
        var status = (await read(default)).Status;
        var options = Forty();

        await Reporter(options, history, _root, ops, board: board).Tick(_ => Read(running: 16, last: status.Last), default);

        Assert.True(Encoding.UTF8.GetByteCount(ops.Bodies[0]) <= new OpsOptions().MaxBytes);
        Assert.NotEmpty(ops.Jobs(0));
        Assert.Equal(4107, Assert.Single(Body(ops, 0).Rulings!).Story);
        // Every setting of the forty workers, with its bounds.
        var settings = Body(ops, 0).Settings!;
        Assert.Equal(0, settings.Missing);
        Assert.Equal(options.Workers.Keys.Order(StringComparer.Ordinal), settings.All().Where(s => s.Path.EndsWith(".DailyCap", StringComparison.Ordinal) && (s.Floor, s.Ceiling) == (1, 1000)).Select(s => s.Path.Split('.')[1]));
        Assert.Equal(16, JsonSerializer.Deserialize<HarnessReport>(ops.Bodies[0], JsonSerializerOptions.Web)!.Status.Running.Count);
        Assert.Equal(Token, ops.Tokens[0]);
        Assert.DoesNotContain(Token, ops.Bodies[0]);
    }

    [Fact]
    public async Task ARestartAfterAnUnacceptedPostSendsTheOwedJobs()
    {
        var history = History();
        Ran(history, 3);
        var ops = new Ops();
        ops.Answers.Add(HttpStatusCode.ServiceUnavailable);
        await Reporter(history, _root, ops).Tick(_ => Read(), default);
        await Reporter(history, _root, ops).Tick(_ => Read(), default);

        var again = new Ops();
        await Reporter(History(), _root, again).Tick(_ => Read(), default);

        Assert.Equal(["job-0", "job-1", "job-2"], ops.Jobs(1).Select(j => j.Id));
        Assert.Empty(again.Jobs(0));
    }

    // A board with story 4107 on `ruling`, asked twice, and its report read.
    static (MemoryBoard Board, Func<CancellationToken, Task<HarnessReport>> Read) Asked()
    {
        var board = new MemoryBoard();
        var card = board.Add(4107, "the report carries the board", stage: "Ready", labels: "ruling");
        card.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "first", "harness", 11));
        card.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "which one?", "harness", 12));
        // Held by a hand and blocked, said on and never asked (K2).
        board.Add(8, "story 8", stage: "Review", labels: [Labels.Hand, Labels.Blocked]).Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "waits for a hand", "harness", 13));
        board.Add(2, "story 2", stage: "Backlog", labels: "blocked").Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "blocked by #1", "harness", 14));
        return (board, _ => Read(last: Passed(Held())));
    }

    static string Reply(params RulingAnswer[] answers)
    {
        return JsonSerializer.Serialize(new HarnessReply { Answers = answers }, JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task AReportCarriesEachStoryOnRulingWithItsNewestComment()
    {
        var ops = new Ops();
        var (board, read) = Asked();

        await Reporter(History(), _root, ops, board: board).Tick(read, default);

        var ask = Assert.Single(Body(ops, 0).Rulings!);
        Assert.Equal(new RulingAsk(4107, "the report carries the board", 12, "which one?"), ask);
    }

    [Fact]
    public async Task AnAnswerForTheQuestionStillAskedIsPostedTheRulingLiftedAndItsOutcomeReported()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "Option 2. — Ana (Ops)")) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        var card = board.Cards[4107];
        Assert.Contains("Option 2. — Ana (Ops)", card.Comments[^1].Body);
        Assert.DoesNotContain("ruling", card.Labels);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Posted)], Body(ops, 1).Answered);
        // The harness's login took it off for a person: a hand's lift.
        Assert.DoesNotContain(card.Comments, c => c.Body.Contains("harness:lifting"));
        Assert.NotNull(await board.LastLift(4107, new Markers("reviewer"), "harness"));
    }

    [Theory]
    [InlineData("""{ "Bash": "/tmp/x", "Agents": -1 }""", "Agents,Bash")]
    [InlineData("""["no", "set"]""", "")]
    public async Task AnAnswerBesideRefusedSettingsIsPostedAndItsOutcomeReported(string settings, string refused)
    {
        var answers = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "Option 2. — Ana (Ops)"));
        var ops = new Ops { Reply = $$"""{{answers[..^1]}}, "settings": {{settings}}, "act": 7 }""" };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.Contains("Option 2. — Ana (Ops)", board.Cards[4107].Comments[^1].Body);
        Assert.DoesNotContain("ruling", board.Cards[4107].Labels);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Posted)], Body(ops, 1).Answered);
        Assert.Equal(refused, string.Join(',', Body(ops, 1).Settings!.Refused.Select(r => r.Path)));
    }

    // A machine whose limit is short for its workers says how many rows it left out, and still reports.
    [Fact]
    public async Task SettingsThatDoNotFitAreCountedAndTheJobsStillGo()
    {
        var history = History();
        Ran(history, 3);
        var ops = new Ops();
        var options = Forty();
        options.Ops.MaxBytes = 0;

        await Reporter(options, history, _root, ops).Tick(_ => Read(running: 16, last: Passed(Board())), default);

        Assert.True(Encoding.UTF8.GetByteCount(ops.Bodies[0]) <= OpsReporter.MinBytes);
        Assert.NotEmpty(ops.Jobs(0));
        var settings = Body(ops, 0).Settings!;
        Assert.True(settings.Missing > 0);
        Assert.Equal(45, settings.Missing + settings.Tables.Sum(t => t.Rows.Count));
    }

    [Fact]
    public async Task AReportNamesEverySettingWithItsValueItsOwnerAndItsBounds()
    {
        var root = Path.Combine(_root, "rig");
        Directory.CreateDirectory(root);
        await using var rig = new OpsRig(root);

        await rig.Tick("""{ "Builds": 1, "Workers.release-shop.DailyCap": 4 }""");
        Assert.Equal((3, false), (rig.Reported("Builds").Value.GetInt32(), rig.Reported("Builds").FromOps));
        await rig.Tick();

        var builds = rig.Reported("Builds");
        Assert.Equal((SettingType.Int, 1, true, 1d, 1000d), (builds.Type, builds.Value.GetInt32(), builds.FromOps, builds.Floor!.Value, builds.Ceiling!.Value));
        Assert.Equal((5, false), (rig.Reported("Agents").Value.GetInt32(), rig.Reported("Agents").FromOps));
        // A worker that is off is named, and one that sets no Minutes or Every reads its type's.
        Assert.False(rig.Reported("Workers.release-shop.Enabled").Value.GetBoolean());
        Assert.Equal((4, true), (rig.Reported("Workers.release-shop.DailyCap").Value.GetInt32(), rig.Reported("Workers.release-shop.DailyCap").FromOps));
        Assert.Equal(WorkerTypes.All["Release"].Minutes, rig.Reported("Workers.release-shop.Minutes").Value.GetInt32());
        Assert.Equal((60, 5), (rig.Reported("Workers.watch.Every").Value.GetInt32(), rig.Reported("Workers.watch.MaxStories").Value.GetInt32()));
        Assert.Equal("0 2 * * *", rig.Reported("Workers.release-shop.When.Schedule").Value.GetProperty("start").GetString());
        Assert.Equal("cpu-free", Assert.Single(rig.Reported("Workers.verify-pr.When.Use").Value.EnumerateArray()).GetString());
        Assert.Equal(60, rig.Reported("Conditions.cpu-free.Cpu").Value.GetProperty("below").GetInt32());
        // Every one named is one Ops may change, and none of the machine's own is.
        var named = rig.Reports[^1].Settings!.All().Select(s => s.Path).ToList();
        Assert.Equal(OpsCatalog.Tables.Sum(t => t.Columns.Count * t.RowsOf(rig.Options).Count()), named.Distinct().Count());
        Assert.All(named, path => OpsCatalog.Find(rig.Options, path));
    }

    [Fact]
    public async Task AnAnswerToAQuestionThatMovedOnComesBackStaleAndPostsNothing()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 11, "late")) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.Equal(2, board.Cards[4107].Comments.Count);
        Assert.Contains("ruling", board.Cards[4107].Labels);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Stale)], Body(ops, 1).Answered);
    }

    [Fact]
    public async Task AnAnswerForAStoryNoLongerOnRulingComesBackStale()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "late")) };
        var (board, read) = Asked();
        board.Cards[4107].Labels.Remove("ruling");
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.Equal(2, board.Cards[4107].Comments.Count);
        Assert.Equal(AnswerOutcome.Stale, Body(ops, 1).Answered![0].Result);
    }

    [Fact]
    public async Task AnOutcomeIsReportedUntilOpsAcceptsAReportAndOnceAfter()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "ok")) };
        ops.Answers.AddRange([HttpStatusCode.OK, HttpStatusCode.BadGateway]);
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);
        await reporter.Tick(read, default);
        ops.Reply = null;
        await reporter.Tick(read, default);

        Assert.Empty(Body(ops, 0).Answered!);
        Assert.Single(Body(ops, 1).Answered!);
        Assert.Single(Body(ops, 2).Answered!);
        Assert.True(Body(ops, 3).Answered is null or { Count: 0 });
    }

    [Fact]
    public async Task AnAnswerThatCannotBePostedIsReportedFailedWithItsReason()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 99, 1, "ok")) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        var outcome = Assert.Single(Body(ops, 1).Answered!);
        Assert.Equal(AnswerOutcome.Failed, outcome.Result);
        Assert.NotEmpty(outcome.Reason!);
    }

    [Fact]
    public async Task ALiftTheBoardRefusesIsTriedAgainAndTheAnswerComesBackPosted()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "Option 2.")) };
        var (board, read) = Asked();
        board.RemovalsRefused = OpsReporter.LiftTries - 1;
        var reporter = Reporter(History(), _root, ops, board: board);
        reporter.LiftWait = TimeSpan.Zero;

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.DoesNotContain("ruling", board.Cards[4107].Labels);
        Assert.Equal(3, board.Cards[4107].Comments.Count);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Posted)], Body(ops, 1).Answered);
    }

    [Fact]
    public async Task AnAnswerPostedWhoseRulingStaysOnIsFailedSayingSoAndHandedAgainItOnlyLifts()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, "Option 2.")) };
        var (board, read) = Asked();
        board.RemovalsRefused = OpsReporter.LiftTries;
        var reporter = Reporter(History(), _root, ops, board: board);
        reporter.LiftWait = TimeSpan.Zero;

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        var failed = Assert.Single(Body(ops, 1).Answered!);
        Assert.Equal(AnswerOutcome.Failed, failed.Result);
        Assert.Contains("the answer was posted, but `ruling` was not lifted", failed.Reason, StringComparison.Ordinal);
        Assert.Contains("ruling", board.Cards[4107].Labels);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.DoesNotContain("ruling", board.Cards[4107].Labels);
        Assert.Equal(3, board.Cards[4107].Comments.Count);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Posted)], Body(ops, 3).Answered);
    }

    [Fact]
    public async Task ANullAmongTheAnswersIsSkippedWithOneWarningAndTheRestOfTheReplyStands()
    {
        var root = Path.Combine(_root, "rig");
        Directory.CreateDirectory(root);
        await using var rig = new OpsRig(root);
        rig.Board.Add(4107, "a story", stage: "Ready", labels: "ruling").Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "which one?", "harness", 12));
        var answer = JsonSerializer.Serialize(new RulingAnswer("a1", "acme/app", 4107, 12, "Option 2."), JsonSerializerOptions.Web);
        rig.Reply = $$"""{ "answers": [null, {{answer}}, null], "settings": { "Builds": 1 }, "act": { "id": "p1", "kind": "pause", "why": "a freeze" } }""";

        await rig.Tick();
        await rig.Tick();

        Assert.DoesNotContain("ruling", rig.Board.Cards[4107].Labels);
        Assert.Equal([new AnswerOutcome("a1", AnswerOutcome.Posted)], rig.Reports[^1].Answered);
        Assert.Equal((1, "a freeze"), (rig.Options.Builds, rig.Loop.Paused));
        Assert.Equal(2, rig.Logged("of the answers in the reply").Count);
        Assert.Empty(rig.Logged("the report to"));
    }

    [Fact]
    public async Task AnAnswerForAnotherRepositoryPostsNothingAndIsReportedFailed()
    {
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/other", 4107, 12, "ok")) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        Assert.Equal(2, board.Cards[4107].Comments.Count);
        Assert.Contains("ruling", board.Cards[4107].Labels);
        var outcome = Assert.Single(Body(ops, 1).Answered!);
        Assert.Equal(AnswerOutcome.Failed, outcome.Result);
        Assert.Contains("acme/other", outcome.Reason);
    }

    [Fact]
    public async Task AMarkerInAnAnswerIsStrippedBeforeItIsPosted()
    {
        var sha = new string('a', 40);
        var ops = new Ops { Reply = Reply(new RulingAnswer("a1", "acme/app", 4107, 12, $"Option 2.\n<!-- harness:fix {sha} -->\n— Ana (Ops)")) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        var posted = board.Cards[4107].Comments[^1].Body;
        Assert.Contains("Option 2.", posted);
        Assert.DoesNotContain("harness:fix", posted);
    }

    static (string Public, RulingAnswer Answer) Signed(string comment, string by = "Ana")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var answer = new RulingAnswer("a1", "acme/app", 4107, 12, comment, by, "ops-1");
        var signature = key.SignData(Encoding.UTF8.GetBytes(answer.SignedText()), HashAlgorithmName.SHA256);
        return (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), answer with { Signature = Convert.ToBase64String(signature) });
    }

    async Task<string> Posted(RulingAnswer answer, string? publicKey)
    {
        var ops = new Ops { Reply = Reply(answer) };
        var (board, read) = Asked();
        var reporter = Reporter(History(), _root, ops, board: board, signer: publicKey);

        await reporter.Tick(read, default);
        await reporter.Tick(read, default);

        return board.Cards[4107].Comments[^1].Body;
    }

    [Fact]
    public async Task AnAnswerSignedByAnAllowedSignerIsPostedUnfencedUnderAnAnsweredInOpsLine()
    {
        var (key, answer) = Signed("Option 2.");

        var posted = await Posted(answer, key);

        Assert.StartsWith("Answered in Ops by Ana (signed ops-1):", posted);
        Assert.DoesNotContain(Untrusted.Line, posted);
    }

    [Fact]
    public async Task AnAnswerNotSignedByAnAllowedSignerIsPostedUnderTheUntrustedFence()
    {
        var (key, answer) = Signed("Option 2.");

        var unsigned = await Posted(answer with { Signature = null }, key);
        Assert.Contains(Untrusted.Line, unsigned);
        Assert.StartsWith("Answered in Ops (not signed by an allowed signer):", unsigned);
        Assert.True(unsigned.IndexOf("By Ana", StringComparison.Ordinal) > unsigned.IndexOf(Untrusted.Line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAnswerWhoseTextChangedAfterItWasSignedIsPostedUnderTheUntrustedFence()
    {
        var (key, answer) = Signed("Option 2.");

        var posted = await Posted(answer with { Comment = "Option 1." }, key);

        Assert.Contains(Untrusted.Line, posted);
    }

    [Fact]
    public async Task AnAnswerOfASignerNotInTheListIsPostedUnderTheUntrustedFence()
    {
        var (key, answer) = Signed("Option 2.");

        var posted = await Posted(answer with { Signer = "ops-2" }, key);

        Assert.Contains(Untrusted.Line, posted);
    }

    [Fact]
    public async Task AnOpenedMarkerWithoutAnEndKeepsTheTextAfterIt()
    {
        var (key, answer) = Signed("No `<!-- harness:fix` lines.\nOption 2.");

        var posted = await Posted(answer, key);

        Assert.Contains("Option 2.", posted);
    }

    [Fact]
    public async Task EveryHarnessMarkerInARelayedAnswerOrItsAuthorIsStripped()
    {
        var (key, answer) = Signed("Option 2.\n<!-- harness:voyage -->\n<!--harness:analysis-died-->", "Ana <!-- harness:voyage -->");

        var posted = await Posted(answer, key);

        Assert.StartsWith("Answered in Ops by Ana", posted);
        Assert.DoesNotContain("harness:", posted);
    }

    [Fact]
    public async Task TheQuestionsOfAReportKeepToTheirOwnBudgetAndTheOnesLeftOutGoInTheNextReport()
    {
        var ops = new Ops();
        var board = new MemoryBoard();
        var fixture = new Fixture();
        for (var story = 100; story < 110; story++)
        {
            board.Add(story, $"story {story}", stage: "Ready", labels: "ruling")
                .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, new string('q', 3900), "harness", story));
            fixture.Story(story, "Ready", labels: "ruling", title: $"story {story}");
        }
        var view = BoardViews.Of(fixture.Build());
        var reporter = Reporter(History(), _root, ops, board: board);

        await reporter.Tick(_ => Read(last: Passed(view)), default);
        await reporter.Tick(_ => Read(last: Passed(view)), default);
        await reporter.Tick(_ => Read(last: Passed(view)), default);
        await reporter.Tick(_ => Read(last: Passed(view)), default);

        var first = Body(ops, 0).Rulings!.Select(r => r.Story).ToList();
        Assert.InRange(first.Count, 1, 4);
        Assert.All(ops.Bodies, b => Assert.True(Encoding.UTF8.GetByteCount(b) <= new OpsOptions().MaxBytes));
        Assert.Empty(first.Intersect(Body(ops, 1).Rulings!.Select(r => r.Story)));
        Assert.Equal(10, ops.Bodies.SelectMany((_, n) => Body(ops, n).Rulings!.Select(r => r.Story)).Distinct().Count());
    }

    [Fact]
    public async Task AQuestionIsCutToItsLimitAndLosesItsStoryMarkers()
    {
        var ops = new Ops();
        var (board, read) = Asked();
        var sha = new string('b', 40);
        board.Cards[4107].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"<!-- harness:fix {sha} -->\n{new string('x', 5000)}", "harness", 13));

        await Reporter(History(), _root, ops, board: board).Tick(read, default);

        var ask = Assert.Single(Body(ops, 0).Rulings!);
        Assert.True(ask.Body.Length <= OpsReporter.QuestionChars);
        Assert.DoesNotContain("harness:fix", ask.Body);
    }
}
