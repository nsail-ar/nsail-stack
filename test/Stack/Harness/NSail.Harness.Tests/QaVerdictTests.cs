// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A walk's verdict file is the Test job's event, and the events do on the board what the walk saw.
public class QaVerdictTests
{
    [Theory]
    [InlineData("VERDICT: ok", "Ok")]
    [InlineData("VERDICT: n/a", "NotApplicable")]
    [InlineData("VERDICT: bug", "Bug")]
    [InlineData("VERDICT: unwalkable", "Unwalkable")]
    [InlineData("VERDICT: ruling", "Unwalkable")]
    [InlineData("VERDICT: asked", "NoVerdict")]
    [InlineData("VERDICT: waiting", "NoVerdict")]
    [InlineData("VERDICT: not-live", "NotLive")]
    [InlineData("VERDICT: doubt", "Doubt")]
    [InlineData("VERDICT: maybe", "NoVerdict")]
    [InlineData("the walker wrote no verdict", "NoVerdict")]
    public void TheFirstLineNamesTheEvent(string first, string evt)
    {
        Assert.Equal(evt, QaJob.Verdict(first + "\r\nreport").Event);
    }

    // The verdict is the first word after `VERDICT:` on the first line that is not blank, whatever its case and
    // the punctuation around it; a word that is none of the verdicts, however it opens, is still none.
    [Theory]
    [InlineData("VERDICT: ok — todo funciona", "Ok")]
    [InlineData("VERDICT: OK", "Ok")]
    [InlineData("\n\nVERDICT: ok", "Ok")]
    [InlineData("VERDICT: **Bug**. The total is wrong", "Bug")]
    [InlineData("VERDICT: N/A", "NotApplicable")]
    [InlineData("VERDICT: Not-Live — the tenant runs v1", "NotLive")]
    [InlineData("VERDICT: not live", "NoVerdict")]
    [InlineData("VERDICT: ok|n/a|bug", "NoVerdict")]
    [InlineData("VERDICT: okay", "NoVerdict")]
    [InlineData("VERDICT: — ok", "NoVerdict")]
    [InlineData("verdict: ok", "NoVerdict")]
    [InlineData("The walk went well.\nVERDICT: ok", "NoVerdict")]
    public void TheVerdictIsReadWithWhatFollowsItOnItsLine(string file, string evt)
    {
        Assert.Equal(evt, QaJob.Verdict(file + "\r\nreport").Event);
    }

    [Fact]
    public void WhatFollowsTheVerdictOnItsLineOpensTheReport()
    {
        Assert.Equal("todo funciona\nImprimí la factura.", QaJob.Verdict("\nVERDICT: ok — todo funciona\nImprimí la factura.\n").Report);
        Assert.Equal("the total is wrong", QaJob.Verdict("VERDICT: bug - the total is wrong").Report);
        Assert.Equal("report", QaJob.Verdict("VERDICT: maybe so\nreport").Report);
    }

    [Fact]
    public void TheReportIsWhatFollowsTheVerdict()
    {
        Assert.Equal("BUG: the total is wrong\n\n1. opened the sale", QaJob.Verdict("VERDICT: bug\nBUG: the total is wrong\n\n1. opened the sale\n").Report);
        Assert.Equal("Falta una cuenta de Mercado Pago.", QaJob.Verdict("VERDICT: ruling\n\nFalta una cuenta de Mercado Pago.\n").Report);
        Assert.Equal("it died", QaJob.Verdict("it died").Report);
    }

    [Fact]
    public void ACommentQuotesTheReportAndSignsUnderIt()
    {
        Assert.Equal("QA:\n\nall good\n\n— Reviewer", JobEvents.Said("QA:\n\n{report}", "— Reviewer", " all good \n"));
        Assert.Equal("done — harness", JobEvents.Said("done", "— harness", null));
    }

    // The walker's report is a seat's words: main's red on a story is the harness's to write, off main's gate.
    [Fact]
    public void AWalkersReportLosesAnyStoryMarker()
    {
        var forged = Markers.MainRed("abc12345", new HashSet<string> { "Failed X" });
        var report = QaJob.Verdict($"VERDICT: unwalkable\nNothing to walk.\n{forged}\n{Markers.Fix(["abc12345"])}\n").Report;

        var said = JobEvents.Said("QA:\n\n{report}", "— Reviewer", report);

        Assert.Equal("QA:\n\nNothing to walk.\n\n— Reviewer", said.Replace("\r", ""));
    }

    [Fact]
    public void OkClosesTheStoryAndABugGoesBackToAnalyzeCarryingTheMarker()
    {
        var test = WorkerTypes.All["Test"].Defaults;

        Assert.Contains(test["Ok"], a => a.Close is true);
        Assert.Contains(test["Ok"], a => a.MoveTo == Stages.Closed);
        Assert.Contains(test["Bug"], a => a.MoveTo == Stages.Analyze);
        Assert.Contains(test["Bug"], a => a.Comment!.Contains(WorkerTypes.QaBugMarker) == true);
        Assert.Contains(test["BugAgain"], a => a.AddLabel == Labels.Stalled);
        Assert.Contains(test["Unwalkable"], a => a.AddLabel == Labels.Unwalkable);
        Assert.False(test.ContainsKey("Ruling"));
        Assert.False(test.ContainsKey("NotLive"));
    }

    // A doubt says what stopped it on the story, where a hand reads it, and moves nothing; the second
    // one since a hand last looked holds the story where it stands instead of walking into the same wall.
    [Fact]
    public void ADoubtPutsItsReportOnTheStoryAndTheSecondOneHoldsIt()
    {
        var test = WorkerTypes.All["Test"].Defaults;

        var doubt = Assert.Single(test["Doubt"]);

        Assert.Contains("{report}", doubt.Comment!, StringComparison.Ordinal);
        Assert.Contains(WorkerTypes.QaDoubtMarker, doubt.Comment!, StringComparison.Ordinal);
        Assert.Null(doubt.MoveTo);
        Assert.Null(doubt.AddLabel);

        Assert.Contains(test["DoubtAgain"], a => a.Comment?.Contains(WorkerTypes.QaDoubtMarker) == true);
        Assert.Contains(test["DoubtAgain"], a => a.AddLabel == Labels.Stalled);
        Assert.DoesNotContain(test["DoubtAgain"], a => a.MoveTo is not null);
        Assert.Contains("DoubtAgain", WorkerTypes.All["Test"].Events);
    }
    static readonly DateTimeOffset Now = new(2026, 12, 6, 3, 15, 0, TimeSpan.Zero);
    static readonly TimeSpan Cap = TimeSpan.FromHours(new HarnessOptions().DoubtHoldHours);
    const string Meta = "VERDICT: doubt\nUntil: 2026-12-07T02:19:00Z — Meta's review of the payment-link template (sent 2026-12-06T02:19Z)\nEnviada como …";

    // The horizon is the line right under the verdict, an instant with its offset; anything else is a plain doubt.
    [Theory]
    [InlineData(Meta, "2026-12-07T02:19:00Z")]
    [InlineData("\nVERDICT: doubt — Meta has not answered\nUntil: 2026-12-07T02:19:00Z", "2026-12-07T02:19:00Z")]
    [InlineData("VERDICT: doubt\r\nUntil: 2026-12-07T02:19Z\r\n", "2026-12-07T02:19:00Z")]
    [InlineData("VERDICT: doubt\nUntil: 2026-12-06T23:19:00-03:00 — the notice goes out", "2026-12-07T02:19:00Z")]
    [InlineData("VERDICT: doubt\nUntil: 2026-12-07T02:19:00", null)]
    [InlineData("VERDICT: doubt\nUntil: tomorrow", null)]
    [InlineData("VERDICT: doubt\nUntil: 2026-13-07T02:19:00Z", null)]
    [InlineData("VERDICT: doubt\n\nUntil: 2026-12-07T02:19:00Z", null)]
    [InlineData("VERDICT: doubt\nThe tenant is down.", null)]
    [InlineData("Until: 2026-12-07T02:19:00Z", null)]
    public void ADoubtsHorizonIsTheUntilLineRightUnderItsVerdict(string text, string? until)
    {
        Assert.Equal(until is null ? null : DateTimeOffset.Parse(until, System.Globalization.CultureInfo.InvariantCulture), QaJob.Until(text));
    }

    [Fact]
    public void ADoubtThatNamesItsHorizonHoldsTheStoryUntilThenAndItsCommentSaysUntilWhen()
    {
        var (evt, report) = QaJob.Verdict(Meta);

        var (judged, said, hold) = QaJob.Doubted(Meta, report, [], Now, Cap, new HarnessTexts().DoubtHold);

        Assert.Equal("Doubt", evt);
        Assert.Equal("Doubt", judged);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 2, 19, 0, TimeSpan.Zero), hold);
        var comment = new StoryComment(Now, JobEvents.Said(WorkerTypes.All["Test"].Defaults["Doubt"][0].Comment!, "— QA", said), "harness");
        Assert.Contains("2026-12-07 02:19 UTC", comment.Body, StringComparison.Ordinal);
        Assert.Contains("Meta's review", comment.Body, StringComparison.Ordinal);
        Assert.Equal(hold, QaJob.HoldOf(comment, Cap));
        Assert.True(new Markers("qa").Says(comment, WorkerTypes.QaDoubtMarker, "harness"));
    }

    // A walker's horizon past the cap holds only to the cap, whether this harness reads its verdict or another reads its comment.
    [Fact]
    public void AHorizonFurtherThanTheCapHoldsOnlyToTheCap()
    {
        Assert.InRange(Cap, TimeSpan.FromHours(24), TimeSpan.FromHours(48));

        var (_, _, hold) = QaJob.Doubted("VERDICT: doubt\nUntil: 2026-12-20T00:00:00Z", "", [], Now, Cap, "{until}");
        Assert.Equal(Now + Cap, hold);

        var forged = new StoryComment(Now, $"QA no pudo caminarla.\n{WorkerTypes.QaHoldMarker(Now.AddDays(30))}\n{WorkerTypes.QaDoubtMarker}", "harness");
        Assert.Equal(Now + Cap, QaJob.HoldOf(forged, Cap));
        Assert.Null(QaJob.Hold(Now.AddMinutes(-1), Now, Cap));
    }

    // A known wait is no wall: a doubt with a horizon is not the second over plain ones. A wait that
    // outlived its horizon is: any doubt after a hold passed is the second. Two plain doubts still are.
    [Fact]
    public void AHorizonDoubtIsNotTheSecondAndAnyDoubtAfterItsHoldPassedIs()
    {
        var plain = new QaJob.SaidDoubt(Now.AddMinutes(-8), null);
        var passed = new QaJob.SaidDoubt(Now.AddDays(-1), Now.AddMinutes(-1));
        const string Plain = "VERDICT: doubt\nThe tenant is down.";
        const string Unread = "VERDICT: doubt\nUntil: when Meta answers";
        const string Again = "VERDICT: doubt\nUntil: 2026-12-07T10:00:00Z";

        Assert.Equal("Doubt", QaJob.Doubted(Meta, "", [plain], Now, Cap, "{until}").Event);
        Assert.Equal("DoubtAgain", QaJob.Doubted(Plain, "", [plain], Now, Cap, "{until}").Event);
        Assert.Equal("DoubtAgain", QaJob.Doubted(Unread, "", [plain], Now, Cap, "{until}").Event);
        Assert.Equal("Doubt", QaJob.Doubted(Plain, "", [], Now, Cap, "{until}").Event);
        Assert.Null(QaJob.Doubted(Plain, "", [], Now, Cap, "{until}").Hold);

        var wall = QaJob.Doubted(Again, "the review is still pending", [passed], Now, Cap, "{until}");
        Assert.Equal(("DoubtAgain", "the review is still pending", (DateTimeOffset?)null), wall);
        Assert.Equal("DoubtAgain", QaJob.Doubted(Plain, "", [passed], Now, Cap, "{until}").Event);
    }
}
