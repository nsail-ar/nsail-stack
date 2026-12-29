// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Workers;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// What the harness lays down for a QA walk: the product it is walked on and the browser it walks with.
public class QaWalkTests
{
    static readonly Dictionary<string, ProductOptions> Products = new()
    {
        ["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"], Default = true, Tenant = "https://o.test" },
        ["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"], Tenant = "https://t.test" },
    };

    [Fact]
    public void AStoryIsWalkedWhereItsLabelSaysElseOnTheDefault()
    {
        Assert.Equal("Clinic", QaJob.ProductOf(new HashSet<string> { "area:clinic", "p1" }, Products)!.Name);
        Assert.Equal("Shop", QaJob.ProductOf(new HashSet<string> { "area:sales" }, Products)!.Name);
    }

    [Fact]
    public async Task AStoryMarkedNoWalkClosesAsNotApplicableWithNoWalker()
    {
        var board = new MemoryBoard();
        board.Add(1, stage: Stages.Released, labels: [Labels.NoWalk]);
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Seats = { ["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk" } },
            Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
        };
        var repo = new DevJobRunTests.FileRepository("nowhere");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new QaJob(new WorkItem(WorkKind.Qa, 1, null, "rest", "rest", Worker: "test"), ctx, new JobHistory(Path.Combine(Path.GetTempPath(), "harness-nowalk-" + Guid.NewGuid().ToString("N"))));

        var outcome = await job.Run(1, "unwritten.log", CancellationToken.None);

        Assert.Equal("NotApplicable", outcome.Event);
        Assert.Contains("no-walk", outcome.Report);
        Assert.False(outcome.Failed);
    }

    // A doubt on the board holds its story on a harness that never walked it, or restarted since: a
    // plain one for its recheck clock, one that named a horizon until its hold. Past it, or once a hand
    // lifted a hold, the walk goes on (here to its no-walk close); a doubt nobody of the fleet wrote holds nothing.
    [Fact]
    public async Task ADoubtOnTheBoardHoldsTheStoryOnEveryHarness()
    {
        var now = DateTimeOffset.UtcNow;
        var hold = now.AddHours(20);
        var (board, run, _) = Walker();
        var card = board.Cards[1];

        card.Comments.Add(new StoryComment(now.AddMinutes(-8), $"QA no pudo caminarla.\n{WorkerTypes.QaHoldMarker(hold)}\n{WorkerTypes.QaDoubtMarker}", "harness", 1));
        var held = await run();
        Assert.Equal(hold.ToUnixTimeSeconds(), held.HeldUntil?.ToUnixTimeSeconds());
        Assert.True(held.Idle);
        Assert.Null(held.Event);
        Assert.Equal(Stages.Released, card.Stage);

        card.Comments.Clear();
        card.Comments.Add(new StoryComment(now.AddMinutes(-8), $"QA no pudo caminarla.\n{WorkerTypes.QaDoubtMarker}", "harness", 1));
        Assert.Equal(now.AddMinutes(-8) + QaJob.DoubtRecheck, (await run()).HeldUntil);

        await board.Lift(1, Labels.Stalled, now.AddMinutes(-2), own: true);
        Assert.True((await run()).Idle);
        await board.Lift(1, Labels.Stalled, now.AddMinutes(-1), by: "ana");
        Assert.Equal("NotApplicable", (await run()).Event);

        (board, run, _) = Walker();
        card = board.Cards[1];
        card.Comments.Add(new StoryComment(now - QaJob.DoubtRecheck - TimeSpan.FromMinutes(1), $"QA no pudo caminarla.\n{WorkerTypes.QaDoubtMarker}", "harness", 1));
        Assert.Equal("NotApplicable", (await run()).Event);

        card.Comments[0] = new StoryComment(now.AddMinutes(-8), $"QA no pudo caminarla.\n{WorkerTypes.QaDoubtMarker}", "someone", 1);
        Assert.Equal("NotApplicable", (await run()).Event);
    }

    // A hand's lift starts the count over: a doubt whose hold passed counts against the next one only
    // while no hand lifted a hold since.
    [Fact]
    public async Task ALiftAfterAHorizonDoubtStartsTheCountOver()
    {
        var now = DateTimeOffset.UtcNow;
        var (board, _, judge) = Walker();
        board.Cards[1].Comments.Add(new StoryComment(now.AddDays(-1), $"QA no pudo caminarla.\n{WorkerTypes.QaHoldMarker(now.AddMinutes(-10))}\n{WorkerTypes.QaDoubtMarker}", "harness", 1));
        var horizon = $"VERDICT: doubt\nUntil: {now.AddHours(2):O}";

        Assert.Equal("DoubtAgain", (await judge("VERDICT: doubt")).Event);
        Assert.Equal("DoubtAgain", (await judge(horizon)).Event);

        await board.Lift(1, Labels.Stalled, now.AddMinutes(-2), own: true);

        Assert.Equal("DoubtAgain", (await judge("VERDICT: doubt")).Event);

        await board.Lift(1, Labels.Stalled, now.AddMinutes(-1), by: "ana");

        Assert.Equal("Doubt", (await judge("VERDICT: doubt")).Event);
        Assert.Equal("Doubt", (await judge(horizon)).Event);
    }

    // A shot the board refuses is named by its path in the report, and the log says which story's and why.
    [Fact]
    public async Task AShotTheBoardRefusesIsNamedByItsPathAndSaidInTheLog()
    {
        var dir = Directory.CreateTempSubdirectory("harness-shots").FullName;
        try
        {
            var shots = Directory.CreateDirectory(Path.Combine(dir, ".qa", "shots")).FullName;
            var shot = Path.Combine(shots, "01-sale.png");
            await File.WriteAllBytesAsync(shot, [1, 2, 3]);
            var board = new MemoryBoard { AttachThrows = new ProviderException("413 the upload is too large") };
            board.Add(1, stage: Stages.Qa);
            var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
            var logs = new DevJobRunTests.Lines();
            var ctx = new JobContext(board, new RepositorySet([(new DevJobRunTests.FileRepository("nowhere"), options.Repositories[0])]), new Dictionary<string, Workspace>(),
                new NoAgent(), options, [], logs, new BuildLeases(1));
            var job = new QaJob(new WorkItem(WorkKind.Qa, 1, null, "rest", "rest", Worker: "test"), ctx, new JobHistory(Path.Combine(dir, "history")));

            var evidence = await job.Evidence(1, dir, shots, DateTimeOffset.UtcNow.AddMinutes(-1), CancellationToken.None);

            Assert.Contains($"- `{shot}`", evidence, StringComparison.Ordinal);
            var said = Assert.Single(logs.Written, l => l.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Text;
            Assert.Contains("#1: 01-sale.png", said, StringComparison.Ordinal);
            Assert.Contains("413 the upload is too large", said, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static (MemoryBoard Board, Func<Task<JobOutcome>> Run, Func<string, Task<(string Event, string Report, DateTimeOffset? Hold)>> Judge) Walker()
    {
        var board = new MemoryBoard();
        board.Add(1, stage: Stages.Released, labels: [Labels.NoWalk]);
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Seats = { ["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk" } },
            Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
        };
        var repo = new DevJobRunTests.FileRepository("nowhere");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new QaJob(new WorkItem(WorkKind.Qa, 1, null, "rest", "rest", Worker: "test"), ctx, new JobHistory(Path.Combine(Path.GetTempPath(), "harness-held-" + Guid.NewGuid().ToString("N"))));
        return (board, () => job.Run(1, "unwritten.log", CancellationToken.None), text => job.Doubted(1, text, "", CancellationToken.None));
    }

    [Fact]
    public void AStoryThatCannotBeWalkedStaysWhereItIsWearingUnwalkableWithTheReportAndAsksNobody()
    {
        var on = WorkerTypes.Of(WorkKind.Qa)!.Defaults;

        Assert.Contains(on["Unwalkable"], a => a.AddLabel == Labels.Unwalkable);
        Assert.DoesNotContain(on["Unwalkable"], a => a.AddLabel == Labels.Ruling);
        Assert.DoesNotContain(on["Unwalkable"], a => a.MoveTo is not null);
        Assert.Contains("{report}", on["Unwalkable"].Single(a => a.Comment is not null).Comment);
        Assert.Contains("!unwalkable", WorkerTypes.Of(WorkKind.Qa)!.Filter.Labels);
        Assert.Contains(Labels.Unwalkable, Labels.Lifts);
        Assert.False(on.ContainsKey("Asked"));
    }

    [Fact]
    public void TheBrowserIsToldWhereItsShotsGoAndWhichOriginsItMayOpen()
    {
        var servers = new Dictionary<string, CommandOptions> { ["playwright"] = new() { Run = "npx", Args = ["@playwright/mcp", "--allowed-origins", "{origins}", "--output-dir", "{shots}"] } };

        var json = QaJob.McpConfig(servers, "/shots/7", Products.Values.Select(p => p.Tenant));

        Assert.Contains("\"command\":\"npx\"", json);
        Assert.Contains("https://o.test;https://t.test", json);
        Assert.Contains("/shots/7", json);
    }

    // The QA column is what is being walked: a verdict that moves the story takes it out, and every other
    // ending (a doubt, a dead walker, a tenant found behind, the quota wall) hands it back to Released.
    [Fact]
    public void OnlyAVerdictThatMovesTheStoryLeavesItOutOfReleased()
    {
        foreach (var verdict in new[] { "Ok", "NotApplicable", "Bug", "BugAgain" })
        {
            Assert.True(QaJob.LeavesQa(new JobOutcome($"walked: {verdict}", Event: verdict)));
        }
        foreach (var verdict in new[] { "NotLive", "Doubt", "DoubtAgain", "Unwalkable", "NoVerdict" })
        {
            Assert.False(QaJob.LeavesQa(new JobOutcome($"walked: {verdict}", Event: verdict)));
        }
        Assert.False(QaJob.LeavesQa(new JobOutcome("walk stopped at the quota wall", DateTimeOffset.UtcNow)));
        Assert.False(QaJob.LeavesQa(null));
    }

    // A harness that just started reads its own record: a story it walked waits for the next cut as
    // before the restart, and one a doubt left to be tried again or a walk that ended
    // NotLive, keeps the clock that walk set.
    [Fact]
    public void ARestartRemembersWhatItWalkedAndWhatItWasGoingToTryAgain()
    {
        var at = new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

        var (walked, again, notLive) = QaJob.Remembered(
        [
            Walk(1, at, "walked: Ok"),
            Walk(2, at, "walked: Doubt"),
            Walk(3, at, "walked: NotLive"),
            Walk(4, at, "walked: Doubt"),
            Walk(4, at.AddHours(1), "walked: DoubtAgain"),
            Walk(5, at, "walked: Bug"),
            Walk(5, at.AddHours(2), "walked: Doubt"),
            new JobRecord("1120150000-dev-6", "dev #6", 6, at, at.AddMinutes(20), "pushed", "log"),
            new JobRecord("1120150000-qa-7", "qa #7", 7, at, null, null, "log"),
            Walk(8, at, "walk stopped at the quota wall"),
            Walk(9, at, "walked: Doubt until 2026-11-21T10:00:00Z"),
        ]);

        Assert.Equal(at.AddMinutes(20), walked[1]);
        Assert.Equal(at.AddHours(1).AddMinutes(20), walked[4]);
        Assert.Equal([1, 4], walked.Keys.Order());

        Assert.Equal(at.AddMinutes(20) + QaJob.DoubtRecheck, again[2]);
        Assert.Equal(at.AddHours(2).AddMinutes(20) + QaJob.DoubtRecheck, again[5]);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 10, 0, 0, TimeSpan.Zero), again[9]);
        Assert.Equal([2, 5, 9], again.Keys.Order());

        Assert.Equal(at.AddMinutes(20) + QaJob.DoubtRecheck, Assert.Single(notLive, n => n.Key == 3).Value);
        Assert.Single(notLive);
    }

    // A walker sent to a tenant the board does not name found it behind: it is not seated again on the
    // story while every build is the one it was said of. A tenant that stops answering has not changed its build; one that
    // had said none and now does has.
    [Fact]
    public void AWalkersNotLiveStandsUntilABuildChanges()
    {
        var at = new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);
        JobRecord[] jobs =
        [
            Walk(1, at, "walked: NotLive at a/v1 b/v2"),
            new JobRecord("1120160000-qa-1", "qa #1", 1, at.AddHours(1), at.AddHours(1).AddSeconds(5), "walked: NotLive", "log", "ok"),
            Walk(2, at, "walked: NotLive at a/v1 b/v2"),
            Walk(2, at.AddHours(1), "walked: Doubt"),
            new JobRecord("1120150000-dev-3", "dev #3", 3, at, at.AddMinutes(20), "pushed", "log", "ok", true),
        ];

        Assert.True(QaJob.StoodNotLive(jobs, 1, "a/v1 b/v2"));
        Assert.False(QaJob.StoodNotLive(jobs, 1, "a/v1 b/v3"));
        Assert.True(QaJob.StoodNotLive(jobs, 1, "a/v1 -"));
        Assert.False(QaJob.StoodNotLive([Walk(1, at, "walked: NotLive at a/v1 -")], 1, "a/v1 b/v2"));
        Assert.False(QaJob.StoodNotLive(jobs, 2, "a/v1 b/v2"));
        Assert.False(QaJob.StoodNotLive(jobs, 3, "a/v1 b/v2"));

        Assert.Empty(QaJob.Remembered(jobs).Walked);
    }

    static JobRecord Walk(int story, DateTimeOffset started, string outcome)
    {
        return new JobRecord($"{started:MMddHHmmss}-qa-{story}", $"qa #{story}", story, started, started.AddMinutes(20), outcome, "log", "ok", true);
    }

    [Fact]
    public void ANotLiveOrDoubtedWalkDoesNotWaitForTheCutAndEveryOtherVerdictDoes()
    {
        foreach (var verdict in new[] { "NotLive", "Doubt" })
        {
            Assert.False(QaJob.WaitsForTheCut(new JobOutcome($"walked: {verdict}", Event: verdict)));
        }

        foreach (var verdict in new[] { "Ok", "Bug", "Unwalkable", "NoVerdict", "DoubtAgain" })
        {
            Assert.True(QaJob.WaitsForTheCut(new JobOutcome($"walked: {verdict}", Event: verdict)));
        }
    }

    // An ending that walked nothing — the story moved before its walk, no product to walk it on, the quota
    // wall — keeps no story until the cut; a command that ran and wrote no verdict still does.
    [Fact]
    public void AnEndingThatWalkedNothingDoesNotWaitForTheCut()
    {
        Assert.False(QaJob.WaitsForTheCut(new JobOutcome("walk stopped at the quota wall", DateTimeOffset.UtcNow.AddHours(1))));
        Assert.False(QaJob.WaitsForTheCut(new JobOutcome("in Ready now — not walked", Idle: true)));
        Assert.False(QaJob.WaitsForTheCut(new JobOutcome("no product to walk it on (Harness:Products)", Idle: true)));

        Assert.True(QaJob.WaitsForTheCut(new JobOutcome("walked")));
        Assert.True(QaJob.WaitsForTheCut(new JobOutcome("walk ended with exit 3", Failed: true)));
    }

    [Fact]
    public void ATenantsBuildIsTheCommitItsMetadataCarriesElseItsTag()
    {
        Assert.Equal("9b206cccb3479b464369556b9f34f93119351d21", QaJob.BuildRef("1.0.0+9b206cccb3479b464369556b9f34f93119351d21", "admin/v"));
        Assert.Equal("admin/v1.0.0", QaJob.BuildRef("1.0.0", "admin/v"));
        Assert.Null(QaJob.BuildRef("dev", "admin/v"));
    }

    const string Missing = "Executable /home/leonardo/.cache/ms-playwright/chromium-1252/chrome-linux/chrome is not installed; expected executable at /home/leonardo/.cache/ms-playwright/chromium-1252/chrome-linux/chrome";

    static string Called(string id, string name)
    {
        return JsonSerializer.Serialize(new { type = "assistant", message = new { role = "assistant", content = new object[] { new { type = "tool_use", id, name, input = new { } } } } });
    }

    static string Answered(string id, string text)
    {
        return JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = id, content = new object[] { new { type = "text", text } } } } } });
    }

    static string Said(string text)
    {
        return JsonSerializer.Serialize(new { type = "assistant", message = new { role = "assistant", content = new object[] { new { type = "text", text } } } });
    }

    [Fact]
    public void AThreadQuotingTheMissingBrowserBesideABrowserThatAnsweredIsNotBrowserless()
    {
        var log = string.Join('\n',
            $"== walk nsail#2878 on m slot 1 — {Missing}",
            Called("r1", "Read"),
            Answered("r1", $"--- QA walk\nwalk void: {Missing}"),
            Called("b1", "mcp__playwright__browser_navigate"),
            Answered("b1", "### Page\n- Page URL: https://o.test/"),
            Said($"The thread quotes: {Missing}"));

        Assert.False(QaJob.Browserless(log.Split('\n'), ["playwright"]));
    }

    [Fact]
    public void ABrowserToolsOwnResultSayingTheBrowserIsMissingIsBrowserlessForTheServersTheWorkerNames()
    {
        var log = string.Join('\n',
            Called("b1", "mcp__web__browser_navigate"),
            Answered("b1", $"Error: {Missing}"));

        Assert.True(QaJob.Browserless(log.Split('\n'), ["web"]));
        Assert.False(QaJob.Browserless(log.Split('\n'), ["playwright"]));
    }
}
