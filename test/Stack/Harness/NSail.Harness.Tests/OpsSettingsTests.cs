// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using Microsoft.Extensions.Logging;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// What a reply's settings do to the live options: each change judged alone, kept under WorkRoot and
// laid over the machine's files at a start, a setting no longer named back on the machine's value,
// and the machine's switch that refuses them all.
public sealed class OpsSettingsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ops-settings").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    static HarnessOptions Machine()
    {
        return new HarnessOptions
        {
            Agents = 5,
            Builds = 3,
            Conditions =
            {
                ["cpu-free"] = new WhenOptions { Cpu = new LoadCondition { Below = 50 } },
                ["night"] = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 22 * * *", End = "0 6 * * *" } },
            },
            Workers =
            {
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Command = "gate.sh", When = new WhenOptions { Use = ["cpu-free", "night"] } },
                ["verify-main"] = new WorkerOptions { Type = "Verify", Target = "main", Command = "main.sh", Enabled = false },
                ["broken"] = new WorkerOptions { Type = "Verify", Target = "neither", Enabled = false },
            },
        };
    }

    static Dictionary<string, JsonElement> Set(params (string Path, object? Value)[] changes)
    {
        return changes.ToDictionary(c => c.Path, c => JsonSerializer.SerializeToElement(c.Value));
    }

    sealed class Lines : ILogger
    {
        public List<string> All { get; } = [];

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
            All.Add(formatter(state, exception));
        }
    }

    [Fact]
    public void A_change_is_taken_kept_and_laid_over_the_machine_s_files_at_the_next_start()
    {
        var live = Machine();
        new OpsSettings(live, _root).Take(Set(("Builds", 1), ("Workers.verify-main.Enabled", true)));
        Assert.Equal(1, live.Builds);
        Assert.True(live.Workers["verify-main"].Enabled);
        Assert.True(File.Exists(Path.Combine(_root, OpsSettings.FileName)));

        var restarted = Machine();
        var settings = new OpsSettings(restarted, _root);
        Assert.Equal(1, restarted.Builds);
        Assert.True(restarted.Workers["verify-main"].Enabled);
        Assert.Equal(["Builds", "Workers.verify-main.Enabled"], settings.View().FromOps);
    }

    [Fact]
    public void A_setting_no_longer_named_returns_to_the_machine_s_value_and_an_empty_set_returns_them_all()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(("Builds", 1), ("Agents", 7)));
        settings.Take(Set(("Agents", 7)));
        Assert.Equal(3, live.Builds);
        Assert.Equal(7, live.Agents);

        settings.Take(Set());
        Assert.Equal(5, live.Agents);
        Assert.Empty(settings.View().FromOps);
        Assert.Equal(5, new OpsSettings(Machine(), _root).View().Values!.Value.GetProperty("Agents").GetInt32());
    }

    [Fact]
    public void A_reply_that_says_nothing_of_settings_changes_nothing()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(("Builds", 1)));
        settings.Take(null);
        Assert.Equal(1, live.Builds);
    }

    [Fact]
    public void Each_change_is_judged_alone_and_the_refused_ones_are_named_with_why()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(("Builds", 1), ("Bash", "/tmp/x"), ("Workers.ghost.Enabled", true), ("Workers.verify-pr.Command", "x"),
            ("Workers.broken.Enabled", true), ("Nothing", 1), ("Agents", "seven")));

        Assert.Equal(1, live.Builds);
        Assert.NotEqual("/tmp/x", live.Bash);
        Assert.False(live.Workers["broken"].Enabled);
        var refused = settings.View().Refused.ToDictionary(r => r.Path, r => r.Why);
        Assert.Equal(["Agents", "Bash", "Nothing", "Workers.broken.Enabled", "Workers.ghost.Enabled", "Workers.verify-pr.Command"], refused.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("machine's own", refused["Bash"]);
        Assert.Contains("machine's own", refused["Workers.verify-pr.Command"]);
        Assert.Contains("no worker ghost", refused["Workers.ghost.Enabled"]);
        Assert.Contains("Target", refused["Workers.broken.Enabled"]);
        Assert.Contains("no such setting", refused["Nothing"]);
        Assert.Contains("not a int", refused["Agents"]);
    }

    [Theory]
    [InlineData("IdlePollSeconds", 0, false)]
    [InlineData("IdlePollSeconds", 1, true)]
    [InlineData("IdlePollSeconds", 31_536_000, true)]
    [InlineData("IdlePollSeconds", 31_536_001, false)]
    [InlineData("Builds", 0, false)]
    [InlineData("Builds", 1000, true)]
    [InlineData("Builds", 1001, false)]
    [InlineData("Agents", 0, true)]
    [InlineData("Agents", -1, false)]
    [InlineData("LogDays", 365, true)]
    [InlineData("LogDays", 366, false)]
    [InlineData("DoubtHoldHours", 8760, true)]
    [InlineData("DoubtHoldHours", 8761, false)]
    [InlineData("OrphanGraceMinutes", 525_600, true)]
    [InlineData("OrphanGraceMinutes", 525_601, false)]
    [InlineData("Workers.verify-pr.Minutes", 0, false)]
    [InlineData("Workers.verify-pr.Minutes", 525_600, true)]
    [InlineData("Workers.verify-pr.Every", 0, false)]
    [InlineData("Workers.verify-pr.MaxStories", 0, false)]
    [InlineData("Workers.verify-pr.DailyCap", 0, false)]
    [InlineData("Workers.verify-pr.DailyCap", 1000, true)]
    [InlineData("Workers.verify-pr.Max", 1001, false)]
    [InlineData("Workers.verify-pr.Max", 0, true)]
    [InlineData("WipLimit", 1001, false)]
    public void A_number_outside_its_bounds_is_refused(string path, int value, bool taken)
    {
        var settings = new OpsSettings(Machine(), _root);
        settings.Take(Set((path, value)));
        Assert.Equal(taken, settings.View().FromOps.Contains(path));
        Assert.Equal(!taken, settings.View().Refused.Any(r => r.Path == path));
    }

    [Fact]
    public void A_negative_number_inside_a_value_is_refused()
    {
        var settings = new OpsSettings(Machine(), _root);
        settings.Take(Set(("Workers.verify-pr.When.Cpu", new { Below = 50, Minutes = -5 }), ("Pressure", new { MemoryFull = -1 })));
        Assert.Equal(["Pressure", "Workers.verify-pr.When.Cpu"], settings.View().Refused.Select(r => r.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_list_replaces_the_machine_s_whole()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(("Workers.verify-pr.When.Use", new[] { "night" })));
        Assert.Equal(["night"], live.Workers["verify-pr"].When.Use);

        settings.Take(Set(("Workers.verify-pr.When.Use", Array.Empty<string>())));
        Assert.Empty(live.Workers["verify-pr"].When.Use);

        settings.Take(Set(("Workers.verify-pr.When.Use", new[] { "weekend" })));
        Assert.Empty(live.Workers["verify-pr"].When.Use);
        Assert.Contains("no condition weekend", settings.View().Refused.Single().Why);
    }

    [Fact]
    public void A_schedule_and_a_named_condition_are_Ops_to_change_and_Reachable_is_not()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(
            ("Workers.verify-pr.When.Schedule", new { Start = "0 1 * * *", End = "0 5 * * *" }),
            ("Conditions.cpu-free.Cpu", new { Below = 30, Minutes = 10 }),
            ("Workers.verify-pr.When.Reachable", new[] { "db:5432" }),
            ("Conditions.night.Schedule", new { Start = "not a cron" })));
        Assert.Equal(30, live.Conditions["cpu-free"].Cpu!.Below);
        Assert.Equal(10, live.Conditions["cpu-free"].Cpu!.Minutes);
        Assert.Equal("0 1 * * *", live.Workers["verify-pr"].When.Schedule!.Start);
        Assert.Equal("0 22 * * *", live.Conditions["night"].Schedule!.Start);
        Assert.Empty(live.Workers["verify-pr"].When.Reachable);
        var refused = settings.View().Refused.ToDictionary(r => r.Path, r => r.Why);
        Assert.Contains("machine's own", refused["Workers.verify-pr.When.Reachable"]);
        Assert.Contains("Harness:Conditions:night", refused["Conditions.night.Schedule"]);
    }

    [Fact]
    public void The_view_names_every_setting_with_its_value_in_force_whose_it_is_and_its_bounds()
    {
        var live = Machine();
        var settings = new OpsSettings(live, _root);
        settings.Take(Set(("Builds", 1)));
        var view = settings.View();
        var values = view.Values!.Value;

        Assert.True(view.Taken);
        Assert.Equal(1, values.GetProperty("Builds").GetInt32());
        Assert.Equal(["Builds"], view.FromOps);
        var main = values.GetProperty("Workers").GetProperty("verify-main");
        Assert.False(main.GetProperty("Enabled").GetBoolean());
        Assert.Equal(WorkerTypes.All["Verify"].Minutes, main.GetProperty("Minutes").GetInt32());
        Assert.Equal(["cpu-free", "night"], values.GetProperty("Workers").GetProperty("verify-pr").GetProperty("When").GetProperty("Use").EnumerateArray().Select(e => e.GetString()));
        Assert.True(values.GetProperty("Conditions").GetProperty("night").TryGetProperty("Schedule", out _));
        Assert.Equal(new Api.SettingKind("int", 1, 1000), view.Kinds["Builds"]);
        Assert.Equal(new Api.SettingKind("int?", 1, 525_600), view.Kinds["Workers.*.Minutes"]);
        Assert.Equal(new Api.SettingKind("int", 1, 31_536_000), view.Kinds["IdlePollSeconds"]);
        Assert.False(values.TryGetProperty("Bash", out _));
    }

    [Fact]
    public void The_machine_s_switch_returns_every_setting_by_the_next_report_and_holds_at_every_start()
    {
        var takes = true;
        var live = Machine();
        var settings = new OpsSettings(live, _root, () => takes);
        settings.Take(Set(("Builds", 1)));

        takes = false;
        settings.Refresh();
        Assert.Equal(3, live.Builds);
        Assert.False(settings.View().Taken);
        Assert.Null(settings.View().Values);
        settings.Take(Set(("Builds", 2)));
        Assert.Equal(3, live.Builds);

        var restarted = Machine();
        Assert.False(new OpsSettings(restarted, _root, () => false).Taken);
        Assert.Equal(3, restarted.Builds);

        takes = true;
        settings.Refresh();
        Assert.Equal(1, live.Builds);
    }

    [Fact]
    public void A_move_is_logged_once_with_the_old_and_the_new_value()
    {
        var lines = new Lines();
        var live = Machine();
        var settings = new OpsSettings(live, _root, log: lines);
        settings.Take(Set(("Builds", 1), ("Bash", "/tmp/x")));
        settings.Take(Set(("Builds", 1), ("Bash", "/tmp/x")));
        settings.Take(Set());

        Assert.Equal(["setting Builds: 3 → 1 (Ops')", "setting Builds: 1 → 3 (the machine's)"], lines.All.Where(l => l.StartsWith("setting Builds", StringComparison.Ordinal)));
        Assert.Single(lines.All, l => l.Contains("Bash", StringComparison.Ordinal));
    }

    [Fact]
    public void A_kept_file_with_what_a_reply_would_refuse_starts_with_the_rest_and_names_it()
    {
        File.WriteAllText(Path.Combine(_root, OpsSettings.FileName), """
            { "Settings": { "Builds": 1, "Workers.gone.Enabled": true, "Dropped": 4, "Bash": "/tmp/x" } }
            """);
        var lines = new Lines();
        var live = Machine();
        var settings = new OpsSettings(live, _root, log: lines);
        _ = Worker.Compile(live);

        Assert.Equal(1, live.Builds);
        Assert.Equal(["Bash", "Dropped", "Workers.gone.Enabled"], settings.View().Refused.Select(r => r.Path).Order(StringComparer.Ordinal));
        Assert.Equal(3, lines.All.Count(l => l.Contains("refused", StringComparison.Ordinal)));
    }
}
