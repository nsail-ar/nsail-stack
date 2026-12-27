// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSail.Harness.Api;
using NSail.Messaging;
using NSail.Messaging.Runtime;
using NSail.Messaging.WebApi;

namespace NSail.Harness.Tests;

// The settings a hand sets at the machine: judged as Ops' are, and between the two the later act holds.
public sealed partial class OpsSettingsTests
{
    const string LaterHolds = "a later change at the machine holds";
    const string Refusing = """{ "Harness": { "Ops": { "TakeSettings": false } } }""";

    static readonly DateTimeOffset Ten = DateTimeOffset.Parse("2026-12-27T10:00:00Z");

    string Local => Path.Combine(_root, "appsettings.Local.json");
    string Hands => Path.Combine(_root, "work", OpsSettings.HandsFileName);

    static DateTimeOffset At(int minute)
    {
        return Ten.AddMinutes(minute);
    }

    static string? Why(OpsRig rig, string path)
    {
        return rig.Reports[^1].Settings!.Refused.SingleOrDefault(r => r.Path == path)?.Why;
    }

    [Fact]
    public async Task AHandsSettingIsInForceAtOnceAndTheLogSaysBothValuesAndWhoAsked()
    {
        await using var rig = new OpsRig(_root);

        var taken = await rig.Hand("Builds", "2", "leo");
        Assert.Equal(("Builds", 2), (taken.Path, taken.Value.GetInt32()));
        Assert.Equal((2, 2), (rig.Options.Builds, rig.Leases.Limit));
        await rig.Hand("Builds", "1");
        await rig.Hand("Builds", "1");
        // A worker's default is what stands once its own is cleared.
        await rig.Hand("Workers.analyze.Minutes", "90");
        Assert.Equal(JsonValueKind.Number, (await rig.Hand("Workers.analyze.Minutes", "null")).Value.ValueKind);
        Assert.Null(rig.Options.Workers["analyze"].Minutes);

        Assert.Equal(["setting Builds: 3 → 2 (leo)", "setting Builds: 2 → 1 (a hand)", "setting Builds: 1 → 1 (a hand)"], rig.Logged("setting Builds"));
    }

    [Theory]
    [InlineData("""{ "path": "Builds", "value": 2, "by": "leo" }""", "control-secret", HttpStatusCode.OK, "{\"path\":\"Builds\",\"value\":2}")]
    [InlineData("""{ "path": "Conditions.night.Schedule", "value": null }""", "control-secret", HttpStatusCode.OK, "\"value\":null")]
    [InlineData("""{ "path": "Workers.verify-pr.When.Use", "value": ["night"] }""", "control-secret", HttpStatusCode.OK, "\"value\":[\"night\"]")]
    [InlineData("""{ "path": "Conditions.night.Schedule" }""", "control-secret", HttpStatusCode.UnprocessableEntity, "it needs a value")]
    [InlineData("""{ "path": "Bash", "value": "/tmp/x" }""", "control-secret", HttpStatusCode.UnprocessableEntity, "the machine's own: ")]
    [InlineData("""{ "path": "Builds", "value": 2 }""", "lease-secret", HttpStatusCode.Unauthorized, "")]
    public async Task TheRouteTakesTheJsonValueAsSentAndAnswersTheValueOrTheReason(string body, string token, HttpStatusCode status, string says)
    {
        await using var rig = new OpsRig(_root, o => o.Control = new ControlOptions { Token = "control-secret", LeaseToken = "lease-secret" });
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(rig.Options);
        builder.Services.AddMessaging();
        builder.Services.AddMessagingJson();
        builder.Services.AddErrorHandler();
        builder.Services.AddHarnessEndpoints();
        builder.Services.AddScoped<IHandler<SetSetting, SettingInForce>>(_ => rig.Handler);
        await using var app = builder.Build();
        app.MapHarnessApi();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add(ControlGate.Header, token);

        var answer = await client.PostAsync("/api/harness/settings", new StringContent(body, Encoding.UTF8, "application/json"));

        var text = (await answer.Content.ReadAsStringAsync()).Replace("\\u0027", "'");
        Assert.True(status == answer.StatusCode, $"{answer.StatusCode}: {text}");
        Assert.Contains(says, text);
    }

    [Theory]
    [InlineData("Bash", "\"/tmp/x\"")]
    [InlineData("Workers.analyze.Seat", "\"ana\"")]
    [InlineData("Ops.TakeSettings", "true")]
    [InlineData("Nothing", "1")]
    [InlineData("Workers.nobody.Enabled", "false")]
    [InlineData("Builds", "0")]
    [InlineData("Builds", "1.5")]
    [InlineData("Builds", "null")]
    [InlineData("Workers.verify-pr.When.Use", """["cpu-free","dawn"]""")]
    [InlineData("Workers.verify-pr.When.Schedule", """{ "start": "each day" }""")]
    [InlineData("Workers.verify-pr.Rehearse", """{ "start": "0 2 * * *" }""")]
    public async Task AHandIsRefusedWithTheReasonAReportGivesOpsAndNothingChanges(string path, string value)
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick($$"""{ "{{path}}": {{value}} }""");
        await rig.Tick("{}");
        var why = Why(rig, path);
        await rig.Hand("Agents", "6");
        var (before, kept) = (JsonSerializer.Serialize(rig.Options), File.ReadAllText(Hands));

        Assert.Equal(why, await rig.Refused(path, value));

        Assert.Equal((before, kept), (JsonSerializer.Serialize(rig.Options), File.ReadAllText(Hands)));
    }

    [Fact]
    public async Task NoValueIsRefusedWhereANullClears()
    {
        await using var rig = new OpsRig(_root);

        Assert.Equal("it needs a value", await rig.Refused("Conditions.night.Schedule", null));
        Assert.NotNull(rig.Options.Conditions["night"].Schedule);

        Assert.Equal(JsonValueKind.Null, (await rig.Hand("Conditions.night.Schedule", "null")).Value.ValueKind);
        Assert.Null(rig.Options.Conditions["night"].Schedule);
    }

    // A release that is on needs its schedule: whoever set each, neither gives way to the other.
    [Fact]
    public async Task OneThatCannotStandBesideThoseInForceIsRefusedAndNoneIsDropped()
    {
        await using (var rig = new OpsRig(_root, NoSchedule))
        {
            Assert.Contains("When.Schedule", await rig.Refused("Workers.release-shop.Enabled", "true"));
            await rig.Tick("""{ "Workers.release-shop.When.Schedule": { "start": "0 3 * * *" } }""");
            await rig.Hand("Workers.release-shop.Enabled", "true");
            Assert.Contains("When.Schedule", await rig.Refused("Workers.release-shop.When.Schedule", "null"));

            // Ops lets go of the schedule, then clears it: the hand's worker still stands on it.
            foreach (var reply in new[] { "{}", """{ "Workers.release-shop.When.Schedule": null }""", "{}" })
            {
                await rig.Tick(reply);
                Assert.Equal((true, "0 3 * * *"), (rig.Options.Workers["release-shop"].Enabled, rig.Options.Workers["release-shop"].When.Schedule?.Start));
            }
            Assert.NotNull(Why(rig, "Workers.release-shop.When.Schedule"));
            await rig.Tick("""{ "Workers.release-shop.When.Schedule": { "start": "0 4 * * *" }, "Agents": 7 }""");
            Assert.Equal((true, "0 4 * * *", 7), (rig.Options.Workers["release-shop"].Enabled, rig.Options.Workers["release-shop"].When.Schedule!.Start, rig.Options.Agents));
        }

        // With nothing of Ops' to stand on it waits, and is back with it.
        File.WriteAllText(Local, Refusing);
        await using var again = new OpsRig(_root, NoSchedule);
        Assert.False(again.Options.Workers["release-shop"].Enabled);
        Assert.Single(again.Logged("setting Workers.release-shop.Enabled from a hand is not applied"));
        File.WriteAllText(Local, "{}");
        await again.Tick();
        Assert.True(again.Options.Workers["release-shop"].Enabled);
    }

    static void NoSchedule(HarnessOptions options)
    {
        (options.Workers["release-shop"].Enabled, options.Workers["release-shop"].When.Schedule) = (false, null);
    }

    [Fact]
    public async Task ByTheirTimesTheLaterOfAHandAndOpsHolds()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(0)));
        await rig.Hand("Builds", "4", at: At(2));

        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(0)));
        Assert.Equal(4, rig.Options.Builds);
        // A value never sent before, set earlier or at the same moment.
        await rig.Tick("""{ "Builds": 1 }""", at: ("Builds", At(1)));
        await rig.Tick("""{ "Builds": 1 }""", at: ("Builds", At(2)));
        Assert.Equal(4, rig.Options.Builds);

        await rig.Tick("""{ "Builds": 1 }""", at: ("Builds", At(10)));
        Assert.Equal(1, rig.Options.Builds);
        await rig.Tick();
        Assert.True(rig.Reported("Builds").FromOps);
    }

    [Fact]
    public async Task TheSameValueSetAgainInOpsLaterGoesOverTheHands()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(0)));
        await rig.Hand("Builds", "4", at: At(2));
        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(0)));

        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(10)));

        Assert.Equal(2, rig.Options.Builds);
    }

    [Fact]
    public async Task WithNoTimesOnlyAValueOpsWasNotSendingGoesOverTheHands()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""");
        await rig.Hand("Builds", "4");
        await rig.Tick("""{ "Builds": 2 }""");
        await rig.Tick("""{ "Builds": 2, "Agents": 6 }""");
        Assert.Equal((4, 6), (rig.Options.Builds, rig.Options.Agents));

        await rig.Tick("""{ "Builds": 1 }""");
        Assert.Equal(1, rig.Options.Builds);
    }

    [Fact]
    public async Task AReplyThatLeavesItOutLeavesTheHandsUnlessItWasReturnedLater()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""", at: ("Builds", At(0)));
        await rig.Hand("Builds", "4", at: At(2));

        await rig.Tick("{}");
        await rig.Tick("{}", at: ("Builds", At(1)));
        Assert.Equal(4, rig.Options.Builds);

        await rig.Tick("{}", at: ("Builds", At(3)));
        Assert.Equal(3, rig.Options.Builds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALaterValueOfOpsThatIsRefusedLeavesTheHandsAndSaysWhy(bool timed)
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""");
        await rig.Hand("Builds", "4", at: At(2));
        (string, DateTimeOffset)[] at = timed ? [("Builds", At(5))] : [];

        await rig.Tick("""{ "Builds": 0 }""", at: at);
        await rig.Tick("""{ "Builds": 0, "Agents": 6 }""", at: at);
        await rig.Tick();

        Assert.Equal(4, rig.Options.Builds);
        Assert.Contains("between 1 and 1000", Why(rig, "Builds"));
    }

    [Fact]
    public async Task TheNextReportCarriesTheHandsValueAndNamesOpsOlderOneAmongTheRefused()
    {
        await using var rig = new OpsRig(_root);
        await rig.Tick("""{ "Builds": 2 }""");
        await rig.Hand("Builds", "4", "leo");

        for (var tick = 0; tick < 2; tick++)
        {
            await rig.Tick("""{ "Builds": 2 }""");
            Assert.Equal((4, false), (rig.Reported("Builds").Value.GetInt32(), rig.Reported("Builds").FromOps));
            Assert.Equal(LaterHolds, Why(rig, "Builds"));
        }

        await rig.Tick("{}");
        await rig.Tick();
        Assert.Null(Why(rig, "Builds"));
    }

    [Fact]
    public async Task TurningOpsSettingsOffReturnsOnlyOpsOwnAndTheReportNamesNone()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 2, "Agents": 7 }""");
            await rig.Hand("Builds", "4");
            File.WriteAllText(Local, Refusing);
            await rig.Tick();
            Assert.Equal((4, 5), (rig.Options.Builds, rig.Options.Agents));

            await rig.Hand("LogDays", "30");
            await rig.Tick("""{ "LogDays": 20, "Builds": 1 }""");
            Assert.Equal((4, 30), (rig.Options.Builds, rig.Options.LogDays));
            var report = rig.Reports[^1].Settings!;
            Assert.True(report.Refuses);
            Assert.Empty(report.All());
            Assert.Empty(report.Refused);
            Assert.Contains("\"Agents\":7", File.ReadAllText(Kept));
        }

        await using var again = new OpsRig(_root);
        Assert.Equal((4, 5, 30), (again.Options.Builds, again.Options.Agents, again.Options.LogDays));
        File.WriteAllText(Local, "{}");
        await again.Tick("""{ "Builds": 2, "Agents": 7 }""");
        Assert.Equal((4, 7, 30), (again.Options.Builds, again.Options.Agents, again.Options.LogDays));
    }

    [Fact]
    public async Task WithNoOpsAHandsSettingIsTakenAndKeptAndOpsFileIsLeftAlone()
    {
        const string kept = """{ "Agents": 7 }""";
        Keep(kept);
        await using (var rig = new OpsRig(_root, o => o.Ops.Url = null))
        {
            await rig.Hand("Builds", "4");
            Assert.Equal((4, 5), (rig.Options.Builds, rig.Options.Agents));
        }

        await using var again = new OpsRig(_root, o => o.Ops.Url = null);
        Assert.Equal((4, 5), (again.Options.Builds, again.Options.Agents));
        Assert.Equal(kept, File.ReadAllText(Kept));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARestartHoldsTheHandsAndTheReplyThatRepeatsOpsOlderValueDoesNotUndoIt(bool timed)
    {
        (string, DateTimeOffset)[] at = timed ? [("Builds", At(0))] : [];
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 2, "Agents": 7 }""", at: at);
            await rig.Hand("Builds", "4", "leo", At(2));
        }

        await using var again = new OpsRig(_root);
        Assert.Equal((4, 7), (again.Options.Builds, again.Options.Agents));
        Assert.Single(again.Logged("setting Builds: 3 → 4 (leo)"));
        await again.Tick("""{ "Builds": 2, "Agents": 7 }""", at: at);
        Assert.Equal(4, again.Options.Builds);
        await again.Tick("""{ "Builds": 1, "Agents": 7 }""");
        Assert.Equal(1, again.Options.Builds);
    }

    [Fact]
    public async Task AStartJudgesTheHandsFileAgain()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Hands)!);
        File.WriteAllText(Hands, """{ "Set": { "Bash": { "Value": "/tmp/x", "At": "2026-12-27T10:00:00Z", "By": "x" }, "Builds": { "Value": 0, "At": "2026-12-27T10:00:00Z", "By": "x" }, "Agents": { "Value": 6, "At": "2026-12-27T10:00:00Z", "By": null }, "LogDays": null } }""");

        await using var rig = new OpsRig(_root);

        Assert.Equal((3, 6), (rig.Options.Builds, rig.Options.Agents));
        Assert.NotEqual("/tmp/x", rig.Options.Bash);
        Assert.Single(rig.Logged("setting Bash from x is not applied: the machine's own"));
    }

    // Set to what the file says, the file goes on deciding, and Ops' older value stays out.
    [Fact]
    public async Task AHandThatSetsTheFilesValueLeavesTheFileDeciding()
    {
        await using (var rig = new OpsRig(_root))
        {
            await rig.Tick("""{ "Builds": 2 }""");
            await rig.Hand("Builds", "3");
            await rig.Tick("""{ "Builds": 2 }""");
            Assert.Equal(3, rig.Options.Builds);
        }

        await using var again = new OpsRig(_root, local: """{ "Harness": { "Builds": 6 } }""");
        await again.Tick("""{ "Builds": 2 }""");
        Assert.Equal(6, again.Options.Builds);
    }

    [Fact]
    public async Task AFileOfTheVersionBeforeIsReadAsOpsValues()
    {
        Keep("""{ "Builds": 1, "Workers.analyze.Minutes": 90 }""");

        await using var rig = new OpsRig(_root);
        await rig.Tick();

        Assert.Equal((1, true), (rig.Options.Builds, rig.Reported("Builds").FromOps));
        await rig.Hand("Builds", "4");
        await rig.Tick("""{ "Builds": 1, "Workers.analyze.Minutes": 90 }""");
        Assert.Equal((4, 90), (rig.Options.Builds, rig.Options.Workers["analyze"].Minutes));
    }
}
