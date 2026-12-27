// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// When a product's cut is planned: its day's cut once due, a red fix's at once, never twice.
public class ReleasePlannerTests
{
    [Fact]
    public void ADueCutGoesBeforeEveryStory()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready", "p1").Due("release-shop.yml").Build());

        Assert.Equal(WorkKind.Release, plan.Items[0].Kind);
        Assert.Equal("shop", plan.Items[0].Product);
        Assert.Null(plan.Items[0].Story);
    }

    // A release red's fix not back on main would turn the day's cut red on the same tests: the cut waits
    // for the branch's merge-back PR, or the story that carries one that did not land, and says so.
    [Fact]
    public void ADaysCutWaitsForItsProductsOpenMergeBack()
    {
        var byPr = SampleWorkers.Plan(new Fixture().MergeBack(40, "release/shop/20261221", CiState.Green).Due("release-shop.yml").Due("release-clinic.yml").Build(), new PlannerOptions(Gate: true));
        var byStory = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "p1", title: "fix: carry release/shop/20261221's fixes to the default branch").Due("release-shop.yml").Build());
        var landed = SampleWorkers.Plan(new Fixture().Story(7, "Merged", "p1", title: "fix: carry release/shop/20261221's fixes to the default branch").Due("release-shop.yml").Build());

        Assert.Equal(["clinic"], byPr.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Product));
        Assert.Contains("Shop's day's cut waits for release/shop/20261221's merge-back PR #40", byPr.Notes);
        Assert.DoesNotContain(byStory.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains("Shop's day's cut waits for release/shop/20261221's merge-back, carried by #7", byStory.Notes);
        Assert.Contains(landed.Items, i => i.Kind == WorkKind.Release && i.Product == "shop");
    }

    [Fact]
    public void ACutAlreadyInFlightIsNotPlannedAgain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Due("release-shop.yml").Cutting("release-shop.yml").Build());

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
    }

    [Fact]
    public void ARedFixAndTheDaysCutOfOneProductAreOneCut()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(5, "Merged").Release(5).Due("release-shop.yml").Due("release-clinic.yml").Build());

        var cuts = plan.Items.Where(i => i.Kind == WorkKind.Release).ToList();
        Assert.Equal(["shop", "clinic"], cuts.Select(c => c.Product));
        Assert.Equal(5, cuts[0].Story);
    }

    // Only a cut that runs a suite or a command opens a browser: one that builds and ships with neither
    // takes none of the machine's, so a walk or a suite beside it still starts.
    [Fact]
    public void ACutWithNoSuiteAndNoCommandTakesNoBrowser()
    {
        WorkerOptions Cut(int priority, string product, string? suite = null, string? command = null)
        {
            return new WorkerOptions
            {
                Type = "Release", Priority = priority, Product = product, Workflow = $"release-{product.ToLowerInvariant()}.yml", Paths = $".github/products/{product.ToLowerInvariant()}.paths",
                Suite = suite, Command = command, When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
            };
        }
        var o = new HarnessOptions
        {
            Workers = { ["release-shop"] = Cut(1, "Shop", suite: "test/Shop.E2E/Shop.E2E.csproj"), ["release-tool"] = Cut(2, "Tool", command: "walk.sh"), ["release-docs"] = Cut(3, "Docs") },
        };
        var board = new Fixture().Due("release-shop.yml").Due("release-tool.yml").Due("release-docs.yml").Build();

        var cuts = WorkerPlanner.Make(board, Worker.Compile(o), new PlannerOptions()).Items.Where(i => i.Kind == WorkKind.Release).ToList();

        Assert.Equal(["shop", "tool", "docs"], cuts.Select(c => c.Product));
        Assert.Equal([false, false, true], cuts.Select(c => c.Browserless));
        Assert.Equal([Resource.Build], Capacity.Needs(cuts[2]));
        Assert.Equal(["shop", "docs"], Capacity.Pick(cuts, new Dictionary<Resource, int>(), new Limits(Agents: 5, Builds: 3, Browsers: 1)).Select(c => c.Product));
    }

    [Fact]
    public void APublishedReleaseIsWalkedEvenWhileItsProductCuts()
    {
        var plan = SampleWorkers.Plan(new Fixture().Published("shop", "shop/v1.2.0").Cutting("release-shop.yml").Build());

        var ship = Assert.Single(plan.Items, i => i.Kind == WorkKind.Ship);
        Assert.Equal("shop/v1.2.0", ship.Tag);
        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
    }

    [Fact]
    public void AReleaseBeingWalkedIsNotPlannedAgain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Published("shop", "shop/v1.2.0").Shipping("shop/v1.2.0").Build());

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Ship);
    }
}
