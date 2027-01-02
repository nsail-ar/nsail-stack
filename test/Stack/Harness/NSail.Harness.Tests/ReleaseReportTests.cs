// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.GitHub;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// What the report to Ops says of each product's versions: which were walked, by their release issues.
public sealed class ReleaseReportTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("release-report").FullName;
    readonly List<string> _warnings = [];

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    sealed class Answering(Func<HttpRequestMessage, string> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Bodies { get; } = [];

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(request), Encoding.UTF8, "application/json") };
        }
    }

    sealed class Warned(List<string> warnings) : ILogger<OpsReporter>
    {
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
            if (logLevel == LogLevel.Warning) warnings.Add(formatter(state, exception));
        }
    }

    static HarnessOptions Fleet(string? label = "release")
    {
        var options = new HarnessOptions { Machine = "box", Repositories = [new RepositoryOptions { Name = "acme/app" }], Ops = new OpsOptions { Url = "https://ops.example.com/", Token = "t" } };
        options.Board.ReleaseLabel = label;
        foreach (var product in new[] { "Shop", "Clinic" }) options.Workers[$"release-{product}"] = new WorkerOptions { Type = "Release", Product = product, Workflow = "release.yml", Paths = "shop.paths", When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 5 * * *" } } };
        return options;
    }

    static void Release(MemoryBoard board, int n, string version, bool walked, bool planned = true)
    {
        var card = board.Add(n, $"Release {version}", labels: ["release"]);
        card.Milestone = (board.Plans.Values.FirstOrDefault(m => m.Title == version) ?? board.Plan(version)).Number;
        card.ClosedAt = walked ? DateTimeOffset.UtcNow : null;
        card.Muted = !planned;
    }

    async Task<HarnessReport> Posted(HarnessOptions options, IBoard board, JobHistory? history = null, IReadOnlyList<ProductReleases>? given = null)
    {
        options.WorkRoot = _root;
        history ??= new JobHistory(_root);
        var ops = new Answering(_ => "{}");
        var loop = new HarnessLoop(null!, null!, null!, null!, history, null!, null!, null!, null!, Options.Create(options), null!, new HarnessMetrics(), new WatchState(null), new HarnessState(null), NullLogger<HarnessLoop>.Instance);
        var reporter = new OpsReporter(null!, options, ops, new OpsLedger(_root, history), board, new OpsSettings(options, NullLogger<OpsSettings>.Instance), loop, new Warned(_warnings));
        await reporter.Tick(_ => Task.FromResult(new HarnessReport { Machine = "box", Status = new HarnessStatus { Repository = "acme/app", Machine = "box", Running = [] }, Releases = given }), default);
        Assert.True(Encoding.UTF8.GetByteCount(Assert.Single(ops.Bodies)) <= Math.Max(OpsReporter.MinBytes, options.Ops.MaxBytes));
        return JsonSerializer.Deserialize<HarnessReport>(ops.Bodies[0], JsonSerializerOptions.Web)!;
    }

    // Closed is walked; open is not, whatever another issue of the version says; one closed as not planned judges nothing,
    // and neither does a milestone that is no version.
    [Fact]
    public async Task AReportSaysOfEachVersionWhetherItsReleaseIssueIsClosed()
    {
        var board = new MemoryBoard();
        Release(board, 1, "shop/v1.9.0", walked: true);
        Release(board, 2, "shop/v1.10.0", walked: false);
        Release(board, 3, "shop/v1.8.0", walked: true);
        Release(board, 4, "shop/v1.8.0", walked: false);
        Release(board, 5, "shop/v1.7.0", walked: true, planned: false);
        Release(board, 6, "clinic/v2.0.1", walked: true);
        Release(board, 7, "1.0", walked: true);
        board.Add(8, "Release of nothing", labels: ["release"]);

        var releases = (await Posted(Fleet(), board)).Releases!;

        Assert.Equal(["clinic", "shop"], releases.Select(r => r.Product));
        Assert.Equal([new("2.0.1", 6, true)], releases[0].Versions);
        Assert.Equal([new("1.10.0", 2, false), new("1.9.0", 1, true), new("1.8.0", 4, false)], releases[1].Versions);
        Assert.All(releases, r => Assert.InRange(r.ReadAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow));
        Assert.Empty(_warnings);
    }

    [Theory]
    [InlineData("release", false)]
    [InlineData(null, true)]
    public async Task AReportThatJudgedNoVersionSaysNothingOfThem(string? label, bool any)
    {
        var board = new MemoryBoard();
        if (any) Release(board, 1, "shop/v1.9.0", walked: true);

        Assert.Null((await Posted(Fleet(label), board)).Releases);
        Assert.Empty(_warnings);
    }

    // Cut to fewer versions, an entry would say of the rest that nobody judged them. The oldest owed job goes all the same.
    [Fact]
    public async Task AProductWhoseVersionsDoNotFitIsLeftOutWholeAndNamed()
    {
        var history = new JobHistory(_root);
        history.Record(new JobRecord("job-1", "Dev #42", 42, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, "done", "/work/logs/job-1.log", "ok"));
        var options = Fleet();
        options.Ops.MaxBytes = 0;
        ProductReleases Of(string product, int versions)
        {
            return new ProductReleases(product, DateTimeOffset.UtcNow, [.. Enumerable.Range(0, versions).Select(n => new ReleaseStanding($"1.{n}.0", n, true))]);
        }

        var report = await Posted(options, new MemoryBoard(), history, [Of("shop", 400), Of("clinic", 3)]);

        Assert.Equal("clinic", Assert.Single(report.Releases!).Product);
        Assert.Equal(3, report.Releases![0].Versions.Count);
        Assert.Contains("the versions of shop do not fit", Assert.Single(_warnings));
        Assert.Equal("job-1", Assert.Single(report.Jobs!).Id);
        Assert.NotNull(report.Settings);
    }

    [Fact]
    public async Task ABoardThatCannotBeReadCostsTheReportItsVersionsAndNothingElse()
    {
        var broken = new GitHubBoard(new GitHubClient(new HttpClient(new Answering(_ => "not json")) { BaseAddress = new Uri("https://api.github.com/") }), "o/r", new GitHubBoardOptions { Repository = "o/r", Project = 1 });

        var report = await Posted(Fleet(), broken);

        Assert.Null(report.Releases);
        Assert.NotNull(report.Settings);
        Assert.Contains("the releases for https://ops.example.com/ could not be read", Assert.Single(_warnings));
    }

    [Fact]
    public async Task TheBoardSaysTheMilestoneOfEachStoryOfALabelOpenOrClosed()
    {
        var board = new GitHubBoard(new GitHubClient(new HttpClient(new Answering(_ => """
            [{"number":5,"title":"Release","closed_at":"2026-12-28T10:00:00Z","state_reason":"completed","milestone":{"number":3,"title":"shop/v1.9.0","state":"closed","due_on":null,"open_issues":0,"closed_issues":4,"created_at":"2026-12-01T10:00:00Z"}},
             {"number":6,"title":"Release","closed_at":null,"state_reason":null,"milestone":null}]
            """)) { BaseAddress = new Uri("https://api.github.com/") }), "o/r", new GitHubBoardOptions { Repository = "o/r", Project = 1 });

        var filed = await board.Labelled("release");

        Assert.Equal([(5, "shop/v1.9.0", false), (6, null, true)], filed.Select(f => (f.Number, f.Milestone?.Title, f.Open)));
    }

    [Fact]
    public void AReportWithoutVersionsReadsAsOneThatSaysNothingOfThem()
    {
        var read = JsonSerializer.Deserialize<HarnessReport>("""{"machine":"box","status":{"repository":"acme/app","machine":"box","running":[]}}""", JsonSerializerOptions.Web)!;
        var sent = JsonSerializer.Serialize(new ProductReleases("shop", DateTimeOffset.UnixEpoch, [new ReleaseStanding("1.9.0", 7, true)]), JsonSerializerOptions.Web);

        Assert.Null(read.Releases);
        Assert.Equal("""{"product":"shop","readAt":"1970-01-01T00:00:00+00:00","versions":[{"version":"1.9.0","issue":7,"walked":true}]}""", sent);
    }
}
