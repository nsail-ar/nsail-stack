// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// What a red-fix cut reads back from the red story to run again on the release branch.
public partial class ReleaseBranchTests
{
    [Fact]
    public void TheRunnersFailedLinesNameTheTestsATheorysCasesDropped()
    {
        var output = """
              Failed NSail.Shop.E2E.WhatsAppPlanTests.With_WhatsApp_in_the_plan [1 m 3 s]
              Failed NSail.Shop.E2E.ToolBarTests.Reads_whole(width: 390) [2 s]
              Failed NSail.Shop.E2E.ToolBarTests.Reads_whole(width: 1440) [2 s]
            Passed!  - Failed: 0
            """;

        Assert.Equal(["NSail.Shop.E2E.WhatsAppPlanTests.With_WhatsApp_in_the_plan", "NSail.Shop.E2E.ToolBarTests.Reads_whole"], ReleaseJob.FailedIn(output));
    }

    // The first red is the story's body: the analysis rewrites it, quoting the red under its request,
    // and the marker does not survive the quote.
    [Fact]
    public void ARedQuotedInARewrittenBodyStillNamesItsTests()
    {
        var body = """
            ## Summary

            Optical's release suite went red.

            ### Original request

            > **Optical**'s suite went red on `28b7a0ae` (main's head).
            >
            > Failed NSail.Optical.E2E.SettlementAsideWidthTests.On_a_phone_the_Cobro_fills_the_screen_one_field_per_row [17 s]
            > Failed NSail.Optical.E2E.JobCardEyesLineUpTests.The_eyes_share_rows(width: 1920) [21 s]
            """;

        Assert.Equal(["NSail.Optical.E2E.SettlementAsideWidthTests.On_a_phone_the_Cobro_fills_the_screen_one_field_per_row", "NSail.Optical.E2E.JobCardEyesLineUpTests.The_eyes_share_rows"], ReleaseJob.FailedIn(body));
    }

    [Fact]
    public void TheMarkerWinsOverTheLinesAroundIt()
    {
        var comment = "Failed Some.Other.Test [1 ms]\n\n— harness\n<!-- harness:failed A.B.C|D.E.F -->";

        Assert.Equal(["A.B.C", "D.E.F"], ReleaseJob.FailedIn(comment));
    }

    [Fact]
    public void TheFilterRunsEachByItsName()
    {
        Assert.Equal("FullyQualifiedName~A.B|FullyQualifiedName~C.D", ReleaseJob.Filter(["A.B", "C.D"]));
    }

    [Fact]
    public void ACaseIsEscapedForTheRunnerAndForTheBuildThatHandsItOver()
    {
        Assert.Equal(@"FullyQualifiedName~A.B|DisplayName=C.D\(typed: %2220-3%22%2C rate: %225%25%3B%22\)", ReleaseJob.Filter(["A.B"], ["C.D(typed: \"20-3\", rate: \"5%;\")"]));
        Assert.Equal(@"DisplayName=C.D\(width: 390\)", ReleaseJob.Filter([], ["C.D(width: 390)"]));
    }

    [Fact]
    public void TheFixesAreTheSquashesOfTheStorysPrs()
    {
        var log = "aaa test(shop): a dwell read is taken again (#2917)\nbbb fix(sales): something else (#2915)\nccc docs: (#2917) named mid-subject\n";

        Assert.Equal(["aaa"], ReleaseJob.FixesIn(log, [2917]));
    }

    [Fact]
    public void AProductsBranchesShareItsPrefix()
    {
        Assert.Equal("release/shop/", ReleaseJob.BranchPrefix("shop"));
    }

    [Theory]
    [InlineData("1.3.0")]
    [InlineData("1.3.2")]
    public void ALinesBranchIsNamedForItsFirstTwoNumbers(string version)
    {
        Assert.Equal("release/shop/1.3", ReleaseJob.LineBranch("shop", version));
    }

    [Theory]
    [InlineData("release/shop/20261222", true)]
    [InlineData("release/shop/20261222-2", true)]
    [InlineData("release/shop/1.3", false)]
    [InlineData("release/shop/2026.12", false)]
    [InlineData("story/app-20261222", false)]
    public void ADaysBranchIsToldFromALinesByItsName(string branch, bool day)
    {
        Assert.Equal(day, ReleaseJob.IsDayBranch(branch));
    }
}
