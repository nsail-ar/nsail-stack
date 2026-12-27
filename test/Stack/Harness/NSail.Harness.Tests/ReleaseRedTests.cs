// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A release's red files one story per product, wearing the red labels and the area of the QA product
// of that name, so QA checks and walks it on that product.
public partial class ReleaseRedTests
{
    static readonly HashSet<string> RedLabels = ["p1", "claude:opus"];

    static readonly Dictionary<string, ProductOptions> Products = new(StringComparer.OrdinalIgnoreCase)
    {
        ["optical"] = new ProductOptions { Name = "Optical", Labels = ["area:optical"], Default = true },
        ["therapy"] = new ProductOptions { Name = "Therapy", Labels = ["area:therapy"] },
    };

    static string Title(string product)
    {
        return HarnessTexts.Fill(new HarnessTexts().SuiteRedTitle, ("product", product));
    }

    static async Task ReportRed(MemoryBoard board, string product, string output = "  Failed Acme.Tests.Foo [1 s]", bool timedOut = false)
    {
        var options = new HarnessOptions
        {
            Machine = "box",
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            RedLabels = [.. RedLabels],
            Products = Products,
        };
        var ctx = new JobContext(board, new RepositorySet([(new DevJobRunTests.FileRepository(""), options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.DaysCut, "release.yml", Worker: "release", ProductName: product), ctx);
        await job.ReportRed(product, "abc12345", "`main`", timedOut ? "passed 150 min" : "red", output, "release.log", timedOut: timedOut);
    }

    [Theory]
    [InlineData("Therapy")]
    [InlineData("therapy")]
    public async Task ARedIsBornWithItsProductsArea(string product)
    {
        var board = new MemoryBoard();

        await ReportRed(board, product);

        var card = Assert.Single(board.Cards).Value;
        Assert.Equal(Title(product), card.Title);
        Assert.Equal(Stages.Analyze, card.Stage);
        Assert.Equal(new HashSet<string> { "p1", "claude:opus", "area:therapy" }, card.Labels);
    }

    [Fact]
    public async Task ARedOfACheckNoProductNamesWearsTheRedLabelsOnly()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Integration");

        Assert.Equal(RedLabels, Assert.Single(board.Cards).Value.Labels);
    }

    [Fact]
    public async Task ARedOnAnOpenStoryWithoutTheAreaAddsIt()
    {
        var board = new MemoryBoard();
        board.Add(1, title: Title("Therapy"), stage: Stages.InProgress, labels: [.. RedLabels]).Author = "harness";

        await ReportRed(board, "Therapy");

        Assert.Single(board.Cards);
        Assert.Single(board.Cards[1].Comments);
        Assert.Contains("area:therapy", board.Cards[1].Labels);
    }

    [Fact]
    public async Task ASecondRedCommentsSendsALandedStoryBackAndOpensNoOther()
    {
        var board = new MemoryBoard();
        await ReportRed(board, "Therapy");
        var n = Assert.Single(board.Cards).Key;
        board.Cards[n].Stage = Stages.Merged;

        await ReportRed(board, "Therapy");

        Assert.Single(board.Cards);
        Assert.Single(board.Cards[n].Comments);
        Assert.Equal(Stages.Analyze, board.Cards[n].Stage);
    }

    // Two projects at a time, as the suite runs them: Scheduling failed or passed, one had every test
    // skipped, one had none its filter kept, and the last two never ended.
    static string Cut(string scheduling = "Passed!  - Failed:     0, Passed:   577")
    {
        return $"""
            Build succeeded.
            {Started("Kits/Scheduling", "NSail.Scheduling.WebApi.Tests")}
            A total of 1 test files matched the specified pattern.
            {Started("Kits/Google", "NSail.Google.WebApi.Tests")}
            Skipped! - Failed:     0, Passed:     0, Skipped:     3, Total:     3, Duration: 1 s - NSail.Google.WebApi.Tests.dll (net11.0)
            {Started("Kits/Assets", "NSail.Assets.WebApi.Tests")}
            No test matches the given testcase filter `Category!=Slow` in /w/slot-9/test/Kits/Assets/bin/Release/net11.0/NSail.Assets.WebApi.Tests.dll
            {Started("Apps/Market", "NSail.Market.Web.Tests")}
            A total of 1 test files matched the specified pattern.
            {scheduling}, Skipped:     0, Total:   577, Duration: 14 m 44 s - NSail.Scheduling.WebApi.Tests.dll (net11.0)
            {Started("Apps/Books", "NSail.Books.Web.Tests")}
            A total of 1 test files matched the specified pattern.

            """;
    }

    static string Started(string folder, string project)
    {
        return $"Test run for /w/slot-9/test/{folder}/{project}/bin/Release/net11.0/{project}.dll (.NETCoreApp,Version=v11.0)";
    }

    [Fact]
    public async Task ASuiteOutOfTimeWithNothingFailedSaysSoAndNamesTheProjectsItLeftUnfinished()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Integration", Cut(), timedOut: true);

        var card = Assert.Single(board.Cards).Value;
        Assert.Equal(Title("Integration"), card.Title);
        Assert.Contains("ran out of time with no test failed: it passed 150 min on `abc12345`", card.Body);
        Assert.Contains("**Started and not finished:** NSail.Market.Web.Tests, NSail.Books.Web.Tests\n", card.Body);
        Assert.Contains("1 test projects green (NSail.Scheduling.WebApi.Tests)", card.Body);
        Assert.DoesNotContain("What went red", card.Body);
        // An unfinished project is no failed test: the fix's run would filter by it.
        Assert.Contains(ReleaseJob.FailedMarker, card.Body);
        Assert.Empty(ReleaseJob.FailedIn(card.Body));
        Assert.Empty(ReleaseJob.FailedIn(card.Body[..card.Body.IndexOf(ReleaseJob.FailedMarker, StringComparison.Ordinal)]));
    }

    [Fact]
    public async Task ASuiteOutOfTimeBeforeItsTestsLeftNoProjectUnfinished()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Integration", "  Determining projects to restore...\n", timedOut: true);

        Assert.Contains("**Started and not finished:** no test project\n", Assert.Single(board.Cards).Value.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASuiteWithAFailedTestNamesItWhetherOrNotItRanOutOfTime(bool timedOut)
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Integration", "  Failed Acme.Tests.Foo [1 s]\n" + Cut("Failed!  - Failed:     1, Passed:   576"), timedOut);

        var body = Assert.Single(board.Cards).Value.Body;
        Assert.Contains($"suite went {(timedOut ? "passed 150 min" : "red")} on", body);
        Assert.Contains("**What went red:**\n```\nFailed Acme.Tests.Foo [1 s]\n```", body);
        Assert.DoesNotContain("no test failed", body);
        Assert.Equal(["Acme.Tests.Foo"], ReleaseJob.FailedIn(body));
    }

    // A project can fail with no test named (its collection's cleanup threw): that is no run red by time alone.
    [Fact]
    public async Task AProjectThatFailedNamingNoTestIsNotToldAsTimeAlone()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Integration", Cut("Failed!  - Failed:     0, Passed:   577"), timedOut: true);

        Assert.DoesNotContain("no test failed", Assert.Single(board.Cards).Value.Body);
    }

    // What started is read off the whole run, past the output's cut.
    [Fact]
    public async Task AProjectStartedBeforeTheOutputsTailIsStillNamed()
    {
        var output = new StringBuilder(Started("Apps/Market", "NSail.Market.Web.Tests")).Append('\n');
        while (output.Length <= Shell.TailChars + 100_000) output.Append("  Passed NSail.Books.Web.Tests.Opens [12 ms]\n");

        var cut = await Shell.Run("cat", [], Path.GetTempPath(), stdin: output.ToString(), keep: GateJob.Keeper(GateJob.IsKeptLine));

        Assert.Equal(["NSail.Market.Web.Tests"], GateJob.UnfinishedOf(cut.Output));
    }

    [Fact]
    public async Task QaReadsTheRedsOwnProduct()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Therapy");

        Assert.Equal("Therapy", QaJob.ProductOf(Assert.Single(board.Cards).Value.Labels, Products)?.Name);
    }
}
