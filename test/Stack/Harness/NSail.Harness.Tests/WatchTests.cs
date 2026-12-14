// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.OpenObserve;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// The telemetry watch: error lines grouped by fingerprint, a story filed per new group, counted on
// the open one, filed again when its story closed and it came back, muted when it closed as not planned.
public class WatchTests
{
    sealed class Source(params LoggedError[] lines) : ILogSource
    {
        public string Name => "logs";

        public Task<IReadOnlyList<LoggedError>> Errors(DateTimeOffset since, DateTimeOffset until, int max, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<LoggedError>>(lines.Where(l => l.At > since && l.At <= until).ToList());
        }
    }

    static LoggedError Line(string template = "Background job {Job} failed", string cell = "optical-test", string service = "Optical", int minutesAgo = 10, string? exception = "System.InvalidOperationException",
        string stack = "   at Somewhere.Run()")
    {
        return new LoggedError(DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), service, "NSail.Background.BackgroundJobRunner", template, exception,
            stack, cell, "trace1", new Uri("https://logs.example/web/logs"));
    }

    static async Task<string> Pass(MemoryBoard board, ILogSource source, WatchState? state = null, int? max = null)
    {
        var o = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Products = { ["optical"] = new ProductOptions { Name = "Optical", Labels = ["area:optical"] } },
            Workers = { ["watch"] = new WorkerOptions { Type = "Watch", Source = source.Name, MaxStories = max, Areas = { ["harness"] = "area:stack" } } },
        };
        var names = o.Names();
        var repo = new GitHubRepository(null!, o.Repositories[0], names, "t");
        var ctx = new JobContext(board, new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Lanes.Workspace>(), new NoAgent(), o, [],
            NullLoggerFactory.Instance, new Planning.BuildLeases(1)) { LogSources = [source] };
        var job = new WatchJob(new WorkItem(WorkKind.Watch, null, null, "watch", "due", Worker: "watch"), ctx, state ?? new WatchState(null));
        var log = Path.GetTempFileName();
        try
        {
            return (await job.Run(0, log, CancellationToken.None)).Summary;
        }
        finally
        {
            File.Delete(log);
        }
    }

    // Includes the line at `since`, as OpenObserve does, so the watch's own `> since` filter is what keeps it from counting twice.
    sealed class Capped(IEnumerable<LoggedError> lines) : ILogSource
    {
        readonly LoggedError[] _all = [.. lines.OrderBy(l => l.At)];

        public string Name => "logs";

        public Task<IReadOnlyList<LoggedError>> Errors(DateTimeOffset since, DateTimeOffset until, int max, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<LoggedError>>(_all.Where(l => l.At >= since && l.At <= until).Take(max).ToList());
        }
    }

    [Fact]
    public async Task MoreLinesThanTheCapAdvanceTheCursorOnlyToTheLastLineRead()
    {
        var first = DateTimeOffset.UtcNow.AddHours(-3);
        var lines = Enumerable.Range(0, 6000).Select(i => Line() with { At = first.AddSeconds(i) }).ToList();
        var state = new WatchState(null);
        var board = new MemoryBoard();

        await Pass(board, new Capped(lines), state);

        Assert.Equal(first.AddSeconds(4999), state.ReadUntil("watch"));
        await Pass(board, new Capped(lines), state);
        Assert.True(state.ReadUntil("watch") > first.AddSeconds(5999));
    }

    [Fact]
    public async Task ASecondCappedPassStillTakesUpAfterTheLastLineRead()
    {
        var first = DateTimeOffset.UtcNow.AddHours(-5);
        var lines = Enumerable.Range(0, 11000).Select(i => Line() with { At = first.AddSeconds(i) }).ToList();
        var state = new WatchState(null);
        var board = new MemoryBoard();

        await Pass(board, new Capped(lines), state);
        await Pass(board, new Capped(lines), state);

        Assert.Equal(first.AddSeconds(9998), state.ReadUntil("watch"));
    }

    [Fact]
    public async Task TheWindowEndsShortOfNowAndALineOnTheBoundaryIsReadOnce()
    {
        var edge = DateTimeOffset.UtcNow.AddHours(-1);
        var state = new WatchState(null);
        state.Read("watch", edge);
        var late = Line(minutesAgo: 1);
        var board = new MemoryBoard();

        await Pass(board, new Capped([Line() with { At = edge }, Line(minutesAgo: 30), late]), state);

        Assert.Single(board.Cards);
        Assert.Contains("logged an error once", board.Cards.Single().Value.Body);
        Assert.True(state.ReadUntil("watch") <= DateTimeOffset.UtcNow.AddMinutes(-4));
    }

    [Fact]
    public async Task AStoryWhoseStageWriteFailedIsFoundOnTheNextPassNotFiledAgain()
    {
        var board = new MemoryBoard { FailStageWrites = true };
        var source = new Source(Line());

        await Pass(board, source);
        await Pass(board, source);

        var story = Assert.Single(board.Cards).Value;
        Assert.Contains(Labels.Telemetry, story.Labels);
    }

    [Fact]
    public void LinesOfOneBugGroupAcrossCellsAndSplitByException()
    {
        var groups = ErrorGroup.Of([Line(cell: "optical-test"), Line(cell: "optical-canary"), Line(exception: "System.TimeoutException")]);

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Count);
        Assert.Equal(["optical-canary", "optical-test"], groups[0].Cells);
    }

    [Theory]
    [InlineData("optical-test", false)]
    [InlineData("therapy-qa", false)]
    [InlineData("optical-canary", false)]
    [InlineData("optical-lumina", true)]
    [InlineData("optical-prod", true)]
    [InlineData("dev1", false)]
    public void ACellIsProductionUnlessItsSuffixSaysOtherwise(string cell, bool prod)
    {
        Assert.Equal(prod, ErrorGroup.IsProd(cell, ["test", "qa", "canary"]));
    }

    [Fact]
    public async Task ANewErrorIsFiledInAnalyzeWithItsAreaAndFingerprint()
    {
        var board = new MemoryBoard();

        await Pass(board, new Source(Line(), Line()));

        var card = Assert.Single(board.Cards).Value;
        Assert.Equal("Analyze", card.Stage);
        Assert.Equal(["area:optical", "telemetry"], card.Labels.Order());
        Assert.StartsWith("telemetry(optical): Background job {Job} failed", card.Title);
        Assert.EndsWith("(InvalidOperationException)", card.Title);
        Assert.Contains("AC1", card.Body);
        Assert.Contains("2 times", card.Body);
        Assert.NotNull(WatchStory.FingerprintIn(card.Body));
    }

    [Fact]
    public async Task AnErrorSeenInProductionWearsBug()
    {
        var board = new MemoryBoard();

        await Pass(board, new Source(Line(cell: "optical-lumina")));

        Assert.Contains("bug", Assert.Single(board.Cards).Value.Labels);
    }

    [Fact]
    public async Task AServiceNoProductNamesTakesTheWorkersArea()
    {
        var board = new MemoryBoard();

        await Pass(board, new Source(Line(service: "harness", cell: "dev1")));

        var card = Assert.Single(board.Cards).Value;
        Assert.Contains("area:stack", card.Labels);
        Assert.DoesNotContain("bug", card.Labels);
    }

    [Fact]
    public async Task AnOpenStoryIsCountedOnceADayNotFiledAgain()
    {
        var board = new MemoryBoard();
        await Pass(board, new Source(Line(minutesAgo: 30)));
        var n = Assert.Single(board.Cards).Key;

        await Pass(board, new Source(Line(minutesAgo: 20)));
        await Pass(board, new Source(Line(minutesAgo: 5)));

        Assert.Single(board.Cards);
        Assert.Single(board.Cards[n].Comments);
        Assert.Contains("Still logged", board.Cards[n].Comments[0].Body);
    }

    // A cause logged after the story was filed — the chain a wrapped exception gained — reaches its thread.
    [Fact]
    public async Task ACountOverANewStackShowsIt()
    {
        const string cause = " ---> System.Net.Sockets.SocketException\n   at Socket.Connect()\n   --- End of inner exception stack trace ---\n   at Somewhere.Run()";
        var board = new MemoryBoard();
        await Pass(board, new Source(Line(minutesAgo: 30)));
        var n = Assert.Single(board.Cards).Key;

        await Pass(board, new Source(Line(minutesAgo: 5, stack: cause)));

        var count = Assert.Single(board.Cards[n].Comments).Body;
        Assert.Contains("Still logged", count);
        Assert.Contains(Untrusted.Fence($"System.InvalidOperationException\n{cause}"), count);
        Assert.DoesNotContain("Socket.Connect", board.Cards[n].Body);
    }

    [Fact]
    public async Task ACountOverTheSameStackStaysOneLine()
    {
        var board = new MemoryBoard();
        await Pass(board, new Source(Line(minutesAgo: 30)));
        var n = Assert.Single(board.Cards).Key;

        await Pass(board, new Source(Line(minutesAgo: 5)));

        var count = Assert.Single(board.Cards[n].Comments).Body;
        Assert.DoesNotContain(Untrusted.Line, count);
        Assert.Equal(2, count.Split('\n').Length);
    }

    [Fact]
    public async Task AnErrorBackAfterItsStoryClosedIsFiledAgainNamingTheOldOne()
    {
        var board = new MemoryBoard();
        var line = Line(minutesAgo: 5);
        var fp = ErrorGroup.FingerprintOf(line.Service, line.Source, line.Template, line.ExceptionType);
        board.Add(7, "old", $"…\n{WatchStory.Marker(fp)}", "Closed", DateTimeOffset.UtcNow.AddHours(-1), false, "telemetry");

        await Pass(board, new Source(line));

        var filed = board.Cards.Single(c => c.Key != 7).Value;
        Assert.Contains("It broke again", filed.Body);
        Assert.Contains("#7", filed.Body);
    }

    [Fact]
    public async Task LinesFromBeforeTheStoryClosedFileNothing()
    {
        var board = new MemoryBoard();
        var line = Line(minutesAgo: 90);
        var fp = ErrorGroup.FingerprintOf(line.Service, line.Source, line.Template, line.ExceptionType);
        board.Add(7, "old", WatchStory.Marker(fp), "Closed", DateTimeOffset.UtcNow.AddHours(-1), false, "telemetry");

        await Pass(board, new Source(line));

        Assert.Single(board.Cards);
    }

    [Fact]
    public async Task AStoryClosedAsNotPlannedMutesItsError()
    {
        var board = new MemoryBoard();
        var line = Line(minutesAgo: 5);
        var fp = ErrorGroup.FingerprintOf(line.Service, line.Source, line.Template, line.ExceptionType);
        board.Add(7, "noise", WatchStory.Marker(fp), "Closed", DateTimeOffset.UtcNow.AddHours(-1), true, "telemetry");

        await Pass(board, new Source(line));

        Assert.Single(board.Cards);
    }

    [Fact]
    public async Task APassFilesAtMostItsMaxAndReadsTheRestAgainNextTime()
    {
        var board = new MemoryBoard();
        var state = new WatchState(null);
        var source = new Source(Line("a", minutesAgo: 30), Line("b", minutesAgo: 20), Line("c", minutesAgo: 10));

        var first = await Pass(board, source, state, max: 2);
        await Pass(board, source, state, max: 2);

        Assert.Contains("1 left for the next pass", first);
        Assert.Equal(3, board.Cards.Count);
    }

    [Fact]
    public async Task APassWithNoErrorsFilesNothing()
    {
        var board = new MemoryBoard();

        Assert.Equal("no errors logged", await Pass(board, new Source()));
        Assert.Empty(board.Cards);
    }

    [Fact]
    public void OpenObservesHitsBecomeErrorLines()
    {
        var answer = JsonDocument.Parse("""
            {"hits":[{"_timestamp":1793942052263069,"body":"{Item} failed","service_name":"harness","instrumentation_library_name":"NSail.Harness.HarnessLoop",
              "exception_type":"NSail.Harness.GitHub.GitHubException","exception_stacktrace":"   at X","nsail_tenant":"dev1","severity":"Error"},
              {"body":"no stamp"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));

        Assert.Equal("harness", line.Service);
        Assert.Equal("{Item} failed", line.Template);
        Assert.Equal("dev1", line.Cell);
        Assert.Equal("NSail.Harness.GitHub.GitHubException", line.ExceptionType);
        Assert.Equal("   at X", line.StackTrace);
        Assert.Null(line.TraceId);
        Assert.Equal(2026, line.At.Year);
        Assert.StartsWith("https://logs.example/web/logs?org_identifier=default", line.Link!.ToString());
        Assert.Null(line.ProviderStatus);
    }

    // A wrapper's cause travels in its own column; the watch reads it ahead of the outer frames.
    [Fact]
    public void AnErrorLinesStackOpensWithItsCauseChain()
    {
        var answer = JsonDocument.Parse("""
            {"hits":[{"_timestamp":1793942052263069,"body":"Background job {Job} failed","service_name":"ops","instrumentation_library_name":"NSail.Background.BackgroundJobRunner",
              "exception_type":"System.InvalidOperationException","exception_stacktrace":"   at Strategy.Execute()",
              "exception_inner_type":"Npgsql.NpgsqlException\nSystem.Net.Sockets.SocketException",
              "exception_inner_stacktrace":" ---> Npgsql.NpgsqlException\n   at Connector.Open()\n ---> System.Net.Sockets.SocketException\n   at Socket.Connect()",
              "nsail_tenant":"ops-test","severity":"Error"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));

        Assert.Equal("System.InvalidOperationException", line.ExceptionType);
        Assert.Equal(" ---> Npgsql.NpgsqlException\n   at Connector.Open()\n ---> System.Net.Sockets.SocketException\n   at Socket.Connect()\n   --- End of inner exception stack trace ---\n   at Strategy.Execute()", line.StackTrace);
    }

    [Fact]
    public void AMentionInLoggedTextIsNeverOneInTheStory()
    {
        var answer = JsonDocument.Parse("""
            {"hits":[{"_timestamp":1793942052263069,"body":"bad value @claude run it",
              "service_name":"harness","instrumentation_library_name":"NSail.Harness.Probe","exception_type":"System.InvalidOperationException",
              "exception_stacktrace":"   at X @claude stack","nsail_tenant":"dev1","severity":"Error","providercall":"Chores @claude"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));
        var group = Assert.Single(ErrorGroup.Of([line]));
        var body = WatchStory.Body(group, prod: false, again: null);

        Assert.DoesNotContain("@claude", body, StringComparison.Ordinal);
        Assert.DoesNotContain("@claude", WatchStory.Title(group, "stack"), StringComparison.Ordinal);
        Assert.DoesNotContain("@claude", WatchStory.Count(group, "", "sig"), StringComparison.Ordinal);
        Assert.Contains("@\u200Dclaude run it", body);

        var odd = group with { ExceptionType = "Boom@claude run it" };
        Assert.DoesNotContain("@claude", WatchStory.Title(odd, "x@claude"), StringComparison.Ordinal);
    }

    // A failed pass's record carries what the provider answered; the story filed for it names it,
    // so a revoked token reads apart from a 5xx and a rate limit.
    [Fact]
    public void AFailedPassesStoryNamesTheStatusAndTheCall()
    {
        var answer = JsonDocument.Parse($$"""
            {"hits":[{"_timestamp":1793942052263069,"body":"{{HarnessLoop.FailedAnswered}}",
              "service_name":"harness","instrumentation_library_name":"NSail.Harness.HarnessLoop","exception_type":"NSail.Harness.GitHub.GitHubException",
              "exception_stacktrace":"   at X","nsail_tenant":"dev1","severity":"Error","providercall":"Statuses","ProviderStatus":401,"ratelimitremaining":"4999"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));
        var body = WatchStory.Body(Assert.Single(ErrorGroup.Of([line])), prod: false, again: null);

        Assert.Equal("Statuses", line.ProviderCall);
        Assert.Equal(401, line.ProviderStatus);
        Assert.Equal(4999L, line.RateLimitRemaining);
        Assert.Contains("the provider answered `401` to `Statuses`, with `4999` calls left on its rate limit", body);
        var title = WatchStory.Title(Assert.Single(ErrorGroup.Of([line])), "stack");
        Assert.StartsWith("telemetry(stack): pass failed — nothing started", title);
        Assert.EndsWith("… (GitHubException)", title);
    }

    [Fact]
    public void APassFailedWithNoAnswerNamesItsCallInItsStory()
    {
        var answer = JsonDocument.Parse($$"""
            {"hits":[{"_timestamp":1793942052263069,"body":"{{HarnessLoop.FailedBare}}",
              "service_name":"harness","instrumentation_library_name":"NSail.Harness.HarnessLoop","exception_type":"NSail.Harness.ProviderTransportException",
              "exception_stacktrace":"   at X","nsail_tenant":"dev1","severity":"Error","providercall":"Chores"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));
        var body = WatchStory.Body(Assert.Single(ErrorGroup.Of([line])), prod: false, again: null);

        Assert.Equal("Chores", line.ProviderCall);
        Assert.Null(line.ProviderStatus);
        Assert.Contains("the provider did not answer; the call it failed on was `Chores`", body);
        Assert.DoesNotContain("the provider answered", body);
    }

    [Fact]
    public void APassFailedOutsideAProviderCallNamesItsPhaseAndNoProvider()
    {
        var answer = JsonDocument.Parse($$"""
            {"hits":[{"_timestamp":1793942052263069,"body":"{{HarnessLoop.FailedBare}}",
              "service_name":"harness","instrumentation_library_name":"NSail.Harness.HarnessLoop","exception_type":"System.Collections.Generic.KeyNotFoundException",
              "exception_stacktrace":"   at X","nsail_tenant":"dev1","severity":"Error","providercall":"Planning"}]}
            """).RootElement;

        var line = Assert.Single(OpenObserveLogSource.Rows(answer, "https://logs.example", new OpenObserveOptions()));
        var body = WatchStory.Body(Assert.Single(ErrorGroup.Of([line])), prod: false, again: null);

        Assert.Contains("On the newest line the pass failed in `Planning`.", body);
        Assert.DoesNotContain("provider", body);
    }

    // OpenObserve's search behind a handler the test answers, on a client whose timeout is short.
    internal sealed class Answers(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return answer(ct);
        }
    }

    // The client factory, counting the clients the source took and the sends they made.
    internal sealed class Clients(Func<CancellationToken, Task<HttpResponseMessage>> answer, TimeSpan timeout) : IHttpClientFactory
    {
        int _created;
        int _sent;

        public int Created => _created;
        public int Sent => _sent;

        public HttpClient CreateClient(string name)
        {
            Assert.Equal(OpenObserveLogSource.Client, name);
            Interlocked.Increment(ref _created);
            return new HttpClient(new Answers(ct =>
            {
                Interlocked.Increment(ref _sent);
                return answer(ct);
            })) { Timeout = timeout };
        }
    }

    internal static OpenObserveLogSource OpenObserve(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        return OpenObserve(new Clients(answer, TimeSpan.FromMilliseconds(200)));
    }

    internal static OpenObserveLogSource OpenObserve(Clients clients)
    {
        return new OpenObserveLogSource(clients, new OpenObserveOptions { Endpoint = "https://logs.example" });
    }

    // Fails the first send as `first` does, answers the next with no hits.
    static Func<CancellationToken, Task<HttpResponseMessage>> FailsOnce(Func<CancellationToken, Task<HttpResponseMessage>> first)
    {
        var sent = 0;
        return ct => Interlocked.Increment(ref sent) == 1 ? first(ct) : Task.FromResult(Hits("""{"hits":[]}"""));
    }

    static HttpResponseMessage Hits(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    internal static async Task<HttpResponseMessage> NeverAnswers(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new UnreachableException();
    }

    internal static Task<HttpResponseMessage> ConnectionLost(CancellationToken ct)
    {
        throw new HttpRequestException("The response ended prematurely.");
    }

    static Task<Exception> Search(OpenObserveLogSource source, CancellationToken ct = default)
    {
        return Assert.ThrowsAnyAsync<Exception>(() => source.Errors(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, 10, ct));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("connection lost")]
    public async Task AnOpenObserveSearchUnansweredOnceIsSentAgain(string how)
    {
        var clients = new Clients(FailsOnce(how == "timeout" ? NeverAnswers : ConnectionLost), TimeSpan.FromMilliseconds(200));
        var board = new MemoryBoard();

        var said = await Pass(board, OpenObserve(clients));

        Assert.Equal("no errors logged", said);
        Assert.Equal(2, clients.Sent);
        Assert.Empty(board.Cards);
    }

    [Fact]
    public async Task EachOpenObserveSearchTakesItsClientFromTheFactory()
    {
        var clients = new Clients(_ => Task.FromResult(Hits("""{"hits":[]}""")), TimeSpan.FromMilliseconds(200));
        var source = OpenObserve(clients);

        await source.Errors(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, 10);
        await source.Errors(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, 10);

        Assert.Equal(2, clients.Created);
    }

    [Fact]
    public void AddOpenObserveResolvesOneSourceOverTheClientFactory()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OpenObserve:Endpoint"] = "https://logs.example" }).Build();
        using var services = new ServiceCollection().AddOpenObserve(configuration).BuildServiceProvider();

        var source = Assert.IsType<OpenObserveLogSource>(Assert.Single(services.GetServices<ILogSource>()));

        Assert.Same(source, services.GetServices<ILogSource>().Single());
        Assert.NotNull(services.GetRequiredService<IHttpClientFactory>().CreateClient(OpenObserveLogSource.Client));
    }

    [Fact]
    public async Task AnOpenObserveSearchNothingAnswersThrowsAProviderTimeout()
    {
        var clients = new Clients(NeverAnswers, TimeSpan.FromMilliseconds(200));
        var e = await Search(OpenObserve(clients));

        Assert.Equal(2, clients.Sent);
        Assert.IsType<ProviderTimeoutException>(e);
        Assert.Null(((ProviderException)e).Status);
        Assert.Contains("POST /api/default/_search", e.Message);
        Assert.NotNull(HarnessLoop.ProviderWait(e));
    }

    [Fact]
    public async Task AnOpenObserveConnectionLostThrowsAProviderTransport()
    {
        var clients = new Clients(ConnectionLost, TimeSpan.FromMilliseconds(200));
        var e = await Search(OpenObserve(clients));

        Assert.Equal(2, clients.Sent);
        Assert.IsType<ProviderTransportException>(e);
        Assert.Null(((ProviderException)e).Status);
        Assert.NotNull(HarnessLoop.ProviderWait(e));
    }

    [Fact]
    public async Task ACancelledCallerStopsTheOpenObserveSearch()
    {
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var clients = new Clients(async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }, Timeout.InfiniteTimeSpan);
        var source = OpenObserve(clients);

        var searching = Search(source, stop.Token);
        await started.Task;
        await stop.CancelAsync();
        var e = await searching;

        Assert.IsAssignableFrom<OperationCanceledException>(e);
        Assert.Equal(1, clients.Sent);
    }

    [Fact]
    public async Task AnOpenObserveRefusalCarriesItsStatus()
    {
        var clients = new Clients(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("down") }), TimeSpan.FromMilliseconds(200));
        var e = await Search(OpenObserve(clients));

        var refused = Assert.IsType<ProviderException>(e);
        Assert.Equal(500, refused.Status);
        Assert.Equal("OpenObserve search answered 500: down", refused.Message);
        Assert.Equal(1, clients.Sent);
    }

    [Fact]
    public async Task ASourceThatDoesNotAnswerLeavesTheCursor()
    {
        var state = new WatchState(null);
        var last = DateTimeOffset.UtcNow.AddHours(-2);
        state.Read("watch", last);

        await Assert.ThrowsAsync<ProviderTimeoutException>(() => Pass(new MemoryBoard(), OpenObserve(NeverAnswers), state));

        Assert.Equal(last, state.ReadUntil("watch"));
    }

    [Fact]
    public async Task AnOpenObserveAnswerIsFiledAsBefore()
    {
        var at = (DateTimeOffset.UtcNow.AddMinutes(-10) - DateTimeOffset.UnixEpoch).Ticks / 10;
        var hits = $$"""
            {"hits":[{"_timestamp":{{at}},"body":"Background job {Job} failed","service_name":"Optical","instrumentation_library_name":"NSail.Background.BackgroundJobRunner",
              "exception_type":"System.InvalidOperationException","exception_stacktrace":"   at Somewhere.Run()","nsail_tenant":"optical-test","severity":"Error"}]}
            """;
        var board = new MemoryBoard();

        var said = await Pass(board, OpenObserve(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hits, Encoding.UTF8, "application/json") })));

        Assert.StartsWith("filed #", said);
        Assert.Single(board.Cards);
    }
}
