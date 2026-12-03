// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// What a red-fix cut reads back from the red story to run again on the release branch.
public class ReleaseBranchTests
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

    // A fix built on the branch is there as its PR's squash; one carried from main names main's commit
    // and is not the branch's own.
    [Fact]
    public async Task AFixMergedOnTheBranchIsFoundThereAndACarriedOneIsNot()
    {
        var dir = Directory.CreateTempSubdirectory("landed-").FullName;
        try
        {
            await Shell.Git(dir, "init", "-q", "-b", "main");
            var bas = await Commit(dir, "base");
            await Commit(dir, "fix: carried (#5)", "(cherry picked from commit 1234567890abcdef)");
            var built = await Commit(dir, "fix: built on the branch (#6)");
            await Commit(dir, "fix: another story's (#9)");

            Assert.Equal([built], await ReleaseJob.LandedOn(dir, bas, [5, 6]));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // A red story is built on the newest branch of its product; any other story on none.
    [Fact]
    public async Task ARedStorysBranchIsItsProductsNewest()
    {
        var dir = Directory.CreateTempSubdirectory("red-branch-").FullName;
        try
        {
            await Shell.Git(dir, "init", "-q", "-b", "main");
            var head = await Commit(dir, "base");
            foreach (var b in new[] { "release/shop/20261202", "release/shop/20261203", "release/clinic/20261204" }) await Shell.Git(dir, "update-ref", $"refs/remotes/origin/{b}", head);
            var options = new HarnessOptions
            {
                Workers =
                {
                    ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Enabled = false },
                    ["release-clinic"] = new WorkerOptions { Type = "Release", Product = "Clinic" },
                },
            };

            Assert.Equal("release/shop/20261203", await ReleaseJob.RedBranch(options, "Regression red on main (Shop)", dir));
            Assert.Null(await ReleaseJob.RedBranch(options, "a story", dir));
            Assert.Null(await ReleaseJob.RedBranch(options, "Regression red on main (Books)", dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static async Task<string> Commit(string dir, string subject, string? body = null)
    {
        string[] message = body is null ? ["-m", subject] : ["-m", subject, "-m", body];
        await Shell.Git(dir, ["-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", .. message]);
        return await Shell.Git(dir, "rev-parse", "HEAD");
    }
}
