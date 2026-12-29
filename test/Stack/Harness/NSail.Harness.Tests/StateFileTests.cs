// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// What a restart keeps (the pause, take-new, the quota wall) and what a torn state file costs (nothing).
// In JobLimitTests' collection: a restart sets the process's Environment.ExitCode, which both classes set and read.
[Collection(nameof(JobLimitTests))]
public sealed class StateFileTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("harness-state").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    HarnessLoop Loop(bool takeNew = true)
    {
        return new HarnessLoop(null!, null!, null!, null!, new JobHistory(Path.Combine(_root, "history")), null!, null!, null!, null!,
            Options.Create(new HarnessOptions { TakeNew = takeNew }), null!, new HarnessMetrics(), new WatchState(null),
            new HarnessState(_root), NullLogger<HarnessLoop>.Instance);
    }

    [Fact]
    public void A_restart_keeps_the_pause_take_new_off_and_the_quota_wall()
    {
        var first = Loop();
        first.Pause("by hand");
        first.TakeNew = false;
        var written = new HarnessState(_root);
        written.Set(written.Paused, written.PausedSince, DateTimeOffset.UtcNow.AddHours(2), written.TakeNew);

        var second = Loop();
        Assert.Equal("by hand", second.Paused);
        Assert.False(second.TakeNew);
        Assert.NotNull(second.AgentsOffUntil);

        second.Resume();
        second.TakeNew = true;
        var third = Loop();
        Assert.Null(third.Paused);
        Assert.True(third.TakeNew);
        Assert.Null(third.AgentsOffUntil);
    }

    [Fact]
    public void A_deploy_restart_pause_is_not_kept()
    {
        var first = new HarnessLoop(null!, null!, null!, null!, new JobHistory(Path.Combine(_root, "history")), null!, null!, null!, null!,
            Options.Create(new HarnessOptions()), new Lifetime(), new HarnessMetrics(), new WatchState(null),
            new HarnessState(_root), NullLogger<HarnessLoop>.Instance);
        first.Restart("a deploy");
        Assert.NotNull(first.Paused);
        Assert.Null(Loop().Paused);
        Environment.ExitCode = 0;
    }

    [Fact]
    public void A_hand_pause_survives_a_deploy_restart()
    {
        var first = new HarnessLoop(null!, null!, null!, null!, new JobHistory(Path.Combine(_root, "history")), null!, null!, null!, null!,
            Options.Create(new HarnessOptions()), new Lifetime(), new HarnessMetrics(), new WatchState(null),
            new HarnessState(_root), NullLogger<HarnessLoop>.Instance);
        first.Pause("by hand");
        first.Restart("a deploy");
        Environment.ExitCode = 0;
        Assert.Equal("by hand", Loop().Paused);
    }

    sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;

        public void StopApplication()
        {
        }
    }

    [Fact]
    public void A_wall_already_past_is_dropped()
    {
        new HarnessState(_root).Set(null, null, DateTimeOffset.UtcNow.AddMinutes(-1), null);
        Assert.Null(new HarnessState(_root).QuotaUntil);
    }

    [Fact]
    public void A_clean_start_has_nothing_set()
    {
        var loop = Loop();
        Assert.Null(loop.Paused);
        Assert.True(loop.TakeNew);
        Assert.Null(loop.AgentsOffUntil);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Hours\": [")]
    public void A_zero_length_or_torn_file_is_moved_aside_and_the_state_starts_empty(string content)
    {
        foreach (var name in new[] { "jobs.json", "stats.json", "watch.json", "state.json", "ops.json" })
        {
            File.WriteAllText(Path.Combine(_root, name), content);
        }

        Assert.Empty(new JobHistory(_root).Jobs());
        Assert.Empty(new OpsLedger(_root, new JobHistory(_root)).Owed());
        _ = new JobStats(_root);
        Assert.Null(new WatchState(_root).ReadUntil("any"));
        Assert.Null(new HarnessState(_root).Paused);

        foreach (var name in new[] { "jobs.json", "stats.json", "watch.json", "state.json", "ops.json" })
        {
            Assert.False(File.Exists(Path.Combine(_root, name)));
            Assert.Single(Directory.GetFiles(_root, name + ".bad-*"));
        }
    }

    [Fact]
    public void A_write_leaves_no_temp_file_behind()
    {
        var watch = new WatchState(_root);
        watch.Read("w", DateTimeOffset.UtcNow);
        new HarnessState(_root).Set("x", null, null, null);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Assert.NotNull(new WatchState(_root).ReadUntil("w"));
    }

    [FactWithDevFull]
    public void A_write_the_disk_refuses_leaves_the_original_whole_and_no_temp_file_behind()
    {
        var history = new JobHistory(_root);
        var first = new JobRecord("1", "dev #1", 1, DateTimeOffset.UtcNow, null, null, "1.log");
        history.Record(first);
        File.CreateSymbolicLink(Path.Combine(_root, "jobs.json.tmp"), "/dev/full");

        var e = Assert.Throws<IOException>(() => history.Record(first with { Id = "2" }));

        Assert.Contains("No space left on device", e.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Assert.Equal(["1", "2"], history.Jobs().Select(j => j.Id));
        Assert.Equal(["1"], new JobHistory(_root).Jobs().Select(j => j.Id));
    }

    [Fact]
    public void A_restart_keeps_what_a_worker_settled_and_a_later_pause_does_not_drop_it()
    {
        var at = DateTimeOffset.Parse("2026-11-16T10:00:00Z");
        new HarnessState(_root).Settle(new Dictionary<string, DateTimeOffset> { ["analyze#7"] = at });
        new HarnessState(_root).Set("by hand", null, null, null);

        Assert.Equal(at, new HarnessState(_root).Settled["analyze#7"]);
    }

    // The machine and its Ops over the same state: another one on the root is a restart.
    OpsRig Rig(Action<HarnessOptions>? machine = null)
    {
        return new OpsRig(_root, machine);
    }

    static HarnessAct Pause(string id, string? why = "a freeze")
    {
        return new HarnessAct(id, HarnessAct.Pause, why);
    }

    [Fact]
    public async Task OpsTakeNewGoesOverAnEarlierFlipAndALaterOneHoldsUntilOpsSendsAnother()
    {
        await using (var rig = Rig())
        {
            rig.Loop.TakeNew = false;
            await rig.Tick("""{ "TakeNew": true }""");
            Assert.True(rig.Loop.TakeNew);

            rig.Loop.TakeNew = false;
            await rig.Tick("""{ "TakeNew": true }""");
            await rig.Tick("""{ "TakeNew": true, "Builds": 2 }""");
            Assert.False(rig.Loop.TakeNew);
            await rig.Tick();
            Assert.Equal((false, false), (rig.Reported("TakeNew").Value.GetBoolean(), rig.Reported("TakeNew").FromOps));
        }

        await using (var again = Rig())
        {
            Assert.False(again.Loop.TakeNew);
            await again.Tick("""{ "TakeNew": true, "Builds": 2 }""");
            Assert.False(again.Loop.TakeNew);

            again.Loop.TakeNew = true;
            await again.Tick("""{ "TakeNew": false }""");
            Assert.False(again.Loop.TakeNew);
        }

        await using var last = Rig();
        Assert.False(last.Loop.TakeNew);
        await last.Tick("{}");
        Assert.True(last.Loop.TakeNew);
    }

    // Kept from Ops with no loop to take it: the start that meets it takes it once.
    [Fact]
    public async Task AStartTakesAKeptTakeNewOnceAndAFlipAfterItOutlivesTheNext()
    {
        await using (var rig = Rig())
        {
            rig.Loop.TakeNew = false;
            Assert.True(rig.Ops.Take(OpsRig.Changes("""{ "TakeNew": true }""")));
        }
        await using (var second = Rig())
        {
            Assert.True(second.Loop.TakeNew);
            second.Loop.TakeNew = false;
        }

        await using var third = Rig();
        Assert.False(third.Loop.TakeNew);
    }

    [Fact]
    public async Task AFlipOutlivesTheMachinesRefusalOfOpsSettings()
    {
        await using var rig = Rig();
        await rig.Tick("""{ "TakeNew": false }""");
        rig.Loop.TakeNew = true;
        File.WriteAllText(Path.Combine(_root, "appsettings.Local.json"), """{ "Harness": { "Ops": { "TakeSettings": false } } }""");
        await rig.Tick();
        Assert.True(rig.Loop.TakeNew);

        File.WriteAllText(Path.Combine(_root, "appsettings.Local.json"), "{}");
        await rig.Tick();

        Assert.True(rig.Loop.TakeNew);
    }

    // Flipped to what the machine's own file says, the flip is all that sets it apart from Ops' value.
    [Fact]
    public async Task AFlipMadeWhileTheMachineRefusesOutlivesARestart()
    {
        var local = Path.Combine(_root, "appsettings.Local.json");
        await using (var rig = Rig())
        {
            await rig.Tick("""{ "TakeNew": false }""");
            File.WriteAllText(local, """{ "Harness": { "Ops": { "TakeSettings": false } } }""");
            await rig.Tick();
            rig.Loop.TakeNew = true;
        }

        await using var again = Rig();
        Assert.True(again.Loop.TakeNew);
        File.WriteAllText(local, "{}");
        await again.Tick();
        Assert.True(again.Loop.TakeNew);
    }

    [Fact]
    public async Task AnActOfOpsIsTakenOnceOverTheMachinesEarlierOneAndALaterOneThereHolds()
    {
        await using (var rig = Rig())
        {
            rig.Loop.Pause("by hand");
            Assert.Equal(HarnessStatus.PausedByMachine, rig.Loop.PausedBy);
            await rig.Tick(act: Pause("a1"));
            Assert.Equal(("a freeze", HarnessStatus.PausedByOps), (rig.Loop.Paused, rig.Loop.PausedBy));
            Assert.Equal(HarnessStatus.PausedByOps, (await rig.Tick()).Status.PausedBy);

            rig.Loop.Resume();
            await rig.Tick(act: Pause("a1"));
            Assert.Equal(((string?)null, (string?)null), (rig.Loop.Paused, rig.Loop.PausedBy));

            await rig.Tick(act: Pause("a2", new string('x', 500)));
            Assert.Equal(PauseHarness.MaxWhy, rig.Loop.Paused!.Length);
        }

        await using (var again = Rig())
        {
            Assert.Equal(HarnessStatus.PausedByOps, again.Loop.PausedBy);
            again.Loop.Resume();
        }

        // A restart re-applies none, and neither does the reply that still carries it.
        await using var last = Rig();
        await last.Tick(act: Pause("a2"));
        Assert.Null(last.Loop.Paused);

        last.Loop.Pause("by hand again");
        await last.Tick(act: new HarnessAct("a3", HarnessAct.Resume));
        Assert.Null(last.Loop.Paused);
        last.Loop.Pause("and once more");
        await last.Tick(act: new HarnessAct("a3", HarnessAct.Resume));
        Assert.Equal(("and once more", HarnessStatus.PausedByMachine), (last.Loop.Paused, last.Loop.PausedBy));
    }

    [Fact]
    public async Task AResumeOfOpsLeavesAPendingRestartDraining()
    {
        var exit = Environment.ExitCode;
        try
        {
            await using var rig = Rig();
            rig.Loop.Restart("a deploy");
            await rig.Tick(act: Pause("a1"));
            Assert.Equal(HarnessStatus.PausedByOps, rig.Loop.PausedBy);

            await rig.Tick(act: new HarnessAct("a2", HarnessAct.Resume));

            Assert.StartsWith("restart: a deploy", rig.Loop.Paused);
            Assert.Equal(HarnessStatus.PausedByMachine, rig.Loop.PausedBy);
        }
        finally
        {
            Environment.ExitCode = exit;
        }
    }

    [Theory]
    [InlineData("a1", "stop")]
    [InlineData(" ", HarnessAct.Pause)]
    public async Task AnActThatIsNeitherIsDroppedWithOneWarning(string id, string kind)
    {
        await using var rig = Rig();

        for (var tick = 0; tick < 3; tick++) await rig.Tick(act: new HarnessAct(id, kind));

        Assert.Null(rig.Loop.Paused);
        Assert.Single(rig.Logged("is no pause and no resume"));
    }

    [Fact]
    public async Task WithNoOpsOnlyTheMachinePausesResumesAndFlips()
    {
        await using (var rig = Rig(o => o.Ops.Url = null))
        {
            rig.Loop.Pause("by hand");
            rig.Loop.TakeNew = false;
        }

        await using var again = Rig(o => o.Ops.Url = null);
        Assert.Equal(("by hand", HarnessStatus.PausedByMachine, false), (again.Loop.Paused, again.Loop.PausedBy, again.Loop.TakeNew));
        again.Loop.Resume();
        again.Loop.TakeNew = true;
        Assert.Equal(((string?)null, true), (again.Loop.Paused, again.Loop.TakeNew));
    }

    static readonly DateTimeOffset Ten = DateTimeOffset.Parse("2026-12-27T10:00:00Z");

    // take-new and the settings route are one switch, whichever is first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSettingsRouteAndTakeNewAreOneSwitchAndTheLaterHolds(bool routeLast)
    {
        await using (var rig = Rig())
        {
            async Task Flip(bool route, bool take, int minute)
            {
                rig.Now = Ten.AddMinutes(minute);
                if (route) Assert.Equal(take, (await rig.Hand("TakeNew", take ? "true" : "false", "leo")).Value.GetBoolean());
                else await rig.Handler.Handle(new TakeNewStories { Take = take });
            }
            await rig.Tick("""{ "TakeNew": true }""", at: ("TakeNew", Ten));
            await Flip(!routeLast, true, 1);
            await Flip(routeLast, false, 2);
            Assert.False(rig.Loop.TakeNew);
            Assert.Single(rig.Logged($"setting TakeNew: true → false ({(routeLast ? "leo" : "a hand")})"));

            await rig.Tick();
            await rig.Tick("""{ "TakeNew": true, "Builds": 2 }""", at: ("TakeNew", Ten));
            Assert.False(rig.Reports[^1].Status.TakeNew);
            Assert.Equal((false, false), (rig.Reported("TakeNew").Value.GetBoolean(), rig.Reported("TakeNew").FromOps));
            Assert.Contains("later change at the machine", Assert.Single(rig.Reports[^1].Settings!.Refused).Why);
        }

        await using (var again = Rig())
        {
            Assert.False(again.Loop.TakeNew);
            await again.Tick("""{ "TakeNew": true }""");
            await again.Tick("""{ "TakeNew": "no" }""", at: ("TakeNew", Ten.AddMinutes(9)));
            Assert.False(again.Loop.TakeNew);

            // The same value again, set later.
            await again.Tick("""{ "TakeNew": true }""", at: ("TakeNew", Ten.AddMinutes(10)));
            Assert.True(again.Loop.TakeNew);
        }
    }

    // The hand asks what the file says already: Ops' earlier word, first heard after it, does not go over it.
    [Fact]
    public async Task AHandsTakeNewEqualToTheFilesHoldsAgainstAnOlderOneOfOpsAndYieldsToALaterReturn()
    {
        await using (var rig = Rig())
        {
            await rig.Hand("TakeNew", "true", at: Ten.AddMinutes(2));
        }

        await using var again = Rig();
        await again.Tick("""{ "TakeNew": false }""", at: ("TakeNew", Ten));
        Assert.True(again.Loop.TakeNew);

        await again.Hand("TakeNew", "false", at: Ten.AddMinutes(3));
        await again.Tick("{}");
        Assert.False(again.Loop.TakeNew);
        await again.Tick("{}", at: ("TakeNew", Ten.AddMinutes(4)));
        Assert.True(again.Loop.TakeNew);
    }

    [Fact]
    public async Task ATakeNewThatIsNoAnswerIsRefusedAndTheSwitchStays()
    {
        await using var rig = Rig();

        Assert.Equal("it is true or false", await rig.Refused("TakeNew", "\"no\""));
        Assert.Equal("it needs a value", await rig.Refused("TakeNew", null));

        Assert.True(rig.Loop.TakeNew);
    }
}
