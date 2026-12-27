// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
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

    HarnessLoop Steered(HarnessOptions o, OpsSettings settings, IHostApplicationLifetime? lifetime = null)
    {
        return new HarnessLoop(null!, null!, null!, null!, new JobHistory(Path.Combine(_root, "history")), null!, null!, null!, null!,
            Options.Create(o), lifetime!, new HarnessMetrics(), new WatchState(null),
            new HarnessState(_root), NullLogger<HarnessLoop>.Instance, settings);
    }

    static Dictionary<string, JsonElement> Said(bool takeNew)
    {
        return new() { ["TakeNew"] = JsonSerializer.SerializeToElement(takeNew) };
    }

    [Fact]
    public void Ops_take_new_holds_over_a_hand_s_earlier_flip_and_a_hand_s_later_flip_holds_until_Ops_says_another()
    {
        var o = new HarnessOptions();
        var settings = new OpsSettings(o, Path.Combine(_root, "ops"));
        var loop = Steered(o, settings);
        loop.TakeNew = false;

        settings.Take(Said(true));
        loop.Refit();
        Assert.True(loop.TakeNew);

        loop.TakeNew = false;
        settings.Take(Said(true));
        loop.Refit();
        Assert.False(loop.TakeNew);

        settings.Take(Said(false));
        loop.Refit();
        loop.TakeNew = true;
        var o2 = new HarnessOptions();
        var restarted = Steered(o2, new OpsSettings(o2, Path.Combine(_root, "ops")));
        Assert.False(o2.TakeNew);
        Assert.True(restarted.TakeNew);
    }

    [Fact]
    public void An_act_of_Ops_applies_once_a_hand_s_act_after_it_holds_and_a_restart_applies_none()
    {
        var o = new HarnessOptions();
        var loop = Steered(o, new OpsSettings(o, null));
        loop.Pause("by hand");
        Assert.Equal("machine", loop.PausedBy);

        loop.Act(new OpsAct("a1", OpsAct.Resume));
        Assert.Null(loop.Paused);
        loop.Act(new OpsAct("a2", OpsAct.Pause, "the fleet is upgrading"));
        Assert.Equal("the fleet is upgrading", loop.Paused);
        Assert.Equal("ops", loop.PausedBy);

        var restarted = Steered(o, new OpsSettings(o, null));
        Assert.Equal("the fleet is upgrading", restarted.Paused);
        Assert.Equal("ops", restarted.PausedBy);
        restarted.Resume();
        restarted.Act(new OpsAct("a2", OpsAct.Pause, "the fleet is upgrading"));
        Assert.Null(restarted.Paused);
        Assert.Null(Loop().Paused);
    }

    [Fact]
    public void Ops_resume_lifts_what_a_hand_s_lifts_and_a_pending_restart_keeps_draining()
    {
        var o = new HarnessOptions();
        var loop = Steered(o, new OpsSettings(o, null), new Lifetime());
        loop.Pause("by hand");
        loop.Restart("a deploy");
        loop.Act(new OpsAct("r1", OpsAct.Resume));
        Environment.ExitCode = 0;
        Assert.StartsWith("restart:", loop.Paused);
        Assert.Equal("machine", loop.PausedBy);
    }

    [Fact]
    public void With_no_Ops_a_pause_and_a_resume_are_the_machine_s_alone()
    {
        var loop = Loop();
        loop.Pause("by hand");
        Assert.Equal("machine", loop.PausedBy);
        loop.Resume();
        Assert.Null(loop.Paused);
        Assert.Null(loop.PausedBy);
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
}
