// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Api;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// The report and its reply are the wire Ops and the Harness share: each field goes through the wire's
// serializer and back as sent, under the names Ops reads.
public sealed class HarnessReportContractTests
{
    static T RoundTrip<T>(T value)
    {
        return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
    }

    static HarnessReport Report(IReadOnlyList<RulingAsk>? rulings = null, IReadOnlyList<AnswerOutcome>? answered = null)
    {
        return new HarnessReport
        {
            Machine = "box",
            Status = new HarnessStatus { Repository = "nsail-ar/nsail", Machine = "box", Running = [] },
            Rulings = rulings,
            Answered = answered,
        };
    }

    [Fact]
    public void AReportCarriesItsRulingsThroughTheWire()
    {
        var ask = new RulingAsk(4997, "Ops hands the answers", 123, "**Ruling needed** — 1 or 2?");

        var read = RoundTrip(Report(rulings: [ask]));

        Assert.Equal([ask], read.Rulings);
        var json = JsonSerializer.Serialize(Report(rulings: [ask]), JsonSerializerOptions.Web);
        Assert.Contains("\"rulings\":[{\"story\":4997,\"title\":\"Ops hands the answers\",\"commentId\":123,\"body\":", json);
    }

    [Fact]
    public void AReportCarriesTheOutcomeOfEachAnswerThroughTheWire()
    {
        AnswerOutcome[] outcomes =
        [
            new("a1", AnswerOutcome.Posted),
            new("a2", AnswerOutcome.Stale),
            new("a3", AnswerOutcome.Failed, "403 Forbidden"),
        ];

        var read = RoundTrip(Report(answered: outcomes));

        Assert.Equal(outcomes, read.Answered);
        var json = JsonSerializer.Serialize(Report(answered: outcomes), JsonSerializerOptions.Web);
        Assert.Contains("{\"id\":\"a3\",\"result\":\"failed\",\"reason\":\"403 Forbidden\"}", json);
    }

    [Fact]
    public void AReplyCarriesItsAnswersThroughTheWire()
    {
        var answer = new RulingAnswer("a1", "nsail-ar/nsail", 4997, 123, "**Ruling (Ana):** option 2.", "Ana", "ops-1", "c2ln");

        var read = RoundTrip(new HarnessReply { Answers = [answer] });

        Assert.Equal([answer], read.Answers);
        var json = JsonSerializer.Serialize(new HarnessReply { Answers = [answer] }, JsonSerializerOptions.Web);
        Assert.Equal("{\"answers\":[{\"id\":\"a1\",\"repository\":\"nsail-ar/nsail\",\"story\":4997,\"commentId\":123,\"comment\":\"**Ruling (Ana):** option 2.\",\"by\":\"Ana\",\"signer\":\"ops-1\",\"signature\":\"c2ln\"}],\"settings\":null,\"act\":null}", json);
    }

    [Fact]
    public void AReplyCarriesSettingsAndAnActAndAReportItsSettingsThroughTheWire()
    {
        var reply = RoundTrip(JsonSerializer.Deserialize<HarnessReply>("""{ "settings": { "Builds": 1, "Workers.verify-pr.Enabled": false }, "act": { "id": "a7", "kind": "pause", "why": "upgrading" } }""", JsonSerializerOptions.Web)!);

        Assert.Equal(1, reply.Settings!["Builds"].GetInt32());
        Assert.False(reply.Settings["Workers.verify-pr.Enabled"].GetBoolean());
        Assert.Equal(new OpsAct("a7", OpsAct.Pause, "upgrading"), reply.Act);

        var settings = new HarnessSettings
        {
            Taken = true,
            Values = JsonSerializer.SerializeToElement(new { Builds = 1 }),
            FromOps = ["Builds"],
            Kinds = new Dictionary<string, SettingKind> { ["Builds"] = new("int", 1, 1000) },
            Refused = [new RefusedSetting("Bash", "the machine's own")],
        };
        var json = JsonSerializer.Serialize(settings, JsonSerializerOptions.Web);
        Assert.Equal("""{"taken":true,"values":{"Builds":1},"fromOps":["Builds"],"kinds":{"Builds":{"type":"int","floor":1,"ceiling":1000}},"refused":[{"path":"Bash","why":"the machine's own"}]}""", json);
    }

    [Fact]
    public void AReportWithoutRulingsOrAnswersReadsBothNull()
    {
        const string body = """
            {"machine":"box","version":"1.0","status":{"repository":"acme/app","machine":"box","running":[]},"jobs":[]}
            """;

        var report = JsonSerializer.Deserialize<HarnessReport>(body, JsonSerializerOptions.Web)!;

        Assert.Null(report.Rulings);
        Assert.Null(report.Answered);
    }

    [Fact]
    public void AReportCarriesALitAndonsTitleAndWaitThroughTheWire()
    {
        var andon = new Andon("Shop", 77, null, "a hand: #77 wears `ruling`", "Regression red on main (Shop)", Andon.Hand, "ruling", "Ready");
        var report = new HarnessReport
        {
            Machine = "box",
            Status = new HarnessStatus { Repository = "nsail-ar/nsail", Machine = "box", Running = [], Last = new Pass(DateTimeOffset.UnixEpoch, TimeSpan.Zero, new Plan([], [], []) { Andon = [andon] }, [], [], null) },
        };

        var read = RoundTrip(report);

        Assert.Equal([andon], read.Status.Last!.Plan!.Andon);
        var json = JsonSerializer.Serialize(report, JsonSerializerOptions.Web);
        Assert.Contains("\"title\":\"Regression red on main (Shop)\",\"wait\":\"hand\",\"hold\":\"ruling\",\"stage\":\"Ready\"", json);
    }

    // The andon as a reader built before its title and wait reads it.
    sealed record AndonBefore(string Product, int Story, DateTimeOffset? Since, string Waits);

    [Fact]
    public void AReaderBuiltBeforeTheTitleAndWaitStillReadsTheAndon()
    {
        var andon = new Andon("Shop", 77, null, "a builder for the fix of #77", "Regression red on main (Shop)", Andon.Builder, null, "Ready");

        var read = JsonSerializer.Deserialize<AndonBefore>(JsonSerializer.Serialize(andon, JsonSerializerOptions.Web), JsonSerializerOptions.Web);

        Assert.Equal(new AndonBefore("Shop", 77, null, "a builder for the fix of #77"), read);
    }

    [Fact]
    public void AnAndonWithoutItsTitleAndWaitReadsThemNull()
    {
        const string body = """
            {"product":"Shop","story":77,"since":null,"waits":"the fix of #77: its PR, then its merge"}
            """;

        var andon = JsonSerializer.Deserialize<Andon>(body, JsonSerializerOptions.Web)!;

        Assert.Equal(new Andon("Shop", 77, null, "the fix of #77: its PR, then its merge"), andon);
        Assert.Null(andon.AwaitsPr);
    }
}
