// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using Microsoft.Extensions.Logging;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A slot's browser check: Chromium launched through the slot's own Playwright library as the seat, a
// failed slot kept out of build rounds until a check passes there again, and the status that says so.
public sealed class BrowserCheckTests : IDisposable
{
    const string Died = "TargetClosedException: Process exited";

    readonly string _root = Directory.CreateTempSubdirectory("browser-check").FullName;
    readonly Lines _log = new();
    readonly List<(string File, IReadOnlyList<string> Args, string Dir, IDictionary<string, string> Env, string? RunAs, TimeSpan Timeout, CancellationToken Ct)> _runs = [];
    readonly Queue<ShellResult> _answers = new();

    // What the library's `install chromium` answers, in order; one with none queued succeeds.
    readonly Queue<ShellResult> _installs = new();

    IEnumerable<IReadOnlyList<string>> Installs => _runs.Where(r => Installing(r.Args)).Select(r => r.Args);

    IEnumerable<IReadOnlyList<string>> Launches => _runs.Where(r => !Installing(r.Args)).Select(r => r.Args);

    static bool Installing(IReadOnlyList<string> args)
    {
        return args is [.., "install", "chromium"];
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    string Slot(int n)
    {
        return Path.Combine(_root, $"slot-{n}");
    }

    // A suite built in the slot: its bin carries the library, as `dotnet build` leaves it.
    string Built(int n, string suite = "App.E2E", bool runtime = true, params string[] under)
    {
        var bin = Path.Combine([Slot(n), "test", suite, "bin", "Release", "net10.0", .. under]);
        Directory.CreateDirectory(bin);
        foreach (var file in runtime ? ["Microsoft.Playwright.dll", $"{suite}.dll", $"{suite}.deps.json", $"{suite}.runtimeconfig.json"] : new[] { "Microsoft.Playwright.dll" })
        {
            File.WriteAllText(Path.Combine(bin, file), "");
        }
        return bin;
    }

    // What the launch throws instead of answering, after it wrote its capture.
    Exception? _throws;

    // The launch writes its capture where it was told, as Playwright's CLI does, whatever it answers next.
    BrowserCheck Check()
    {
        return new BrowserCheck(n => [Slot(n)], _ => Task.FromResult<IDictionary<string, string>>(new Dictionary<string, string> { ["SEAT_ONLY"] = "1" }), () => "seat", _log)
        {
            Run = (file, args, dir, env, runAs, timeout, ct) =>
            {
                _runs.Add((file, args, dir, env, runAs, timeout, ct));
                if (Installing(args)) return Task.FromResult(_installs.TryDequeue(out var installed) ? installed : new ShellResult(0, "", false));
                File.WriteAllBytes(args[^1], []);
                if (_throws is { } e) throw e;
                return Task.FromResult(_answers.Dequeue());
            },
        };
    }

    static ShellResult Launch(bool ok)
    {
        return ok
            ? new ShellResult(0, "Navigating to about:blank\nCapturing screenshot\n", false)
            : new ShellResult(1, $"Navigating to about:blank\n{Died}\n╔════╗\n║ Looks like Playwright was just installed ║\n╚════╝\n", false);
    }

    // A launch that fails before and after the revision is brought: the browser is there and does not start.
    void Fails()
    {
        _answers.Enqueue(Launch(ok: false));
        _answers.Enqueue(Launch(ok: false));
    }

    // Playwright's answer when the seat's cache lacks the revision the library wants.
    static ShellResult Missing()
    {
        return new ShellResult(1, "Navigating to about:blank\nExecutable doesn't exist at /home/seat/.cache/ms-playwright/chromium_headless_shell-1200/chrome-linux/headless_shell\n╔════╗\n║ Looks like Playwright was just installed or updated. ║\n╚════╝\n", false);
    }

    [Fact]
    public async Task ARevisionTheSeatsCacheLacksIsBroughtAsTheSeatThroughTheSlotsLibraryAndTheSlotIsOk()
    {
        var bin = Built(1);
        Built(2);
        foreach (var _ in new[] { 1, 2 })
        {
            _answers.Enqueue(Missing());
            _answers.Enqueue(Launch(ok: true));
        }
        var check = Check();

        Assert.Equal(SlotBrowser.Ok, (await check.Check(1)).State);
        Assert.Equal(SlotBrowser.Ok, (await check.Check(2)).State);
        check.ReportMachine();

        Assert.Null(check.MachineFailure);
        Assert.Empty(_log.Errors);
        Assert.True(await check.Usable(1));
        var install = _runs[1];
        Assert.Equal(["install", "chromium"], install.Args.TakeLast(2));
        Assert.Equal("dotnet", install.File);
        Assert.Equal("seat", install.RunAs);
        Assert.Equal(bin, install.Env["PLAYWRIGHT_DRIVER_SEARCH_PATH"]);
        Assert.Contains(Path.Combine(bin, "Microsoft.Playwright.dll"), install.Args);
        Assert.Contains(Path.Combine(bin, "App.E2E.runtimeconfig.json"), install.Args);
        Assert.Equal(BrowserCheck.InstallTimeout, install.Timeout);
        Assert.Equal(BrowserCheck.Timeout, _runs[2].Timeout);
        Assert.True(BrowserCheck.InstallTimeout > BrowserCheck.Timeout);
        Assert.Equal(2, Installs.Count());
        Assert.Equal(4, Launches.Count());
    }

    // What the library's bundled node answers on a box without libatomic.so.1, to a launch and to an install alike.
    static ShellResult NoLibatomic(string bin)
    {
        return new ShellResult(127, $"{bin}/.playwright/node/linux-x64/node: error while loading shared libraries: libatomic.so.1: cannot open shared object file: No such file or directory\n", false);
    }

    // A node on the machine's PATH, as an npm step finds it.
    string MachineNode(string name = "node")
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name, "bin")).FullName;
        var node = Path.Combine(dir, OperatingSystem.IsWindows() ? "node.exe" : "node");
        File.WriteAllText(node, "");
        return node;
    }

    [Fact]
    public async Task ABoxWhosePlaywrightNodeCannotLoadLaunchesEverySlotThroughTheMachinesNode()
    {
        var node = MachineNode();
        var bins = new[] { 1, 2, 3 }.Select(n => Built(n)).ToList();
        var check = new BrowserCheck(n => [Slot(n)], async _ =>
        {
            var env = new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(node) + Path.PathSeparator + Path.Combine(_root, "elsewhere") };
            await PlaywrightNode.Lend(env, version: (_, _) => Task.FromResult<string?>("v22.23.5\n"));
            return env;
        }, () => "seat", _log)
        {
            Run = (file, args, dir, env, runAs, timeout, ct) =>
            {
                _runs.Add((file, args, dir, env, runAs, timeout, ct));
                var bin = Path.GetDirectoryName(args.First(a => a.EndsWith("Microsoft.Playwright.dll", StringComparison.Ordinal)))!;
                return Task.FromResult(env.TryGetValue(PlaywrightNode.Variable, out var lent) && lent == node ? Launch(ok: true) : NoLibatomic(bin));
            },
        };

        foreach (var n in new[] { 1, 2, 3 }) await check.Check(n);
        check.ReportMachine();

        Assert.Null(check.MachineFailure);
        Assert.Empty(_log.Errors);
        Assert.All(check.Slots, s => Assert.Equal(SlotBrowser.Ok, s.State));
        Assert.All(_runs, r => Assert.Equal(node, r.Env[PlaywrightNode.Variable]));
        Assert.Equal(3, Launches.Count());
        Assert.Equal(bins, _runs.Select(r => r.Env["PLAYWRIGHT_DRIVER_SEARCH_PATH"]));
    }

    // The check keeps the seat's environment it built at start; a version read that failed then leaves it with no
    // node, and the check's next launch is lent one once a read answers, with no restart.
    [Fact]
    public async Task ASeatsEnvironmentBuiltWhileTheVersionReadFailedIsLentTheNodeByALaterCheck()
    {
        var node = MachineNode();
        Built(1);
        var answers = new Queue<string?>([null, null, "v22.23.5\n"]);
        Task<string?> Read(string n, CancellationToken _)
        {
            return Task.FromResult(answers.Dequeue());
        }
        var built = 0;
        var check = new BrowserCheck(n => [Slot(n)], async _ =>
        {
            built++;
            var env = new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(node)! };
            await PlaywrightNode.Lend(env, version: Read);
            return env;
        }, () => "seat", _log)
        {
            LendNode = (env, ct) => PlaywrightNode.Lend(env, ct: ct, version: Read),
            Run = (file, args, dir, env, runAs, timeout, ct) =>
            {
                _runs.Add((file, args, dir, env, runAs, timeout, ct));
                var bin = Path.GetDirectoryName(args.First(a => a.EndsWith("Microsoft.Playwright.dll", StringComparison.Ordinal)))!;
                return Task.FromResult(env.TryGetValue(PlaywrightNode.Variable, out var lent) && lent == node ? Launch(ok: true) : NoLibatomic(bin));
            },
        };

        Assert.Equal(SlotBrowser.Failed, (await check.Check(1)).State);
        Assert.Equal(SlotBrowser.Ok, (await check.Check(1)).State);

        Assert.Equal(1, built);
        Assert.Empty(answers);
        Assert.Equal(node, _runs[^1].Env[PlaywrightNode.Variable]);
        Assert.Contains(_log.Infos, i => i.Contains("slot 1: the browser check passes again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ANodeTheLaneNamesOneTooOldOrNoneOnThePathLendsNothingOfItsOwn()
    {
        var node = MachineNode();
        var path = Path.GetDirectoryName(node)!;
        var named = new Dictionary<string, string> { ["PATH"] = path, [PlaywrightNode.Variable] = "/opt/node/bin/node" };
        var old = new Dictionary<string, string> { ["PATH"] = path };
        var none = new Dictionary<string, string> { ["PATH"] = Path.Combine(_root, "elsewhere") };
        var broken = new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(MachineNode("broken"))! };

        await PlaywrightNode.Lend(named, version: (_, _) => Task.FromResult<string?>("v22.0.0"));
        await PlaywrightNode.Lend(old, version: (_, _) => Task.FromResult<string?>("v16.20.2"));
        await PlaywrightNode.Lend(none, version: (_, _) => Task.FromResult<string?>("v22.0.0"));
        await PlaywrightNode.Lend(broken, version: (_, _) => Task.FromResult<string?>(null));

        Assert.Equal("/opt/node/bin/node", named[PlaywrightNode.Variable]);
        Assert.All([old, none, broken], env => Assert.False(env.ContainsKey(PlaywrightNode.Variable)));
    }

    // A read that failed (no answer, a timeout, an answer with no version) is read again by the next lane, so one
    // busy start does not leave the process on the bundled node; one that answered is kept. Each decline is logged once.
    [Fact]
    public async Task AFailedVersionReadIsReadAgainAndAnAnswerIsKeptWithEachDeclineLoggedOnce()
    {
        var node = MachineNode();
        var old = MachineNode("old");
        var answers = new Dictionary<string, Queue<string?>>
        {
            [node] = new(["", null, "v22.23.5\n", null]),
            [old] = new(["v16.20.2", "v22.0.0"]),
        };
        var reads = 0;
        Task<string?> Read(string n, CancellationToken _)
        {
            reads++;
            return Task.FromResult(answers[n].Dequeue());
        }
        async Task<Dictionary<string, string>> Lane(string n)
        {
            var env = new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(n)! };
            await PlaywrightNode.Lend(env, _log, version: Read);
            return env;
        }

        var lanes = new List<Dictionary<string, string>>();
        for (var i = 0; i < 4; i++) lanes.Add(await Lane(node));
        var olds = new[] { await Lane(old), await Lane(old) };

        Assert.All(lanes[..2], env => Assert.False(env.ContainsKey(PlaywrightNode.Variable)));
        Assert.All(lanes[2..], env => Assert.Equal(node, env[PlaywrightNode.Variable]));
        Assert.All(olds, env => Assert.False(env.ContainsKey(PlaywrightNode.Variable)));
        Assert.Equal(4, reads);
        Assert.Single(_log.Warnings, w => w.Contains(node, StringComparison.Ordinal));
        Assert.Contains($"{node} did not report its version", _log.Warnings.Single(w => w.Contains(node, StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains($"{old} is version 16, older than {PlaywrightNode.Oldest}", _log.Warnings.Single(w => w.Contains(old, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChromiumThatDoesNotStartThroughTheMachinesNodeStillFailsTheSlotLoggedOnce()
    {
        var node = MachineNode();
        Built(4);
        _answers.Enqueue(new ShellResult(1, "Navigating to about:blank\nerror while loading shared libraries: libnss3.so: cannot open shared object file\n", false));
        _answers.Enqueue(new ShellResult(1, "Navigating to about:blank\nerror while loading shared libraries: libnss3.so: cannot open shared object file\n", false));
        var check = new BrowserCheck(n => [Slot(n)], async _ =>
        {
            var env = new Dictionary<string, string> { ["PATH"] = Path.GetDirectoryName(node)! };
            await PlaywrightNode.Lend(env, version: (_, _) => Task.FromResult<string?>("v22.23.5"));
            return env;
        }, () => "seat", _log)
        {
            Run = (file, args, dir, env, runAs, timeout, ct) =>
            {
                _runs.Add((file, args, dir, env, runAs, timeout, ct));
                return Task.FromResult(Installing(args) ? new ShellResult(0, "", false) : _answers.Dequeue());
            },
        };

        var result = await check.Check(4);
        check.ReportMachine();
        check.ReportMachine();

        Assert.Equal(SlotBrowser.Failed, result.State);
        Assert.Contains("libnss3.so", result.Error, StringComparison.Ordinal);
        Assert.Single(_log.Errors, e => e.Contains("slot 4", StringComparison.Ordinal));
        Assert.Single(_log.Errors, e => e.Contains("every slot", StringComparison.Ordinal));
        Assert.Equal(node, _runs[0].Env[PlaywrightNode.Variable]);
    }

    [Theory]
    [InlineData("v22.23.5\n", 22)]
    [InlineData("v18.0.0", 18)]
    [InlineData("node: not found", null)]
    [InlineData("", null)]
    public void ANodesVersionIsReadByItsMajor(string version, int? major)
    {
        Assert.Equal(major, PlaywrightNode.Major(version));
    }

    [Fact]
    public async Task ARevisionThatCannotBeBroughtFailsTheSlotWithTheInstallsLastLinesLoggedOnce()
    {
        Built(4);
        _answers.Enqueue(Missing());
        _installs.Enqueue(new ShellResult(1, "Downloading Chromium\nError: getaddrinfo EAI_AGAIN cdn.playwright.dev\n", false));
        var check = Check();

        var result = await check.Check(4);
        check.ReportMachine();

        Assert.Equal(SlotBrowser.Failed, result.State);
        Assert.StartsWith("exit 1: Navigating to about:blank | Executable doesn't exist", result.Error, StringComparison.Ordinal);
        Assert.EndsWith(" — install chromium: exit 1: Downloading Chromium | Error: getaddrinfo EAI_AGAIN cdn.playwright.dev", result.Error, StringComparison.Ordinal);
        Assert.Single(_log.Errors, e => e.Contains("EAI_AGAIN", StringComparison.Ordinal) && e.Contains("slot 4", StringComparison.Ordinal));
        Assert.Single(_log.Errors, e => e.Contains("every slot", StringComparison.Ordinal));
        Assert.Single(Launches);
        Assert.Equal(2, _runs.Count);
    }

    [Fact]
    public async Task ARevisionAlreadyInTheCacheDownloadsNothingAndTheVerdictIsTheLaunchs()
    {
        Built(4);
        _answers.Enqueue(Launch(ok: true));

        Assert.Equal(SlotBrowser.Ok, (await Check().Check(4)).State);
        Assert.Empty(Installs);
        Assert.Single(_runs);
    }

    [Fact]
    public async Task AFailedLaunchMarksTheSlotFailedWithItsLastLinesRunAsTheSeatThroughTheSlotsLibrary()
    {
        var bin = Built(4);
        Fails();

        var check = Check();
        var result = await check.Check(4);

        Assert.Equal(SlotBrowser.Failed, result.State);
        Assert.Contains(Died, result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Looks like", result.Error, StringComparison.Ordinal);
        Assert.True(check.Failed(4));
        Assert.Single(_log.Errors);

        // Launched, the revision brought (nothing to download), launched again: the verdict is the launch's.
        Assert.Equal(3, _runs.Count);
        Assert.Single(Installs);
        var run = _runs[^1];
        Assert.Equal("dotnet", run.File);
        Assert.Equal("seat", run.RunAs);
        Assert.Equal("1", run.Env["SEAT_ONLY"]);
        Assert.Equal(bin, run.Env["PLAYWRIGHT_DRIVER_SEARCH_PATH"]);
        Assert.Contains(Path.Combine(bin, "Microsoft.Playwright.dll"), run.Args);
        Assert.Contains(Path.Combine(bin, "App.E2E.runtimeconfig.json"), run.Args);
        Assert.Equal(["screenshot", "--browser", "chromium"], run.Args.SkipWhile(a => a != "screenshot").Take(3));
    }

    // A host's stop signals the whole unit: the launch dies of it (exit 143) as the stop arrives.
    [Fact]
    public async Task ALaunchTheHostsStopKillsIsCancelledAndFailsNoSlot()
    {
        Built(4);
        using var stop = new CancellationTokenSource();
        var check = new BrowserCheck(n => [Slot(n)], _ => Task.FromResult<IDictionary<string, string>>(new Dictionary<string, string>()), () => "seat", _log)
        {
            LendNode = (_, _) => Task.CompletedTask,
            Run = (file, args, dir, env, runAs, timeout, ct) =>
            {
                _runs.Add((file, args, dir, env, runAs, timeout, ct));
                stop.Cancel();
                return Task.FromResult(new ShellResult(143, "", false));
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.Check(4, stop.Token));

        Assert.Single(_runs);
        Assert.False(check.Failed(4));
        Assert.Empty(_log.Errors);
        Assert.Empty(_log.Warnings);
    }

    [Theory]
    [InlineData("passed")]
    [InlineData("failed")]
    [InlineData("dotnet did not start")]
    [InlineData("cancelled")]
    public async Task TheCaptureIsAPngUnderTempOnEveryOsAndIsGoneOnceTheCheckEnds(string end)
    {
        Built(3);
        switch (end)
        {
            case "passed": _answers.Enqueue(Launch(ok: true)); break;
            case "failed": Fails(); break;
            case "dotnet did not start": _throws = new System.ComponentModel.Win32Exception("no dotnet"); break;
            default: _throws = new OperationCanceledException(); break;
        }

        try
        {
            await Check().Check(3);
        }
        catch (OperationCanceledException) when (end == "cancelled")
        {
        }

        var capture = Launches.First()[^1];
        Assert.Equal(".png", Path.GetExtension(capture));
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(capture));
        Assert.False(File.Exists(capture));
    }

    [Fact]
    public async Task EverySlotFailedIsOneMachineLineInTheStatusAndTheLogOnce()
    {
        foreach (var n in new[] { 1, 2, 3 })
        {
            Built(n);
            Fails();
        }
        var check = Check();
        foreach (var n in new[] { 1, 2, 3 }) await check.Check(n);

        check.ReportMachine();
        check.ReportMachine();

        Assert.StartsWith("browser check fails on every slot (1–3): ", check.MachineFailure, StringComparison.Ordinal);
        Assert.Contains(Died, check.MachineFailure, StringComparison.Ordinal);
        Assert.Single(_log.Errors, e => e.Contains("every slot", StringComparison.Ordinal));
        Assert.True(check.Failed(1) && check.Failed(2) && check.Failed(3));

        var status = new HarnessStatus { Repository = "acme/app", Machine = "box", Running = [], Browsers = check.Slots, BrowsersFailing = check.MachineFailure };
        var read = JsonSerializer.Deserialize<HarnessStatus>(JsonSerializer.Serialize(status, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
        Assert.Equal(check.MachineFailure, read.BrowsersFailing);

        _answers.Enqueue(Launch(ok: true));
        await check.Check(2);
        check.ReportMachine();

        Assert.Null(check.MachineFailure);
        Assert.Single(_log.Infos, i => i.Contains("no longer fails on every slot", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASlotWithNoLibraryBuiltKeepsTheMachineLineAway()
    {
        Built(1);
        Fails();
        Directory.CreateDirectory(Slot(2));
        var check = Check();

        await check.Check(1);
        await check.Check(2);
        check.ReportMachine();

        Assert.Null(check.MachineFailure);
        Assert.DoesNotContain(_log.Errors, e => e.Contains("every slot", StringComparison.Ordinal));
        Assert.True(check.Failed(1));
    }

    [Fact]
    public async Task ASlotWithNoLibraryBuiltIsUncheckedAndHoldsNothing()
    {
        Directory.CreateDirectory(Path.Combine(Slot(2), "node_modules", "x", "bin"));
        File.WriteAllText(Path.Combine(Slot(2), "node_modules", "x", "bin", "Microsoft.Playwright.dll"), "");

        var check = Check();

        Assert.Equal(SlotBrowser.Unchecked, (await check.Check(2)).State);
        Assert.True(await check.Usable(2));
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task AFailedSlotIsLoggedOnceAndAPassingCheckGivesItBack()
    {
        Built(4);
        Fails();
        Fails();
        _answers.Enqueue(Launch(ok: true));
        var check = Check();

        await check.Check(4);
        Assert.False(await check.Usable(4));
        Assert.Single(_log.Errors);
        Assert.Contains(Died, _log.Errors[0], StringComparison.Ordinal);

        Assert.True(await check.Usable(4));
        Assert.False(check.Failed(4));
        Assert.Single(_log.Errors);
        // An ok slot is not launched again.
        Assert.True(await check.Usable(4));
        Assert.Equal(5, Launches.Count());
        Assert.Equal(2, Installs.Count());
    }

    static WorkItem Dev(int story)
    {
        return new WorkItem(WorkKind.Dev, story, null, "rest", "rest", Worker: "dev");
    }

    [Fact]
    public async Task ARoundWithOnlyAFailedSlotFreeIsHeldAndItsStoryIsNotClaimed()
    {
        var dev = Dev(7);
        var plan = new Plan([dev], [new Chore(ChoreKind.AddLabel, 7, Labels.Claimed, "dev: Starting")], []);

        var (placed, held) = await HarnessLoop.Place([dev], ([4], new Dictionary<int, string>()), _ => Task.FromResult(false));

        Assert.Empty(placed);
        Assert.Equal([4], Assert.Single(held).Slots);
        Assert.Empty(HarnessLoop.ChoresToDo(plan, placed));
    }

    [Fact]
    public async Task ARoundGoesToAFreeSlotWhoseBrowserLaunchesAndOtherWorkStillTakesAFailedOne()
    {
        var gate = new WorkItem(WorkKind.Gate, 9, 90, "gate", "gate", Worker: "gate");
        var asked = new List<int>();

        var (placed, held) = await HarnessLoop.Place([Dev(7), gate], ([4, 5], new Dictionary<int, string>()), s =>
        {
            asked.Add(s);
            return Task.FromResult(s != 4);
        });

        Assert.Equal([Dev(7), gate], placed);
        Assert.Empty(held);
        Assert.Equal([4, 5], asked);
    }

    [Fact]
    public async Task AFailedSlotAHandFixedTakesTheNextRoundWithNoRestart()
    {
        Built(4);
        Fails();
        Fails();
        _answers.Enqueue(Launch(ok: true));
        var check = Check();
        await check.Check(4);

        var first = await HarnessLoop.Place([Dev(7)], ([4], new Dictionary<int, string>()), s => check.Usable(s));
        Assert.Empty(first.Placed);

        var second = await HarnessLoop.Place([Dev(7)], ([4], new Dictionary<int, string>()), s => check.Usable(s));
        Assert.Equal([Dev(7)], second.Placed);
        Assert.Equal(5, Launches.Count());
        Assert.Equal(2, Installs.Count());
    }

    [Fact]
    public async Task ALibraryUnderARuntimeFolderIsFoundAndOneWithNoSuiteBesideItIsPassedOver()
    {
        var rid = Built(4, "Rid.E2E", under: "linux-x64");
        var bare = Built(4, "Bare.E2E", runtime: false);
        File.SetLastWriteTimeUtc(Path.Combine(rid, "Microsoft.Playwright.dll"), DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(Path.Combine(bare, "Microsoft.Playwright.dll"), DateTime.UtcNow);
        _answers.Enqueue(Launch(ok: true));

        Assert.Equal(SlotBrowser.Ok, (await Check().Check(4)).State);
        Assert.Contains(Path.Combine(rid, "Rid.E2E.deps.json"), Assert.Single(_runs).Args);
    }

    [Fact]
    public async Task ACheckThatCouldNotLaunchSaysWhyOnceAndHoldsNothing()
    {
        Built(4);
        var check = new BrowserCheck(n => [Slot(n)], _ => throw new InvalidOperationException("no seat"), () => "seat", _log);

        var result = await check.Check(4);
        await check.Check(4);

        Assert.Equal(SlotBrowser.Unchecked, result.State);
        Assert.Equal("slot-4: unchecked — the seat's environment: no seat", result.ToString());
        Assert.Single(_log.Warnings);
        Assert.True(await check.Usable(4));
    }

    [Fact]
    public async Task InDebugAPassLaunchesNothingAndHoldsByTheLastCheck()
    {
        Built(4);
        Fails();
        var check = Check();
        await check.Check(4);

        var (placed, held) = await HarnessLoop.Place([Dev(7)], ([4], new Dictionary<int, string>()), HarnessLoop.Usable(check, launch: false, CancellationToken.None));

        Assert.Empty(placed);
        Assert.Single(held);
        Assert.Equal(2, Launches.Count());
        Assert.Single(Installs);
    }

    [Fact]
    public async Task ALivePassRechecksWithTheHostsStop()
    {
        Built(4);
        Fails();
        _answers.Enqueue(Launch(ok: true));
        var check = Check();
        await check.Check(4);
        using var stop = new CancellationTokenSource();

        var (placed, _) = await HarnessLoop.Place([Dev(7)], ([4], new Dictionary<int, string>()), HarnessLoop.Usable(check, launch: true, stop.Token));

        Assert.Equal([Dev(7)], placed);
        Assert.Equal(stop.Token, _runs[^1].Ct);
    }

    [Fact]
    public async Task AFailedSlotWhoseLibraryIsGoneStaysFailed()
    {
        var bin = Built(4);
        Fails();
        var check = Check();
        await check.Check(4);
        Directory.Delete(bin, true);

        Assert.False(await check.Usable(4));
        Assert.True(check.Failed(4));
        Assert.Contains(Died, check.Slots.Single().Error, StringComparison.Ordinal);
        Assert.Empty(_log.Infos);
    }

    [Fact]
    public async Task ADotnetThatDoesNotStartProvesNothingAndAFailedSlotStaysFailed()
    {
        Built(4);
        Built(5);
        var check = new BrowserCheck(n => [Slot(n)], _ => Task.FromResult<IDictionary<string, string>>(new Dictionary<string, string>()), () => "seat", _log)
        {
            Run = (_, _, _, _, _, _, _) => _answers.TryDequeue(out var r) ? Task.FromResult(r) : throw new System.ComponentModel.Win32Exception("No such file or directory"),
        };
        _answers.Enqueue(Launch(ok: false));
        _answers.Enqueue(new ShellResult(0, "", false));
        _answers.Enqueue(Launch(ok: false));
        await check.Check(4);

        var fresh = await check.Check(5);

        Assert.Equal(SlotBrowser.Unchecked, fresh.State);
        Assert.Contains("dotnet did not start", fresh.Error, StringComparison.Ordinal);
        Assert.True(await check.Usable(5));
        Assert.False(await check.Usable(4));
        Assert.Contains(Died, check.Slots.Single(s => s.Slot == 4).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSeatsEnvironmentIsBuiltOnce()
    {
        Built(4);
        Built(5);
        _answers.Enqueue(Launch(ok: false));
        _answers.Enqueue(Launch(ok: false));
        _answers.Enqueue(Launch(ok: true));
        var built = 0;
        var check = new BrowserCheck(n => [Slot(n)], _ =>
        {
            built++;
            return Task.FromResult<IDictionary<string, string>>(new Dictionary<string, string>());
        }, () => "seat", _log)
        {
            Run = (_, _, _, _, _, _, _) => Task.FromResult(_answers.TryDequeue(out var r) ? r : Launch(ok: true)),
        };

        await check.Check(4);
        await check.Check(5);
        await check.Usable(4);

        Assert.Equal(1, built);
    }

    [Fact]
    public async Task AForcedRoundRechecksItsFailedSlotsAndNamesThemWhenTheyStillFail()
    {
        Built(4);
        Fails();
        Fails();
        _answers.Enqueue(Launch(ok: true));
        var check = Check();
        await check.Check(4);
        var free = ((IReadOnlyList<int>)[4], (IReadOnlyDictionary<int, string>)new Dictionary<int, string>());

        Assert.Equal($"no free slot whose browser launches (slot-4: failed — exit 1: Navigating to about:blank | {Died})", await HarnessLoop.HeldBy(check, Dev(7), free, CancellationToken.None));
        Assert.Null(await HarnessLoop.HeldBy(check, new WorkItem(WorkKind.Gate, 9, 90, "gate", "gate"), free, CancellationToken.None));
        Assert.Null(await HarnessLoop.HeldBy(check, Dev(7), free, CancellationToken.None));
        Assert.Equal(5, Launches.Count());
        Assert.Equal(2, Installs.Count());
    }

    [Fact]
    public void AStartNeverTakesASlotItsCheckRefuses()
    {
        var workspace = new Workspace(Path.Combine(_root, "ws"), "https://example.com/acme/app.git", null, 2, "Gru", "gru@example.com");

        Assert.Equal(2, workspace.Take(usable: s => s != 1));
        Assert.Null(workspace.Take(usable: s => s != 1));
        Assert.Equal(1, workspace.Take());
    }

    [Fact]
    public void TheStatusCarriesEachSlotsCheck()
    {
        var status = new HarnessStatus
        {
            Repository = "acme/app",
            Machine = "box",
            Running = [],
            Browsers = [new SlotBrowser { Slot = 3, State = SlotBrowser.Ok }, new SlotBrowser { Slot = 4, State = SlotBrowser.Failed, Error = Died }],
        };

        var json = JsonSerializer.Serialize(status, JsonSerializerOptions.Web);
        var read = JsonSerializer.Deserialize<HarnessStatus>(json, JsonSerializerOptions.Web)!;

        Assert.Contains("\"browsers\":[{\"slot\":3,\"state\":\"ok\"", json, StringComparison.Ordinal);
        Assert.Equal(["slot-3: ok", $"slot-4: failed — {Died}"], read.Browsers.Select(b => b.ToString()));
    }

    sealed class Lines : ILogger
    {
        public List<string> Errors { get; } = [];
        public List<string> Warnings { get; } = [];
        public List<string> Infos { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Add(formatter(state, exception));
            else if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
            else if (logLevel == LogLevel.Information) Infos.Add(formatter(state, exception));
        }
    }
}
