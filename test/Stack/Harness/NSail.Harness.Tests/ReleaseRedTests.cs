// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A release's red files one story per product, wearing the red labels and the area of the QA product
// of that name, so QA checks and walks it on that product.
public class ReleaseRedTests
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

    static async Task ReportRed(MemoryBoard board, string product)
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
        await job.ReportRed(product, "abc12345", "`main`", "red", "  Failed Acme.Tests.Foo [1 s]", "release.log");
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

    [Fact]
    public async Task QaReadsTheRedsOwnProduct()
    {
        var board = new MemoryBoard();

        await ReportRed(board, "Therapy");

        Assert.Equal("Therapy", QaJob.ProductOf(Assert.Single(board.Cards).Value.Labels, Products)?.Name);
    }
}
