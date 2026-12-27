// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A machine whose gate workers are off in its Local: it runs no gate, and works by the verdicts the
// fleet's other machines ("crew") write.
public class FleetVerdictsTests
{
    const string Sha = "6706aaaa1111";
    const string Main = "6706bbbb2222";
    const string Moved = "6706cccc3333";

    static HarnessOptions Machine(params string[] off)
    {
        var o = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json"))
            .AddInMemoryCollection(off.ToDictionary(w => $"Harness:Workers:{w}:Enabled", _ => (string?)"false")).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        var stack = o.Repositories.Single(r => r.Name == Fixture.Stack);
        stack.Gated = true;
        stack.Build = new BuildOptions { Solution = "NSail.sln" };
        o.Validate();
        return o;
    }

    static string Read(string word)
    {
        return new Markers("reviewer").Review(word, Sha);
    }

    // What the pass reads of one open PR, by its thread, and what it plans.
    static async Task<List<string>> Planned(HarnessOptions o, string repo, string main, params string[] said)
    {
        var home = repo == Fixture.Repo;
        var open = new OpenPr(10, "app#1: a story", home ? "story/app-1" : "stack/app-1", Sha, CiState.Pending, repo, Guid.NewGuid().ToString(), HeadRepo: repo, Author: "crew-bot", Base: "main");
        var (read, repos) = Reader(o, open, main, said);
        var prs = await read.ReadPrs(repos.Of(repo), main, CancellationToken.None);
        var board = new Fixture().Story(1, "In-Progress").Build() with { Prs = prs, MainSha = main, MainGated = main };
        return Lines(o, board);
    }

    static (SnapshotReader Reader, RepositorySet Repos) Reader(HarnessOptions o, OpenPr open, string main, string[] said)
    {
        IRepository Of(string name)
        {
            return Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
            {
                ["get_Name"] = _ => name,
                ["get_DefaultBranch"] = _ => "main",
                ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>(name == open.Repo ? [open] : []),
                ["Head"] = _ => Task.FromResult(main),
                ["Login"] = _ => Task.FromResult("harness"),
                ["Thread"] = _ => Task.FromResult<IReadOnlyList<PrNote>>([.. said.Select((s, i) => new PrNote(DateTimeOffset.UtcNow.AddMinutes(i - 60), s, "crew"))]),
            });
        }

        var repos = new RepositorySet([.. o.Repositories.Select(r => (Of(r.Name), r))]);
        return (new SnapshotReader(new MemoryBoard(), repos, null!, o), repos);
    }

    static List<string> Lines(HarnessOptions o, BoardSnapshot board)
    {
        return WorkerPlanner.Make(board, Worker.Compile(o), HarnessLoop.PlannerOptionsOf(o)).Items.Select(i => i.ToString()).ToList();
    }

    [Theory]
    [InlineData(Fixture.Repo, "")]
    [InlineData(Fixture.Stack, "framework ")]
    public async Task AMachineWithItsGateOffWorksByTheVerdictsOthersWrote(string repo, string name)
    {
        var o = Machine("verify-pr");
        var green = Markers.Gate(true, Sha, Main);

        Assert.Equal([$"dev #1 (round ({name}PR #10: gate red))"], await Planned(o, repo, Main, Markers.Gate(false, Sha, Main)));
        Assert.Equal([$"review {name}PR #10 (story #1)"], await Planned(o, repo, Main, green));
        Assert.Equal([$"dev #1 (round ({name}PR #10 read findings at {Sha[..8]}))"], await Planned(o, repo, Main, green, Read("findings")));
        // A clean read whose merge waited is the reviewer's to land.
        Assert.Equal([$"review {name}PR #10 (story #1)"], await Planned(o, repo, Main, green, Read("approved")));
    }

    [Theory]
    [InlineData(Fixture.Repo)]
    [InlineData(Fixture.Stack)]
    public async Task AHeadWithNoVerdictIsNeitherGatedReadNorLandedThere(string repo)
    {
        var o = Machine("verify-pr");

        Assert.Empty(await Planned(o, repo, Main));
        Assert.Empty(await Planned(o, repo, Main, Read("approved")));
        Assert.Empty(await Planned(o, repo, Main, Markers.Gate(true, Sha, Main), Read("approved"), Markers.GateLapsed(Sha)));
        // The same head is the gate's on a machine that runs one.
        Assert.StartsWith("gate ", Assert.Single(await Planned(Machine(), repo, Main)));
    }

    [Fact]
    public void AMachineWithItsGateOffGatesNoPinAndNoMergeBack()
    {
        var board = new Fixture().Bump(30, "0.1.9", CiState.Red).MergeBack(40, "release/shop/20261221").Build();

        Assert.Empty(Lines(Machine("verify-pr"), board));
        Assert.Equal(2, Lines(Machine(), board).Count);
    }

    // Each switch turns off its own gate alone.
    [Fact]
    public void MainIsGatedByTheMachinesWhoseMainGateIsOn()
    {
        var board = new Fixture().Build() with { MainSha = Moved, MainGated = Main };

        Assert.Single(Lines(Machine(), board));
        Assert.Single(Lines(Machine("verify-pr"), board));
        Assert.Empty(Lines(Machine("verify-main"), board));
        Assert.Empty(Lines(Machine("verify-main", "verify-pr"), board));
    }

    [Theory]
    [InlineData("verify-main")]
    [InlineData("verify-main", "verify-pr")]
    public async Task AMachineWithItsMainGateOffHoldsWhatARedMainHolds(params string[] off)
    {
        var o = Machine(off);

        // A head red only where main is red waits for main to move, whoever read it clean.
        Assert.Empty(await Planned(o, Fixture.Repo, Main, Markers.GateWaits(Sha, Main), Read("approved")));

        // A red main's merged fix waits for a verdict at a head that holds it.
        using var main = await MainHistory.Create();
        var repo = new DevJobRunTests.FileRepository(main.Dir) { Landed = main.Merge };
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, o.DefaultRepository)]), null!, o);
        var red = new Fixture().Story(3, "Ready", "p1", title: "CI red on main: Foo").Build() with { MainSha = main.Fix };
        var at = DateTimeOffset.UtcNow;
        StatusMark[] before = [new(main.Parent, Markers.GateContext, false, at)];
        StatusMark[] holding = [new(main.Fix, Markers.GateContext, false, at), .. before];

        Assert.Empty(Lines(o, red with { UnjudgedFixes = await reader.ReadUnjudged(red.Issues, before) }));
        Assert.Equal(["dev #3 (red)"], Lines(o, red with { UnjudgedFixes = await reader.ReadUnjudged(red.Issues, holding) }));
    }

    [Fact]
    public void AGateJudgesWhateverThisMachineHasOn()
    {
        foreach (var o in new[] { Machine(), Machine("verify-pr"), Machine("verify-main"), Machine("verify-pr", "verify-main") })
        {
            var planner = HarnessLoop.PlannerOptionsOf(o);

            Assert.True(planner.Gates(Fixture.Repo, Fixture.Repo));
            Assert.True(planner.Gates(Fixture.Stack, Fixture.Repo));
        }
    }

    [Fact]
    public void TheStartLineSaysWhetherTheMachineGatesAndWhetherAGateJudges()
    {
        Assert.Equal("gate: runs on, judges acme/app on", HarnessLoop.GateLine(Machine()));
        Assert.Equal("gate: runs on, judges acme/app on", HarnessLoop.GateLine(Machine("verify-pr")));
        Assert.Equal("gate: runs off, judges acme/app on", HarnessLoop.GateLine(Machine("verify-pr", "verify-main")));

        // No Verify worker over PRs: their own CI judges them.
        var none = Machine();
        none.Workers.Remove("verify-pr");
        Assert.Equal("gate: runs off, judges acme/app off", HarnessLoop.GateLine(none));
        none.Workers.Remove("verify-main");
        Assert.Equal("gate: runs off, judges acme/app off", HarnessLoop.GateLine(none));
    }
}
