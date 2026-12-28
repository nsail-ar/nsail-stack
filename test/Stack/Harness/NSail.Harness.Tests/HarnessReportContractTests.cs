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
    public void AStatusCarriesItsStandingAndonsThroughTheWireAndOneWithoutThemReadsNone()
    {
        var since = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var status = new HarnessStatus { Repository = "nsail-ar/nsail", Machine = "box", Running = [], AndonStillSince = since, AndonsStill = [new StandingAndon("Shop", 7, since)] };

        var json = JsonSerializer.Serialize(status, JsonSerializerOptions.Web);

        Assert.Contains("\"andonsStill\":[{\"product\":\"Shop\",\"story\":7,\"since\":\"2026-12-28T12:00:00+00:00\"}]", json);
        Assert.Equal(status.AndonsStill, JsonSerializer.Deserialize<HarnessStatus>(json, JsonSerializerOptions.Web)!.AndonsStill);
        Assert.Empty(JsonSerializer.Deserialize<HarnessStatus>("{\"repository\":\"nsail-ar/nsail\",\"machine\":\"box\",\"running\":[]}", JsonSerializerOptions.Web)!.AndonsStill);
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
        Assert.Equal("{\"answers\":[{\"id\":\"a1\",\"repository\":\"nsail-ar/nsail\",\"story\":4997,\"commentId\":123,\"comment\":\"**Ruling (Ana):** option 2.\",\"by\":\"Ana\",\"signer\":\"ops-1\",\"signature\":\"c2ln\"}]}", json);
    }

    [Fact]
    public void AReportCarriesItsSettingsAndWhoHoldsThePauseThroughTheWire()
    {
        var settings = new HarnessSettings
        {
            Tables =
            [
                new("", [new("Builds", SettingType.Int, 1, 1000)], [new("", [JsonSerializer.SerializeToElement(1)], [0])]),
                new("Workers", [new("Enabled", SettingType.Bool), new("Minutes", SettingType.Int, 1, 525600, true)], [new("release-shop", [JsonSerializer.SerializeToElement(false), JsonSerializer.SerializeToElement(45)])]),
            ],
            Refused = [new("Bash", "the machine's own: it runs it")],
        };
        var report = new HarnessReport
        {
            Machine = "box",
            Status = new HarnessStatus { Repository = "nsail-ar/nsail", Machine = "box", Running = [], Paused = "a freeze", PausedBy = HarnessStatus.PausedByOps, RestartsBy = DateTimeOffset.UnixEpoch.AddDays(1) },
            Settings = settings,
        };

        var read = RoundTrip(report);

        Assert.Equal(("a freeze", "ops"), (read.Status.Paused, read.Status.PausedBy));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(1), read.Status.RestartsBy);
        Assert.Equal(settings.Refused, read.Settings!.Refused);
        var all = read.Settings.All().ToList();
        Assert.Equal(["Builds", "Workers.release-shop.Enabled", "Workers.release-shop.Minutes"], all.Select(s => s.Path));
        Assert.Equal((SettingType.Int, 1, true, 1d, 1000d), (all[0].Type, all[0].Value.GetInt32(), all[0].FromOps, all[0].Floor!.Value, all[0].Ceiling!.Value));
        Assert.Equal((false, (double?)null), (all[1].FromOps, all[1].Floor));
        var json = JsonSerializer.Serialize(report, JsonSerializerOptions.Web);
        Assert.Contains("{\"of\":\"\",\"columns\":[{\"name\":\"Builds\",\"type\":\"int\",\"floor\":1,\"ceiling\":1000}],\"rows\":[{\"name\":\"\",\"values\":[1],\"fromOps\":[0]}]}", json);
    }

    [Fact]
    public void AReplyCarriesItsSettingsAndItsActThroughTheWire()
    {
        var reply = new HarnessReply
        {
            Settings = new Dictionary<string, JsonElement> { ["Workers.analyze.When.Use"] = JsonSerializer.SerializeToElement(new[] { "night" }) },
            Act = new HarnessAct("a7", HarnessAct.Pause, "a freeze"),
        };

        var read = RoundTrip(reply);

        Assert.Equal(reply.Act, read.Act);
        Assert.Equal("night", read.Settings!["Workers.analyze.When.Use"][0].GetString());
        Assert.Equal("{\"answers\":null,\"settings\":{\"Workers.analyze.When.Use\":[\"night\"]},\"act\":{\"id\":\"a7\",\"kind\":\"pause\",\"why\":\"a freeze\"}}", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
        Assert.Null(RoundTrip(new HarnessReply()).Settings);
        Assert.Empty(RoundTrip(new HarnessReply { Settings = new Dictionary<string, JsonElement>() }).Settings!);
    }

    [Fact]
    public void AReplySaysWhenEachSettingWasSetThroughTheWire()
    {
        var at = DateTimeOffset.Parse("2026-12-27T10:00:00Z");
        var reply = new HarnessReply { Settings = new Dictionary<string, JsonElement> { ["Builds"] = JsonSerializer.SerializeToElement(2) }, SettingsAt = new Dictionary<string, DateTimeOffset> { ["Builds"] = at, ["Agents"] = at } };

        Assert.Equal("{\"answers\":null,\"settings\":{\"Builds\":2},\"settingsAt\":{\"Builds\":\"2026-12-27T10:00:00+00:00\",\"Agents\":\"2026-12-27T10:00:00+00:00\"}}", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
        Assert.Equal(reply.SettingsAt, RoundTrip(reply).SettingsAt);
        Assert.Null(RoundTrip(new HarnessReply()).SettingsAt);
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
