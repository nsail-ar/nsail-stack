// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSail.Harness.Api;

namespace NSail.Harness.Tests;

// The settings Ops sends in the reply to a report: judged one by one, kept in a file of the Harness's
// own, over the machine's until Ops lets one go or the machine refuses them.
[Collection(nameof(JobLimitTests))]
public sealed partial class OpsSettingsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ops-settings").FullName;

    string Kept => Path.Combine(_root, "work", OpsSettings.FileName);

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    void Keep(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Kept)!);
        File.WriteAllText(Kept, json);
    }

    [Fact]
    public async Task TheChangesAReplyCarriesAreKeptAndARestartReadsThemOverTheLocal()
    {
        var local = $$"""{ "Harness": { "Builds": 4, "WorkRoot": {{JsonSerializer.Serialize(Path.Combine(_root, "work"))}} } }""";
        await using (var rig = new OpsRig(_root, local: local))
        {
            Assert.Equal(4, rig.Options.Builds);
            await rig.Tick("""{ "Builds": 1, "Workers.analyze.Minutes": 90 }""");
            Assert.Equal(1, rig.Options.Builds);
        }
        Assert.True(File.Exists(Kept));

        // The host's own registrations over the same files, with no report ever sent.
        await using var host = new ServiceCollection().AddLogging().AddHarness(OpsRig.Files(_root)).BuildServiceProvider();
        var options = host.GetRequiredService<HarnessOptions>();

        Assert.Equal(1, options.Builds);
        Assert.Equal(90, options.Workers["analyze"].Minutes);
        Assert.Equal(5, options.Agents);
    }

    [Fact]
    public async Task AChangeLeftOutReturnsToTheMachinesValueAndAnEmptySetReturnsThemAll()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 1, "Agents": 7, "Workers.verify-pr.Enabled": false, "Pressure.CpuSome": 95 }""");
        Assert.Equal((1, 7, false, 95d), (rig.Options.Builds, rig.Options.Agents, rig.Options.Workers["verify-pr"].Enabled, rig.Options.Pressure.CpuSome));

        await rig.Tick("""{ "Agents": 7, "Workers.verify-pr.Enabled": false }""");
        Assert.Equal((3, 7, false, 80d), (rig.Options.Builds, rig.Options.Agents, rig.Options.Workers["verify-pr"].Enabled, rig.Options.Pressure.CpuSome));

        await rig.Tick("{}");
        Assert.Equal((3, 5, true, 80d), (rig.Options.Builds, rig.Options.Agents, rig.Options.Workers["verify-pr"].Enabled, rig.Options.Pressure.CpuSome));
        Assert.Equal("{}", File.ReadAllText(Kept));
    }

    [Theory]
    [InlineData("""{ "answers": [] }""", HttpStatusCode.OK)]
    [InlineData("""{ "settings": null }""", HttpStatusCode.OK)]
    [InlineData("""{ "settings": ["Builds"] }""", HttpStatusCode.OK)]
    [InlineData("", HttpStatusCode.OK)]
    [InlineData("null", HttpStatusCode.OK)]
    [InlineData("<html>", HttpStatusCode.OK)]
    [InlineData("""{ "settings": {} }""", HttpStatusCode.InternalServerError)]
    public async Task AReplyThatSaysNothingOfSettingsChangesNothing(string reply, HttpStatusCode answer)
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 1 }""");

        (rig.Reply, rig.Answers) = (reply, answer);
        await rig.Tick();

        Assert.Equal(1, rig.Options.Builds);
        Assert.Contains("Builds", File.ReadAllText(Kept));
    }

    [Fact]
    public async Task AHarnessWithNoOpsReadsNoKeptSettings()
    {
        Keep("""{ "Builds": 1 }""");

        await using var rig = new OpsRig(_root, o => o.Ops.Url = null);

        Assert.Equal(3, rig.Options.Builds);
    }

    const string Other = "https://ops.other.example";

    [Fact]
    public async Task WhatAnotherOpsSetIsDroppedAtTheStartWithOneLineThatNamesBoth()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 1, "Workers.verify-pr.Enabled": false }""");
        }
        Assert.Contains("\"$ops\":\"https://ops.example.com\"", File.ReadAllText(Kept));

        await using (var moved = new OpsRig(_root, o => o.Ops.Url = Other + "/"))
        {
            Assert.Equal((3, true), (moved.Options.Builds, moved.Options.Workers["verify-pr"].Enabled));
            var said = Assert.Single(moved.Logged("they are dropped"));
            Assert.Contains("2 setting(s) the Ops at https://ops.example.com set", said, StringComparison.Ordinal);
            Assert.Contains($"reports to {Other}:", said, StringComparison.Ordinal);
            Assert.Equal("{}", File.ReadAllText(Kept));
            await moved.Tick();
            Assert.False(moved.Reported("Builds").FromOps);
        }

        // What the first Ops set does not come back with it.
        await using var back = new OpsRig(_root);
        Assert.Equal(3, back.Options.Builds);
        Assert.Empty(back.Logged("they are dropped"));
    }

    [Theory]
    [InlineData("HTTPS://OPS.Example.com/")]
    [InlineData(" https://ops.example.com ")]
    public async Task TheSameOpsSpelledAnotherWayKeepsWhatItSet(string url)
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 1 }""");
        }

        await using var again = new OpsRig(_root, o => o.Ops.Url = url);

        Assert.Equal(1, again.Options.Builds);
        Assert.Empty(again.Logged("they are dropped"));
    }

    [Fact]
    public async Task AFileThatNamesNoOpsIsTheOneConfiguredAndNamesItFromThatStart()
    {
        Keep("""{ "Builds": 1 }""");

        await using (var rig = new OpsRig(_root))
        {
            Assert.Equal(1, rig.Options.Builds);
            Assert.Empty(rig.Logged("they are dropped"));
        }
        Assert.Contains("\"$ops\":\"https://ops.example.com\"", File.ReadAllText(Kept));

        await using var moved = new OpsRig(_root, o => o.Ops.Url = Other);
        Assert.Equal(3, moved.Options.Builds);
    }

    [Fact]
    public async Task APauseAnotherOpsMadeIsLiftedAtTheStartWithOneLineAndItsLastActForgotten()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick(act: new HarnessAct("a1", HarnessAct.Pause, "a freeze"));
        }
        await using (var again = new OpsRig(_root))
        {
            Assert.Equal(("a freeze", HarnessStatus.PausedByOps), (again.Loop.Paused, again.Loop.PausedBy));
        }

        await using var moved = new OpsRig(_root, o => o.Ops.Url = Other);

        Assert.Null(moved.Loop.Paused);
        var said = Assert.Single(moved.Logged("is lifted"));
        Assert.Contains("the Ops at https://ops.example.com", said, StringComparison.Ordinal);
        Assert.Contains($"reports to {Other}", said, StringComparison.Ordinal);
        // An act of the new Ops under an id the old one used is its own.
        await moved.Tick(act: new HarnessAct("a1", HarnessAct.Pause, "its own"));
        Assert.Equal("its own", moved.Loop.Paused);
    }

    [Fact]
    public async Task AHandsPauseStaysUnderAnotherOps()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick(act: new HarnessAct("a1", HarnessAct.Resume));
            rig.Loop.Pause("a hand");
        }

        await using var moved = new OpsRig(_root, o => o.Ops.Url = Other);

        Assert.Equal(("a hand", HarnessStatus.PausedByMachine), (moved.Loop.Paused, moved.Loop.PausedBy));
        Assert.Empty(moved.Logged("is lifted"));
    }

    [Fact]
    public async Task APauseOfOpsKeptWithNoAddressIsTheConfiguredOpsAndStays()
    {
        var state = Path.Combine(_root, "state");
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "state.json"), """{ "Paused": "a freeze", "PausedSince": "2026-12-01T00:00:00+00:00", "OpsAct": "a1", "PausedByOps": true, "Settled": {} }""");

        await using (var rig = new OpsRig(_root))
        {
            Assert.Equal(("a freeze", HarnessStatus.PausedByOps), (rig.Loop.Paused, rig.Loop.PausedBy));
            Assert.Empty(rig.Logged("is lifted"));
        }

        await using var moved = new OpsRig(_root, o => o.Ops.Url = Other);
        Assert.Null(moved.Loop.Paused);
    }

    [Fact]
    public async Task OneOfTheMachinesOwnIsRefusedAndTheOneBesideItApplies()
    {
        await using var rig = new OpsRig(_root);
        var bash = rig.Options.Bash;

        await rig.Tick("""{ "Builds": 1, "Bash": "/tmp/x" }""");
        await rig.Tick();

        Assert.Equal((1, bash), (rig.Options.Builds, rig.Options.Bash));
        var refused = Assert.Single(rig.Reports[^1].Settings!.Refused);
        Assert.Equal("Bash", refused.Path);
        Assert.Contains("the machine's own", refused.Why);
        Assert.DoesNotContain("Bash", File.ReadAllText(Kept));
    }

    [Theory]
    [InlineData("Workers.nobody.Enabled", "false", "no such setting")]
    [InlineData("Conditions.nobody.Cpu", "null", "no such setting")]
    [InlineData("Conditions.night.Use", """["cpu-free"]""", "no such setting")]
    [InlineData("Nothing", "1", "no such setting")]
    [InlineData("builds", "1", "no such setting")]
    [InlineData("Workers.analyze.Seat", "\"ana\"", "the machine's own")]
    [InlineData("Conditions.night.Reachable", "[]", "the machine's own")]
    [InlineData("Builds", "0", "between 1 and 1000")]
    [InlineData("Builds", "1001", "between 1 and 1000")]
    [InlineData("Builds", "99999999999", "between 1 and 1000")]
    [InlineData("Builds", "1.5", "whole number")]
    [InlineData("Builds", "\"1\"", "whole number")]
    [InlineData("Builds", "null", "needs a value")]
    [InlineData("IdlePollSeconds", "0", "between 1 and 31536000")]
    [InlineData("Agents", "-1", "between 0 and 1000")]
    [InlineData("TakeNew", "\"no\"", "true or false")]
    [InlineData("Pressure.CpuSome", "101", "between 0 and 100")]
    [InlineData("Workers.verify-pr.When.Use", """["cpu-free","dawn"]""", "defines no condition dawn")]
    [InlineData("Workers.verify-pr.When.Use", """["night","night"]""", "none blank or repeated")]
    [InlineData("Workers.verify-pr.When.Use", "\"night\"", "list")]
    [InlineData("Workers.verify-pr.When.Schedule", """{ "start": "each day" }""", "not a cron expression")]
    [InlineData("Workers.verify-pr.When.Schedule", """{ "start": "0 2 * * *", "timeZone": "Mars/Base" }""", "not a time zone")]
    [InlineData("Workers.verify-pr.When.Schedule", """{ "start": "0 2 * * *", "command": "x" }""", "Start, End, TimeZone")]
    [InlineData("Workers.verify-pr.When.Cpu", """{ "minutes": 5 }""", "neither Above nor Below")]
    [InlineData("Workers.verify-pr.When.Cpu", """{ "below": 50, "minutes": 0 }""", "Minutes: it is between 1 and 525600")]
    [InlineData("Workers.verify-pr.When.Usage", """{ "above": 200 }""", "Above: it is between 0 and 100")]
    // The machine's own validation: a Release cuts by its schedule, and a gate rehearses nothing.
    [InlineData("Workers.verify-pr.Rehearse", """{ "start": "0 2 * * *" }""", "Rehearse is a Release's")]
    public async Task AChangeIsJudgedAloneAndTheReportNamesTheOneRefused(string path, string value, string why)
    {
        await using var rig = new OpsRig(_root);
        var before = JsonSerializer.Serialize(rig.Options);

        await rig.Tick($$"""{ "{{path}}": {{value}}, "LogDays": 30 }""");
        await rig.Tick();

        Assert.Equal(30, rig.Options.LogDays);
        rig.Options.LogDays = 14;
        Assert.Equal(before, JsonSerializer.Serialize(rig.Options));
        var refused = Assert.Single(rig.Reports[^1].Settings!.Refused);
        Assert.Equal(path, refused.Path);
        Assert.Contains(why, refused.Why);
    }

    // Off, a release may lack its schedule; turned on, it needs one, which the same reply may bring.
    [Fact]
    public async Task AWorkerTurnedOnIsHeldToWhatAnEnabledOneNeeds()
    {
        await using var rig = new OpsRig(_root, o => o.Workers["release-shop"].When.Schedule = null);

        await rig.Tick("""{ "Workers.release-shop.Enabled": true, "Agents": 6 }""");
        Assert.Equal((false, 6), (rig.Options.Workers["release-shop"].Enabled, rig.Options.Agents));
        await rig.Tick();
        Assert.Contains("When.Schedule", Assert.Single(rig.Reports[^1].Settings!.Refused).Why);

        await rig.Tick("""{ "Workers.release-shop.Enabled": true, "Workers.release-shop.When.Schedule": { "start": "0 3 * * *" } }""");
        Assert.True(rig.Options.Workers["release-shop"].Enabled);
        Assert.Equal("0 3 * * *", rig.Options.Workers["release-shop"].When.Schedule!.Start);
    }

    [Fact]
    public async Task ARefusedValueLeavesTheOneOpsSetBeforeInForceAcrossARestartToo()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 2 }""");
            await rig.Tick("""{ "Builds": 0 }""");
            Assert.Equal(2, rig.Options.Builds);
        }

        await using var again = new OpsRig(_root);
        Assert.Equal(2, again.Options.Builds);
    }

    [Fact]
    public async Task AListReplacesTheMachinesWholeAndAnEmptyOneLeavesNone()
    {
        await using var rig = new OpsRig(_root, o => o.Workers["verify-pr"].When.Use = ["cpu-free", "night"]);

        await rig.Tick("""{ "Workers.verify-pr.When.Use": ["night"] }""");
        Assert.Equal(["night"], rig.Options.Workers["verify-pr"].When.Use);

        await rig.Tick("""{ "Workers.verify-pr.When.Use": [] }""");
        Assert.Empty(rig.Options.Workers["verify-pr"].When.Use);

        await rig.Tick("{}");
        Assert.Equal(["cpu-free", "night"], rig.Options.Workers["verify-pr"].When.Use);
    }

    [Fact]
    public async Task ASchedulingConditionIsSetWholeAndNullClearsIt()
    {
        await using var rig = new OpsRig(_root);

        await rig.Tick("""{ "Conditions.night.Schedule": { "start": "0 21 * * *", "end": "0 7 * * *", "timeZone": "America/Montevideo" }, "Conditions.cpu-free.Cpu": { "below": 40, "minutes": 10 }, "Workers.release-shop.When.Schedule": { "start": "0 4 * * *" } }""");
        var night = rig.Options.Conditions["night"];
        Assert.Equal(("0 21 * * *", "0 7 * * *", "America/Montevideo"), (night.Schedule!.Start, night.Schedule.End, night.Schedule.TimeZone));
        Assert.Equal(["localhost:5432"], night.Reachable);
        Assert.Equal((40d, 10), (rig.Options.Conditions["cpu-free"].Cpu!.Below!.Value, rig.Options.Conditions["cpu-free"].Cpu!.Minutes));

        await rig.Tick("""{ "Conditions.night.Schedule": null }""");
        Assert.Null(rig.Options.Conditions["night"].Schedule);
        Assert.Equal(60, rig.Options.Conditions["cpu-free"].Cpu!.Below);
    }

    [Fact]
    public async Task TheMachinesRefusalReturnsEverySettingByTheNextReportAndHoldsAtAStart()
    {
        const string off = """{ "Harness": { "Ops": { "TakeSettings": false } } }""";
        var local = Path.Combine(_root, "appsettings.Local.json");
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 1, "Workers.verify-pr.Enabled": false }""");
            File.WriteAllText(local, off);

            await rig.Tick();

            Assert.Equal((3, true), (rig.Options.Builds, rig.Options.Workers["verify-pr"].Enabled));
            Assert.True(rig.Reports[^1].Settings!.Refuses);
            Assert.Empty(rig.Reports[^1].Settings!.All());
            // Neither a new set nor an act is taken while it refuses, and what was kept stays kept.
            await rig.Tick("""{ "Builds": 2 }""", new HarnessAct("a1", HarnessAct.Pause));
            Assert.Equal((3, (string?)null), (rig.Options.Builds, rig.Loop.Paused));
            Assert.Contains("\"Builds\":1", File.ReadAllText(Kept));
        }

        await using (var refusing = new OpsRig(_root))
        {
            Assert.Equal((3, true), (refusing.Options.Builds, refusing.Options.Workers["verify-pr"].Enabled));

            // A file half written says nothing; the switch back on takes the kept ones again.
            File.WriteAllText(local, "{ \"Harness\": ");
            await refusing.Tick();
            Assert.Equal(3, refusing.Options.Builds);
            File.WriteAllText(local, "{}");
            await refusing.Tick();
            Assert.Equal((1, false), (refusing.Options.Builds, refusing.Options.Workers["verify-pr"].Enabled));
        }
    }

    [Fact]
    public async Task AChangeAndItsReturnAreLoggedOnceWithBothValues()
    {
        await using var rig = new OpsRig(_root);

        for (var tick = 0; tick < 3; tick++) await rig.Tick("""{ "Builds": 1, "Bash": "/tmp/x" }""");
        Assert.Equal(["setting Builds: 3 → 1 (Ops')"], rig.Logged("setting Builds"));
        Assert.Single(rig.Logged("setting Bash"));

        for (var tick = 0; tick < 2; tick++) await rig.Tick("{}");
        Assert.Equal(["setting Builds: 3 → 1 (Ops')", "setting Builds: 1 → 3 (the machine's)"], rig.Logged("setting Builds"));
    }

    [Fact]
    public async Task AStartScreensWhatTheFileHoldsAndAppliesTheRest()
    {
        Keep("""{ "Builds": 1, "Bash": "/tmp/x", "Workers.gone.Enabled": false, "Dropped": 3, "Agents": -1 }""");

        await using var rig = new OpsRig(_root);
        rig.Options.Validate();

        Assert.Equal((1, 5), (rig.Options.Builds, rig.Options.Agents));
        Assert.NotEqual("/tmp/x", rig.Options.Bash);
        string[] refused = ["Agents", "Bash", "Dropped", "Workers.gone.Enabled"];
        Assert.All(refused, path => Assert.Single(rig.Logged($"setting {path} from Ops is not applied")));
        await rig.Tick();
        Assert.Equal(refused, rig.Reports[^1].Settings!.Refused.Select(r => r.Path));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task AFileThatCannotBeReadStartsOnTheMachinesValues(string kept)
    {
        Keep(kept);

        await using var rig = new OpsRig(_root);

        Assert.Equal(3, rig.Options.Builds);
    }

    [Fact]
    public async Task AFileThatCannotBeWrittenKeepsTheSettingsForThisRun()
    {
        await using var rig = new OpsRig(_root);
        // A folder where the file goes: no user writes over it.
        Directory.CreateDirectory(Path.Combine(Kept, "x"));

        await rig.Tick("""{ "Builds": 1 }""");

        Assert.Equal(1, rig.Options.Builds);
        Assert.Single(rig.Log.Written, l => l.Level == LogLevel.Warning && l.Text.Contains(OpsSettings.FileName, StringComparison.Ordinal));
    }
}
