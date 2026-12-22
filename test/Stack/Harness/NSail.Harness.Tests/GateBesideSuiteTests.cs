// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Harness.Planning;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A machine whose release suite runs starts no gate: the gate would wait the whole suite out for its
// build turn, holding its story's lock and a slot, while a machine with no suite gates it at once.
public sealed class GateBesideSuiteTests
{
    static readonly IReadOnlyList<Worker> Workers = Worker.Compile(Load());

    static readonly WorkItem PrGate = new(WorkKind.Gate, 12, 34, "gate", "no gate at this head", Worker: "verify-pr");
    static readonly WorkItem MainGate = new(WorkKind.Main, null, null, "red", "main moved", Sha: "abc1234", Worker: "verify-main");
    static readonly WorkItem ShopCut = new(WorkKind.Release, null, null, "release", "due", Workflow: "release-shop.yml", Worker: "release-shop", ProductName: "Shop");
    static readonly WorkItem Check = new(WorkKind.Release, null, null, "release", "due", Worker: "integration", ProductName: "Integration");
    static readonly WorkItem DocsCut = new(WorkKind.Release, null, null, "release", "due", Workflow: "release-docs.yml", Worker: "release-docs", ProductName: "Docs");
    static readonly WorkItem Dev = new(WorkKind.Dev, 12, 34, "round", "round", Worker: "round");
    static readonly WorkItem Review = new(WorkKind.Review, 12, 34, "review", "ready", Worker: "review");
    static readonly WorkItem PinGate = new(WorkKind.Gate, null, 10, "gate", "pin to 0.1.10, no gate at this head", Worker: "verify-pr", Suites: true);

    // The sample workers, a check and a cut that only presses its workflow beside them.
    static HarnessOptions Load()
    {
        var o = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Harness:Repositories:0:Build:Integration:0"] = "Acme.Data.Testing",
                ["Harness:Workers:integration:Type"] = "Release",
                ["Harness:Workers:integration:Product"] = "Integration",
                ["Harness:Workers:integration:Integration"] = "true",
                ["Harness:Workers:integration:When:Schedule:Start"] = "0 2 * * *",
                ["Harness:Workers:release-docs:Type"] = "Release",
                ["Harness:Workers:release-docs:Product"] = "Docs",
                ["Harness:Workers:release-docs:Workflow"] = "release-docs.yml",
                ["Harness:Workers:release-docs:Paths"] = "docs/release-paths.txt",
                ["Harness:Workers:release-docs:When:Schedule:Start"] = "0 2 * * *",
            }).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        foreach (var w in o.Workers.Values.Where(w => !w.Enabled)) w.Enabled = true;
        return o;
    }

    [Fact]
    public void AGateIsHeldWhileACutsSuiteRunsHere()
    {
        Assert.True(HarnessLoop.HeldBySuite(PrGate, [Dev, ShopCut], Workers));
        Assert.True(HarnessLoop.HeldBySuite(MainGate, [ShopCut], Workers));
    }

    [Fact]
    public void AGateIsHeldWhileTheIntegrationCheckRunsHere()
    {
        Assert.True(HarnessLoop.HeldBySuite(PrGate, [Check], Workers));
        Assert.True(HarnessLoop.HeldBySuite(MainGate, [Check], Workers));
    }

    // Nothing running, or nothing that takes the suite's turn: the gate starts here as it always has.
    [Fact]
    public void AGateIsTakenWhenNoSuiteRunsHere()
    {
        Assert.False(HarnessLoop.HeldBySuite(PrGate, [], Workers));
        Assert.False(HarnessLoop.HeldBySuite(PrGate, [Dev, Review, MainGate], Workers));
        Assert.False(HarnessLoop.HeldBySuite(MainGate, [DocsCut], Workers));
    }

    [Fact]
    public void ADevOrAReviewIsNeverHeld()
    {
        Assert.False(HarnessLoop.HeldBySuite(Dev, [ShopCut, Check], Workers));
        Assert.False(HarnessLoop.HeldBySuite(Review, [ShopCut, Check], Workers));
    }

    // What takes BuildTurn.Suite: a release with a suite, a command or the check; not one that only presses.
    [Fact]
    public void ASuiteJobIsAReleaseThatRunsASuite()
    {
        Assert.True(HarnessLoop.RunsSuite(ShopCut, Workers));
        Assert.True(HarnessLoop.RunsSuite(Check, Workers));
        Assert.False(HarnessLoop.RunsSuite(DocsCut, Workers));
        Assert.False(HarnessLoop.RunsSuite(PrGate, Workers));
        Assert.False(HarnessLoop.RunsSuite(ShopCut with { Worker = "gone" }, Workers));
    }

    // A pin's gate that runs every browser suite is a suite job: it holds the gates here, never itself,
    // waits for a cut's suite as any gate does, and takes the machine's browser as a cut does.
    [Fact]
    public void APinsGateThatRunsTheSuitesIsASuiteJob()
    {
        Assert.True(HarnessLoop.RunsSuite(PinGate, Workers));
        Assert.True(HarnessLoop.HeldBySuite(PrGate, [PinGate], Workers));
        Assert.True(HarnessLoop.HeldBySuite(MainGate, [PinGate], Workers));
        Assert.False(HarnessLoop.HeldBySuite(PinGate, [PinGate, Dev], Workers));
        Assert.True(HarnessLoop.HeldBySuite(PinGate, [ShopCut], Workers));
        Assert.Equal([PinGate], Capacity.Pick([PinGate, ShopCut], new Dictionary<Resource, int>(), new Limits(3, 3, 1)));
        Assert.Equal([PinGate with { Suites = false }, ShopCut], Capacity.Pick([PinGate with { Suites = false }, ShopCut], new Dictionary<Resource, int>(), new Limits(3, 3, 1)));
    }

    // Two pin gates in one pass would hold each other and neither would start: the first stays and holds
    // the rest; a cut's suite taken beside them stays before either.
    [Fact]
    public void OfTwoPinGatesTakenTogetherTheFirstStarts()
    {
        var other = PinGate with { Pr = 11 };
        Assert.Equal([PinGate, Dev], HarnessLoop.BesideSuite([PinGate, other, PrGate, Dev], Workers));
        Assert.Equal([Dev, ShopCut], HarnessLoop.BesideSuite([PinGate, Dev, other, ShopCut], Workers));
        Assert.Equal([PrGate, Dev, MainGate], HarnessLoop.BesideSuite([PrGate, Dev, MainGate], Workers));
        Assert.Equal([ShopCut, Check], HarnessLoop.BesideSuite([PrGate, ShopCut, Check, MainGate], Workers));
    }
}
