// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Api;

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
        var answer = new RulingAnswer("a1", "nsail-ar/nsail", 4997, 123, "**Ruling (Ana):** option 2.");

        var read = RoundTrip(new HarnessReply { Answers = [answer] });

        Assert.Equal([answer], read.Answers);
        var json = JsonSerializer.Serialize(new HarnessReply { Answers = [answer] }, JsonSerializerOptions.Web);
        Assert.Equal("{\"answers\":[{\"id\":\"a1\",\"repository\":\"nsail-ar/nsail\",\"story\":4997,\"commentId\":123,\"comment\":\"**Ruling (Ana):** option 2.\"}]}", json);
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
}
