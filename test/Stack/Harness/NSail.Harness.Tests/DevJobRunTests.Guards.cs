// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using NSail.Harness.Agents;
using NSail.Harness.Builds;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// The repository's guards over a builder's commits before their push: the repository's own builder runs
// them through a scripted dotnet, and a red goes back to the seat that committed them.
public partial class DevJobRunTests
{
    const string Guard = "Arch.Tests.csproj";

    const string Red = """
        Test run for /slot/test/Arch.Tests/bin/Debug/Arch.Tests.dll (.NETCoreApp,Version=v11.0)
          Failed Arch.Tests.Guards.EveryAssertAllIsGuarded [12 ms]
          Error Message:
           Assert.All over an empty list proves nothing: src/App/OrdersTests.cs:41
          Stack Trace:
             at Arch.Tests.Guards.EveryAssertAllIsGuarded() in /slot/test/Arch.Tests/Guards.cs:line 20

        Failed!  - Failed:     1, Passed:    10, Skipped:     0, Total:    11, Duration: 1 s - Arch.Tests.dll (net11.0)
        """;

    string DotnetSaid => Path.Combine(_root, "dotnet.said");

    string DotnetState => Path.Combine(_root, "dotnet");

    string JobLog => File.ReadAllText(Path.Combine(_root, "job.log"));

    // Each dotnet the job ran, as it was called.
    string[] Dotnets => File.Exists(DotnetSaid) ? File.ReadAllLines(DotnetSaid) : [];

    // The scripted dotnet, first on every lane's PATH.
    sealed class Scripted(string bin) : ILaneEnvironment
    {
        public void Lane(IDictionary<string, string> env, bool credentials)
        {
            env["PATH"] = $"{bin}:{env["PATH"]}";
        }

        public void Seat(IDictionary<string, string> env)
        {
        }
    }

    // A builder's seat whose each run does the next thing it was given, the last one again past them, ends as
    // Ended says when it says, or as EndsAs says of that run, and says the session it was and the turns it took
    // when it is given any.
    sealed class Returning(string? session, int? turns, params Func<AgentRun, Task>[] does) : IAgent
    {
        public List<AgentRun> Runs { get; } = [];

        public AgentResult Ended { get; init; } = new(0, false, null, false, null);

        public Func<AgentRun, AgentResult?>? EndsAs { get; init; }

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            Runs.Add(run);
            await does[Math.Min(Runs.Count, does.Length) - 1](run);
            if (EndsAs?.Invoke(run) is { } ended) return ended;
            return Ended with { Session = session, Turns = turns };
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // The remote with a solution of two projects on main, and a dotnet that says each call, runs the script a
    // test left for the step, and ends each step as Dotnet set it, green when it set none.
    async Task<Scripted> SeedGuarded()
    {
        await Seed();
        var seed = Path.Combine(_root, "seed");
        foreach (var (path, text) in new[]
        {
            ("S.slnx", "<Solution>\n  <Project Path=\"src/App/App.csproj\" />\n  <Project Path=\"test/Arch.Tests/Arch.Tests.csproj\" />\n</Solution>\n"),
            ("src/App/App.csproj", "<Project />"),
            ("test/Arch.Tests/Arch.Tests.csproj", "<Project />"),
        })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(seed, path))!);
            await File.WriteAllTextAsync(Path.Combine(seed, path), text);
        }
        await Shell.Git(seed, "add", ".");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "a solution");
        await Shell.Git(seed, "push", "-q", "origin", "main");

        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        Directory.CreateDirectory(DotnetState);
        Executable.Write(Path.Combine(bin, "dotnet"), $"#!/bin/sh\necho \"$* held=${{HARNESS_LEASE_HELD-}}\" >> '{DotnetSaid}'\n[ -f '{DotnetState}'/$1.sh ] && . '{DotnetState}'/$1.sh\n[ -f '{DotnetState}'/$1.out ] && cat '{DotnetState}'/$1.out\n[ -f '{DotnetState}'/$1.exit ] && exit $(cat '{DotnetState}'/$1.exit)\nexit 0\n");
        return new Scripted(bin);
    }

    // How a step of the scripted dotnet ends from now on.
    void Dotnet(string step, int exit, string output)
    {
        File.WriteAllText(Path.Combine(DotnetState, $"{step}.out"), output + "\n");
        File.WriteAllText(Path.Combine(DotnetState, $"{step}.exit"), $"{exit}\n");
    }

    void DotnetGreen()
    {
        foreach (var f in Directory.EnumerateFiles(DotnetState)) File.Delete(f);
    }

    static BuildOptions Guards(int minutes = 10)
    {
        return new BuildOptions { Solution = "S.slnx", Configuration = "Debug", RestoreArgs = ["--locked-mode"], Guards = [Guard], GuardMinutes = minutes };
    }

    static async Task<string> Commit(AgentRun run, string path)
    {
        var file = Path.Combine(run.WorkDir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "work\n");
        await Shell.Git(run.WorkDir, "add", "--", path);
        await Shell.Git(run.WorkDir, "commit", "-q", "-m", path);
        return (await Shell.Git(run.WorkDir, "rev-parse", "HEAD")).Trim();
    }

    static Task Ends(AgentRun run, string file, string words)
    {
        return File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", file), words);
    }

    // A first run that commits one file and offers it as a PR.
    static async Task Offers(AgentRun run)
    {
        await Commit(run, "src/App/Orders.cs");
        await Ends(run, "pr.md", "feat: orders\n\nWords.");
    }

    [FactOn("unix")]
    public async Task ARepositoryThatNamesNoGuardsHasItsPushDeliveredWithNoTestRun()
    {
        var dotnet = await SeedGuarded();
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: new BuildOptions { Solution = "S.slnx" }, lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Empty(Dotnets);
        Assert.DoesNotContain("guards", JobLog);
        Assert.NotNull(await RemoteHead(Story));
    }

    [FactOn("unix")]
    public async Task GreenGuardsDeliverThePushAndTheSeatRunsOnce()
    {
        var dotnet = await SeedGuarded();
        var seat = new Returning(null, null, Offers);
        var board = Board();
        var leases = new BuildLeases(1);

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet, leases: leases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Collection(Dotnets,
            restore => Assert.Equal("restore guards.slnf --locked-mode held=1", restore),
            build => Assert.StartsWith("build guards.slnf --configuration Debug --no-restore ", build),
            test => Assert.StartsWith("test guards.slnf --configuration Debug --no-build ", test));
        Assert.All(Dotnets, d => Assert.EndsWith("held=1", d));
        Assert.Equal(0, leases.Held);
        Assert.DoesNotContain("uncommitted", JobLog);
        Assert.Contains("== guards: green", JobLog);
        Assert.Contains("Arch.Tests.csproj", await File.ReadAllTextAsync(Path.Combine(seat.Runs[0].WorkDir, "guards.slnf")));
        Assert.DoesNotContain("App.csproj", await File.ReadAllTextAsync(Path.Combine(seat.Runs[0].WorkDir, "guards.slnf")));
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.Sailed));
    }

    [FactOn("unix")]
    public async Task RedGuardsGoBackToTheSameSeatWithWhatFailedAndThePushWaitsForTheFix()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        string? whileFixing = "unread";
        var fix = "";
        var seat = new Returning(null, null, Offers, async run =>
        {
            whileFixing = await RemoteHead(Story);
            fix = await Commit(run, "src/App/OrdersTests.cs");
            DotnetGreen();
        });
        var board = Board();

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(2, seat.Runs.Count);
        Assert.Null(whileFixing);
        var order = seat.Runs[1].Prompt;
        Assert.StartsWith("build 1", order);
        Assert.Contains("`Arch.Tests.csproj`", order);
        Assert.Contains("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", order);
        Assert.Contains("Assert.All over an empty list proves nothing: src/App/OrdersTests.cs:41", order);
        Assert.Null(seat.Runs[1].Continues);
        Assert.Equal(seat.Runs[0].WorkDir, seat.Runs[1].WorkDir);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(fix, await RemoteHead(Story));
        Assert.Equal(2, Dotnets.Count(d => d.StartsWith("test ")));
        Assert.Single(Repo.Opened);
        Assert.Empty(Repo.Said);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.Sailed));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("guards", StringComparison.OrdinalIgnoreCase));
    }

    [FactOn("unix")]
    public async Task ASeatWhoseDriverKeepsItsSessionGoesOnInItWithTheOrderAloneAndTheVoyagesTurnsAndTime()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning("session-1", 40, Offers, async run =>
        {
            await Commit(run, "src/App/OrdersTests.cs");
            DotnetGreen();
        });

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.Equal("session-1", seat.Runs[1].Continues);
        Assert.StartsWith("The harness ran `Arch.Tests.csproj` on your commits", seat.Runs[1].Prompt);
        Assert.DoesNotContain("build 1", seat.Runs[1].Prompt);
        Assert.Equal(seat.Runs[0].MaxTurns - 40, seat.Runs[1].MaxTurns);
        Assert.InRange(seat.Runs[1].Timeout, TimeSpan.FromMinutes(1), seat.Runs[0].Timeout - TimeSpan.FromTicks(1));
    }

    [FactOn("unix")]
    public async Task ASecondReturnGoesOnInTheSameSessionWithTheTurnsEveryRunBeforeItLeft()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning("session-1", 40, Offers, run => Commit(run, "src/App/Try1.cs"), Fixes);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(3, seat.Runs.Count);
        Assert.Equal("session-1", seat.Runs[1].Continues);
        Assert.Equal("session-1", seat.Runs[2].Continues);
        Assert.StartsWith("The harness ran `Arch.Tests.csproj` on your commits", seat.Runs[2].Prompt);
        Assert.Equal(seat.Runs[0].MaxTurns - 40, seat.Runs[1].MaxTurns);
        Assert.Equal(seat.Runs[0].MaxTurns - 80, seat.Runs[2].MaxTurns);
        Assert.True(seat.Runs[2].Timeout < seat.Runs[1].Timeout);
        Assert.Contains("return 2 of 2", JobLog);
    }

    [FactOn("unix")]
    public async Task GuardsStillRedAfterTwoReturnsDeliverThePushAndLeaveItToTheGate()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var last = "";
        var seat = new Returning(null, null, Offers, async run => last = await Commit(run, $"src/App/Try{Guid.NewGuid():N}.cs"));
        var board = Board();

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(3, seat.Runs.Count);
        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(last, await RemoteHead(Story));
        Assert.Equal(3, Dotnets.Count(d => d.StartsWith("test ")));
        Assert.Contains("== guards: still red after 2 returns — the push is delivered and the gate judges it", JobLog);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.Sailed));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
    }

    [FactOn("unix")]
    public async Task AReturnThatCommitsNothingDeliversThePushWithNoSecondReturn()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers, _ => Task.CompletedTask);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(2, seat.Runs.Count);
        Assert.Equal("Opened", outcome.Event);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Single(Dotnets, d => d.StartsWith("test "));
        Assert.Contains("== guards: still red: the return committed nothing", JobLog);
    }

    // The repository's builder, its guards cut after a time shorter than any GuardMinutes names.
    public class CutGuards : DispatchProxy
    {
        IBuilder _builder = null!;
        TimeSpan _after;

        public static IBuilder Of(IBuilder builder, TimeSpan after)
        {
            var proxy = Create<IBuilder, CutGuards>();
            var cut = (CutGuards)(object)proxy;
            cut._builder = builder;
            cut._after = after;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IBuilder.Guards)) args![2] = _after;
            return method.Invoke(_builder, args);
        }
    }

    // The guards' tests say what they are given and then run past any clock a test sets.
    void TestsThatNeverEnd(string said = "")
    {
        File.WriteAllText(Path.Combine(DotnetState, "said.txt"), said + "\n");
        File.WriteAllText(Path.Combine(DotnetState, "test.sh"), $"cat '{Path.Combine(DotnetState, "said.txt")}'\nsleep 60\n");
    }

    [FactOn("unix")]
    public async Task GuardsCutByTheirTimeWithNoFailedTestNamedAreNoRedAndThePushIsDelivered()
    {
        var dotnet = await SeedGuarded();
        TestsThatNeverEnd();
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, guardTime: TimeSpan.FromSeconds(2));

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Single(Dotnets, d => d.StartsWith("test "));
        Assert.NotNull(await RemoteHead(Story));
        Assert.Contains("== guards: not judged — out of its 10 min; the push is delivered and the gate judges it", JobLog);
    }

    // A test the run named as failed before its clock cut it failed: the gate reads the same run red.
    [FactOn("unix")]
    public async Task GuardsCutByTheirTimeAfterNamingAFailedTestAreRedByIt()
    {
        var dotnet = await SeedGuarded();
        TestsThatNeverEnd(Red);
        var seat = new Returning(null, null, Offers, Fixes);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, guardTime: TimeSpan.FromSeconds(2));

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.Contains("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", seat.Runs[1].Prompt);
        Assert.Contains("== guards: green", JobLog);
    }

    [FactOn("unix")]
    public async Task GuardsCutByTheirTimeOnASaturatedMachineJudgeNothingWhateverTheyNamed()
    {
        var dotnet = await SeedGuarded();
        TestsThatNeverEnd(Red);
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, guardTime: TimeSpan.FromSeconds(2), pressure: new PressureReading(23.4, 12));

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Contains("== guards: not judged — out of its 10 min, the machine under pressure (", JobLog);
    }

    // NuGet says a download it tries again in the words a failed test is named in.
    const string Retried = "  Failed to download package 'Acme.Lib.1.0.0' from 'https://feed.example/acme.lib.1.0.0.nupkg'.\n  Retrying 'FindPackagesByIdAsync' for source 'https://feed.example/'.";

    [FactOn("unix")]
    public async Task ALineOfTheRestoreThatReadsAsAFailedTestIsNoRedWhenTheTestsNameNone()
    {
        var dotnet = await SeedGuarded();
        Dotnet("restore", 0, Retried);
        Dotnet("test", 1, "The active test run was aborted. Reason: Test host process crashed");
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Contains("== guards: not judged — its tests ended with none named as failed", JobLog);
    }

    [FactOn("unix")]
    public async Task ARedsOrderCarriesTheTestsFailuresAndNoLineOfTheRestore()
    {
        var dotnet = await SeedGuarded();
        Dotnet("restore", 0, Retried);
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers, Fixes);

        await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(2, seat.Runs.Count);
        Assert.Contains("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", seat.Runs[1].Prompt);
        Assert.DoesNotContain("Failed to download", seat.Runs[1].Prompt);
    }

    [FactOn("unix")]
    public async Task ASeatItsClockCutIsNotJudgedAndWhatItOfferedIsDelivered()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers) { Ended = new AgentResult(1, true, null, false, null) };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Empty(Dotnets);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Contains("== guards: not run: the voyage's time is up", JobLog);
    }

    [FactOn("unix")]
    public async Task ARestoreThatFailsIsNoRedThoughItsLinesReadAsAFailedTest()
    {
        var dotnet = await SeedGuarded();
        Dotnet("restore", 1, "/slot/test/Arch.Tests/Arch.Tests.csproj : error NU1301: Unable to load the service index for source https://feed.example/index.json.\n  Failed to restore /slot/test/Arch.Tests/Arch.Tests.csproj (in 2 sec).");
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Contains("== guards: not judged — it broke before its tests (exit 1: ", JobLog);
        Assert.Contains("NU1301", JobLog);
    }

    [FactOn("unix")]
    public async Task GuardsThatGetNoBuildTurnInTheirTimeJudgeNothing()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var leases = new BuildLeases(1);
        await leases.Acquire("gate-9", 0, CancellationToken.None);
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(minutes: 0), lane: dotnet, leases: leases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Empty(Dotnets);
        Assert.Equal(0, leases.Waiting);
        Assert.Contains("== guards: not judged — no build turn came in 0 min", JobLog);
    }

    // The guards are the branch's code in the seat's account: a push address they rewrite in the clone's own
    // configuration would send the harness's push, and its credential, elsewhere.
    [FactOn("unix")]
    public async Task WhatTheGuardsWriteInTheClonesConfigurationIsGoneBeforeThePush()
    {
        var dotnet = await SeedGuarded();
        var elsewhere = Path.Combine(_root, "elsewhere.git");
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", elsewhere);
        File.WriteAllText(Path.Combine(DotnetState, "test.sh"), $"printf '[url \"%s\"]\\n\\tinsteadOf = %s\\n' '{elsewhere}' '{Remote}' >> \"$(git rev-parse --path-format=absolute --git-common-dir)/config\"\n");
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Contains("== guards: green", JobLog);
        Assert.NotNull(await RemoteHead(Story));
        Assert.NotEqual(0, (await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/heads/{Story}"], elsewhere)).ExitCode);
    }

    [FactOn("unix")]
    public async Task AReturnThatEndsInAHandOffEndsTheJobAsAHandOffDoes()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers, async run =>
        {
            await Commit(run, "src/App/OrdersTests.cs");
            await Ends(run, "handoff.md", "The guard asks for a rule this story does not hold: the next voyage reads it.");
        });
        var board = Board();

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(2, seat.Runs.Count);
        Assert.Equal("HandedOff", outcome.Event);
        Assert.Equal("handed off, work pushed", outcome.Summary);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Empty(Repo.Opened);
        Assert.Single(Dotnets, d => d.StartsWith("test "));
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("the next voyage reads it"));
    }

    [FactOn("unix")]
    public async Task AHandOffWithWorkToPushIsNotJudgedByTheGuards()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, async run =>
        {
            await Commit(run, "src/App/Orders.cs");
            await Ends(run, "handoff.md", "Half done: the list is built, the form is not.");
        });

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("HandedOff", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Empty(Dotnets);
    }

    // The remote's main one commit on, which no other test's main is, and what its gate found red there.
    async Task<string> MainRedOn(params string[] failed)
    {
        var seed = Path.Combine(_root, "seed");
        await File.WriteAllTextAsync(Path.Combine(seed, "main.txt"), Guid.NewGuid().ToString());
        await Shell.Git(seed, "add", "main.txt");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "main moved");
        await Shell.Git(seed, "push", "-q", "origin", "main");
        var main = (await RemoteHead("main"))!;
        if (failed.Length > 0) MainGateJob.FoundRed(main, failed.ToHashSet());
        return main;
    }

    // A second run that commits a fix the guards pass.
    async Task Fixes(AgentRun run)
    {
        await Commit(run, "src/App/OrdersTests.cs");
        DotnetGreen();
    }

    [FactOn("unix")]
    public async Task ARedThatIsAllMainsWhereTheBranchWasCutSendsNoSeatBackAndThePushIsDelivered()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var main = await MainRedOn("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", "Failed Arch.Tests.Guards.Another");
        var seat = new Returning(null, null, Offers);
        var board = Board();

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Contains($"== guards: red only where main is red at {main[..8]} — the push is delivered and the gate judges it", JobLog);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("guards", StringComparison.OrdinalIgnoreCase));
    }

    // A story built on a line's branch that stands on a commit main's gate found red: the line moves by no fix of main's,
    // so the red is the branch's and goes back to the seat.
    [FactOn("unix")]
    public async Task ARedOnALinesBranchIsTheBranchsThoughMainsGateFoundItsBaseRed()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var main = await MainRedOn("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", "Failed Arch.Tests.Guards.Another");
        await Shell.Git(Remote, "update-ref", "refs/heads/release/acme/1.3", main);
        _fixes = true;
        var board = Board();
        var release = board.Add(7, "Acme, a release", stage: Stages.Backlog, labels: ["release", "area:acme"]);
        release.Milestone = board.Titled("acme/v1.3.1").Number;
        board.Cards[1].Milestone = release.Milestone;
        var seat = new Returning(null, null, Offers, Fixes);

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet, configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
        Assert.Equal(2, seat.Runs.Count);
        Assert.DoesNotContain("red only where main is red", JobLog);
    }

    [FactOn("unix")]
    public async Task ARedWithATestMainDoesNotHoldRedGoesBackToTheSeatWhichSaysARedNotItsOwnInItsPrWords()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        await MainRedOn("Failed Arch.Tests.Guards.Another");
        var seat = new Returning(null, null, Offers, Fixes);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.DoesNotContain("red only where main is red", JobLog);
        var order = seat.Runs[1].Prompt;
        Assert.Contains("say so in your `pr.md`, which you leave in place", order);
        Assert.DoesNotContain("cannot finish", order);
        Assert.DoesNotContain("wall", order);
    }

    [FactOn("unix")]
    public async Task TheRedMainStorysOwnRedIsItsWorkThoughMainHoldsIt()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        await MainRedOn("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded");
        var seat = new Returning(null, null, Offers, Fixes);
        var board = new MemoryBoard();
        board.Add(1, title: $"{new HarnessTexts().MainRedTitle}: Arch.Tests", stage: Stages.Ready);

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.DoesNotContain("red only where main is red", JobLog);
    }

    [FactOn("unix")]
    public async Task MainsRedThatCannotBeReadLeavesTheRedTheBranchs()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        await MainRedOn();
        var board = Board();
        var seat = new Returning(null, null, async run =>
        {
            await Offers(run);
            board.OpenTitledThrows = new ProviderException("the board did not answer");
        }, async run =>
        {
            board.OpenTitledThrows = null;
            await Fixes(run);
        });

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.Contains("== guards: main's red could not be read (the board did not answer): the red is taken as the branch's", JobLog);
    }

    // A release holds the one build turn through its steps: the guards of a builder it runs as one wait for no other.
    [FactOn("unix")]
    public async Task TheGuardsOfABuilderRunWithinAReleaseTakeNoBuildTurnOfTheirOwn()
    {
        var dotnet = await SeedGuarded();
        var release = new WorkItem(WorkKind.Release, null, null, "release", "release", Worker: "release-acme");
        var leases = new BuildLeases(1);
        var turn = await leases.Acquire(JobContext.HolderOf(release), 0, CancellationToken.None);
        var seat = new Returning(null, null, Offers);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(minutes: 1), lane: dotnet, leases: leases, within: release);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(3, Dotnets.Length);
        Assert.All(Dotnets, d => Assert.EndsWith("held=1", d));
        Assert.Contains("== under the build turn its job holds", JobLog);
        Assert.Contains("== guards: green", JobLog);
        Assert.Equal(turn, Assert.Single(leases.Holders()));
        Assert.Equal(0, leases.Waiting);
    }

    // The guards' tests hold until the job is stopped, and say when they started.
    string HeldTests()
    {
        var started = Path.Combine(_root, "tests.started");
        File.WriteAllText(Path.Combine(DotnetState, "test.sh"), $": > '{started}'\nsleep 60\n");
        return started;
    }

    static async Task Until(Func<bool> met)
    {
        for (var i = 0; !met(); i++)
        {
            Assert.True(i < 600, "what the test waits for never came");
            await Task.Delay(50);
        }
    }

    [FactOn("unix")]
    public async Task AStopWhileTheGuardsRunDeliversTheEndingTheSeatLeftAndRescuesNothing()
    {
        var dotnet = await SeedGuarded();
        var started = HeldTests();
        var seat = new Returning(null, null, Offers);
        var board = Board();
        using var stop = new CancellationTokenSource();

        var job = Run(seat, board, new Lines(), build: Guards(), lane: dotnet, stop: stop.Token);
        await Until(() => File.Exists(started) || job.IsCompleted);
        await stop.CancelAsync();
        var outcome = await job;

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Null(await RemoteHead(Rescue));
        Assert.Single(Repo.Opened);
        Assert.Contains("== guards: stopped while they judged — the ending the seat left is delivered", JobLog);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.Sailed));
    }

    [FactOn("unix")]
    public async Task AStopWhileTheGuardsWaitForTheirBuildTurnDeliversTheEndingTheSeatLeft()
    {
        var dotnet = await SeedGuarded();
        var leases = new BuildLeases(1);
        await leases.Acquire("gate-9", 0, CancellationToken.None);
        var seat = new Returning(null, null, Offers);
        using var stop = new CancellationTokenSource();

        var job = Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, leases: leases, stop: stop.Token);
        await Until(() => leases.Waiting == 1 || job.IsCompleted);
        await stop.CancelAsync();
        var outcome = await job;

        Assert.Equal("Opened", outcome.Event);
        Assert.Empty(Dotnets);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Null(await RemoteHead(Rescue));
        Assert.Equal(0, leases.Waiting);
    }

    [FactOn("unix")]
    public async Task AStopThatCutsASeatSentBackIsTheRescuesAndNoPrIsOpened()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        using var stop = new CancellationTokenSource();
        var cut = "";
        var seat = new Returning(null, null, Offers, async run =>
        {
            cut = await Commit(run, "src/App/OrdersTests.cs");
            await stop.CancelAsync();
            throw new OperationCanceledException(stop.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, stop: stop.Token));

        Assert.Equal(2, seat.Runs.Count);
        Assert.Equal(cut, await RemoteHead(Rescue));
        Assert.Null(await RemoteHead(Story));
        Assert.Empty(Repo.Opened);
    }

    [FactOn("unix")]
    public async Task AJobThatLostItsLockDeliversNothingWhenItIsStoppedWhileItsGuardsRun()
    {
        var dotnet = await SeedGuarded();
        var started = HeldTests();
        var seat = new Returning(null, null, Offers);
        using var stop = new CancellationTokenSource();

        var job = Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet, lost: true, stop: stop.Token);
        await Until(() => File.Exists(started) || job.IsCompleted);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.Null(await RemoteHead(Story));
        Assert.Null(await RemoteHead(Rescue));
        Assert.Empty(Repo.Opened);
    }

    // A first run that offers its commit as a PR and leaves a file it wrote and one it changed out of it.
    static async Task OffersWithWorkLeftUncommitted(AgentRun run)
    {
        await Offers(run);
        await File.WriteAllTextAsync(Path.Combine(run.WorkDir, "src", "App", "Draft.cs"), "draft\n");
        await File.AppendAllTextAsync(Path.Combine(run.WorkDir, "src", "App", "App.csproj"), "\n");
    }

    [FactOn("unix")]
    public async Task ARedOverACheckoutWithUncommittedWorkNamesTheFilesThePushDoesNotCarry()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, OffersWithWorkLeftUncommitted, Fixes);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        var order = seat.Runs[1].Prompt;
        Assert.Contains("**Not committed when it ran:**", order);
        Assert.Contains("the push carries your commits alone", order);
        Assert.Contains("- `src/App/Draft.cs`", order);
        Assert.Contains("- `src/App/App.csproj`", order);
        Assert.DoesNotContain("- `src/App/Orders.cs`", order);
        Assert.DoesNotContain(".voyage", order[order.IndexOf("**Not committed", StringComparison.Ordinal)..]);
    }

    [FactOn("unix")]
    public async Task ARedOverACleanCheckoutSaysNothingOfUncommittedWork()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers, Fixes);

        await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.DoesNotContain("Not committed", seat.Runs[1].Prompt);
        Assert.DoesNotContain("uncommitted", JobLog);
    }

    [FactOn("unix")]
    public async Task AGreenOverACheckoutWithUncommittedWorkSaysSoInTheLog()
    {
        var dotnet = await SeedGuarded();
        var seat = new Returning(null, null, OffersWithWorkLeftUncommitted);

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Single(seat.Runs);
        Assert.Contains("== guards: green — over a checkout with 2 uncommitted file(s), which the push does not carry: ", JobLog);
        Assert.Contains("src/App/Draft.cs", JobLog);
        Assert.Contains("src/App/App.csproj", JobLog);
    }

    // The driver's answer to a session it does not hold: an error before any turn, the id asked for said back.
    static AgentResult NoSuchSession(AgentRun run)
    {
        return new AgentResult(1, false, null, false, null) { Session = run.Continues, Turns = 0 };
    }

    [FactOn("unix")]
    public async Task ASessionThatCannotBeResumedIsSaidAndTheSeatIsSeatedAfreshOnceWithNoReturnCounted()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning("session-1", 40, Offers, _ => Task.CompletedTask, run => Commit(run, "src/App/Try1.cs"), _ => Task.CompletedTask, run => Commit(run, "src/App/Try2.cs"))
        {
            EndsAs = run => run.Continues is null ? null : NoSuchSession(run),
        };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(new[] { "none", "session-1", "none", "session-1", "none" }, seat.Runs.Select(r => r.Continues ?? "none").ToArray());
        Assert.StartsWith("The harness ran", seat.Runs[1].Prompt);
        Assert.StartsWith("build 1", seat.Runs[2].Prompt);
        Assert.Contains("Failed Arch.Tests.Guards.EveryAssertAllIsGuarded", seat.Runs[2].Prompt);
        Assert.Equal(seat.Runs[0].WorkDir, seat.Runs[2].WorkDir);
        Assert.Equal(seat.Runs[0].MaxTurns - 40, seat.Runs[2].MaxTurns);
        Assert.Equal(seat.Runs[0].MaxTurns - 80, seat.Runs[4].MaxTurns);
        Assert.Equal(2, JobLog.Split("== guards: the session could not be resumed — the seat is seated again on its dossier and the order").Length - 1);
        Assert.Contains("== guards: still red after 2 returns", JobLog);
        Assert.Equal(3, Dotnets.Count(d => d.StartsWith("test ")));
    }

    [FactOn("unix")]
    public async Task AResumedRunWhoseProcessEndedWithNoResultIsSeatedAfresh()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning("session-1", 40, Offers, _ => Task.CompletedTask, Fixes)
        {
            EndsAs = run => run.Continues is null ? null : new AgentResult(1, false, null, false, null, new AgentApiFailure(null, 1)),
        };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(3, seat.Runs.Count);
        Assert.Null(seat.Runs[2].Continues);
        Assert.Contains("== guards: the session could not be resumed", JobLog);
        Assert.Contains("== guards: green", JobLog);
    }

    [FactOn("unix")]
    public async Task AResumedRunItsAgentsApiEndedIsNotSeatedAgain()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning("session-1", 40, Offers, _ => Task.CompletedTask)
        {
            EndsAs = run => run.Continues is null ? null : new AgentResult(1, false, null, false, null, new AgentApiFailure(529)) { Session = run.Continues, Turns = 0 },
        };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.DoesNotContain("could not be resumed", JobLog);
    }

    // The harness writes the guards' filter as its own account, in a checkout the seat's account wrote.
    [FactOn("unix")]
    public async Task ALinkWhereTheGuardsFilterIsWrittenIsRefusedAndWhatItNamesIsLeftAsItWas()
    {
        var dotnet = await SeedGuarded();
        var outside = Path.Combine(_root, "outside.txt");
        await File.WriteAllTextAsync(outside, "not the seat's\n");
        var seat = new Returning(null, null, async run =>
        {
            await Offers(run);
            File.CreateSymbolicLink(Path.Combine(run.WorkDir, "guards.slnf"), outside);
        });

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal("not the seat's\n", await File.ReadAllTextAsync(outside));
        Assert.Empty(Dotnets);
        Assert.Contains("== guards: not judged — it broke before its tests (", JobLog);
        Assert.Contains("guards.slnf is a link in the checkout", JobLog);
    }

    [FactOn("unix")]
    public async Task AFileWhereTheGuardsFilterIsWrittenIsReplacedNotWrittenThrough()
    {
        var dotnet = await SeedGuarded();
        var outside = Path.Combine(_root, "outside.txt");
        await File.WriteAllTextAsync(outside, "not the seat's\n");
        var seat = new Returning(null, null, async run =>
        {
            await Offers(run);
            Assert.Equal(0, (await Shell.Run("ln", [outside, Path.Combine(run.WorkDir, "guards.slnf")], run.WorkDir)).ExitCode);
        });

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal("not the seat's\n", await File.ReadAllTextAsync(outside));
        Assert.Contains("== guards: green", JobLog);
        Assert.Contains("Arch.Tests.csproj", await File.ReadAllTextAsync(Path.Combine(seat.Runs[0].WorkDir, "guards.slnf")));
    }

    // A theory's failed case is named with its data, as long as the data is.
    [FactOn("unix")]
    public async Task AFailedTestsNameIsCutInTheOrderHoweverLongItsDataIs()
    {
        var dotnet = await SeedGuarded();
        var data = new string('x', 6000);
        Dotnet("test", 1, Red.Replace("EveryAssertAllIsGuarded [12 ms]", $"EveryFileIsGuarded(text: \"{data}\") [12 ms]"));
        var seat = new Returning(null, null, Offers, Fixes);

        await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        var order = seat.Runs[1].Prompt;
        Assert.Contains("Failed Arch.Tests.Guards.EveryFileIsGuarded(text: \"xxxx", order);
        Assert.DoesNotContain(data, order);
        Assert.All(order.Split('\n').Where(l => l.Contains("EveryFileIsGuarded")), line => Assert.InRange(line.Length, 1, 420));
    }

    [FactOn("unix")]
    public async Task AUsageWallMetOnAReturnIsReportedThoughThePrIsDelivered()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var until = DateTimeOffset.UtcNow.AddHours(3);
        var seat = new Returning(null, null, Offers, _ => Task.CompletedTask)
        {
            EndsAs = run => run.Prompt.Contains("The harness ran") ? new AgentResult(1, false, until, true, null) : null,
        };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.NotNull(await RemoteHead(Story));
        Assert.Equal(until, outcome.QuotaUntil);
    }

    // A return that dies leaves the first ending where it was: the PR it offered is opened whatever ended the return.
    async Task TheReturnDiesAndThePrIsOpened(AgentResult died)
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var seat = new Returning(null, null, Offers, run => Commit(run, "src/App/Half.cs"))
        {
            EndsAs = run => run.Prompt.Contains("The harness ran") ? died : null,
        };

        var outcome = await Run(seat, Board(), new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(2, seat.Runs.Count);
        Assert.Single(Repo.Opened);
        Assert.Null(outcome.QuotaUntil);
        Assert.Single(Dotnets, d => d.StartsWith("test "));
        Assert.Contains("== guards: not run: ", JobLog);
    }

    [FactOn("unix")]
    public Task AReturnItsAgentsApiEndedStillOpensThePrTheSeatOffered()
    {
        return TheReturnDiesAndThePrIsOpened(new AgentResult(1, false, null, false, null, new AgentApiFailure(529)));
    }

    [FactOn("unix")]
    public Task AReturnItsClockCutStillOpensThePrTheSeatOffered()
    {
        return TheReturnDiesAndThePrIsOpened(new AgentResult(-1, true, null, false, null));
    }

    // What a seat sent back does to its own ending is its ending: with the PR's words gone there is none.
    [FactOn("unix")]
    public async Task AReturnThatRemovesItsPrWordsEndsAsAVoyageThatLeftNoEnding()
    {
        var dotnet = await SeedGuarded();
        Dotnet("test", 1, Red);
        var kept = "";
        var seat = new Returning(null, null, Offers, async run =>
        {
            kept = await Commit(run, "src/App/OrdersTests.cs");
            File.Delete(Path.Combine(run.WorkDir, ".voyage", "out", "pr.md"));
        });
        var board = Board();

        var outcome = await Run(seat, board, new Lines(), build: Guards(), lane: dotnet);

        Assert.Equal(2, seat.Runs.Count);
        Assert.Single(Dotnets, d => d.StartsWith("test "));
        Assert.Empty(Repo.Opened);
        Assert.True(outcome.Failed);
        Assert.Equal(kept, await RemoteHead(Story));
    }
}
