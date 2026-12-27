// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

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

    // A product's red is its release job's alone, whatever a job that died left of it on the board.
    [Theory]
    [InlineData("Analyze", null, null, "")]
    [InlineData("Ready", null, null, "")]
    [InlineData("Ready", null, null, "halving")]
    [InlineData("In-Progress", null, null, "claimed")]
    [InlineData("Review", null, null, "")]
    [InlineData("Review", CiState.Green, null, "")]
    [InlineData("Review", CiState.Green, "approved", "review")]
    [InlineData("In-Progress", CiState.Red, null, "")]
    [InlineData("Ready", CiState.Green, "findings", "")]
    [InlineData("Merged", null, null, "")]
    public void ASuitesRedIsPlannedAsItsReleaseJobAndNoOther(string stage, CiState? gate, string? word, string labels)
    {
        var board = new Fixture().Story(1, stage, labels, title: "Regression red on main (Shop)").Release(1, sha: stage == "Merged" ? "fixfixfixfix" : null);
        if (stage is "Review" or "In-Progress" || word is not null) board.Pr(1, 10, gate: gate, word: word);

        var plan = SampleWorkers.Plan(board.Build(), new PlannerOptions(Gate: true));

        var item = Assert.Single(plan.Items, i => i.Story == 1);
        Assert.Equal(WorkKind.Release, item.Kind);
        Assert.Equal("shop", item.Product);
        Assert.Equal(ReleaseAndon.Tier, item.Tier);
    }

    // Any other red keeps its planned jobs: a red main, whose fix is a story's, and one a pin's tests left.
    [Fact]
    public void ARedMainsStoryIsStillBuiltByAPlannedJob()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(9, "Ready", title: "CI red on main").Build(), new PlannerOptions(Gate: true));

        Assert.Equal(WorkKind.Dev, Assert.Single(plan.Items, i => i.Story == 9).Kind);
    }

    // The red's lock is a job's, wherever it runs: this harness starts none beside it.
    [Fact]
    public void ARedAnotherMachineWorksIsPlannedHereByNothing()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready", title: "Regression red on main (Shop)").Release(1, sha: null).HeldBy(1, "dev2").Build(), new PlannerOptions(Gate: true));

        Assert.DoesNotContain(plan.Items, i => i.Story == 1);
        Assert.Contains(plan.Notes, n => n.StartsWith("#1: dev2 holds its lock", StringComparison.Ordinal));
    }

    // Nothing is merged back from a release branch: a story or a PR about one holds no cut.
    [Fact]
    public void ADaysCutWaitsForNoFixCarriedBackToMain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "p1", title: "fix: carry release/shop/20261221's fixes to the default branch").Due("release-shop.yml").Build(), new PlannerOptions(Gate: true));

        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Release && i.Product == "shop");
    }
}
