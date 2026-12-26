// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using NSail.Harness.Board;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Mailing;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

public class StandupTests
{
    static readonly DateTimeOffset Fired = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    static readonly string Context = Markers.ScheduledContext(WorkKind.Standup, "standup");
    static readonly TimeZoneInfo Art = TimeZoneInfo.FindSystemTimeZoneById("America/Argentina/Buenos_Aires");

    sealed class Outbox : IMailSender
    {
        public Task Send(OutgoingMail mail, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    static StatusMark Sent(DateTimeOffset at)
    {
        return new StatusMark("abc", Context, true, at);
    }

    static Issue Held(int n, string label, string[]? assignees = null, int[]? blockers = null)
    {
        return new Issue(n, $"acme#{n}: fix(shop): story {n}", new HashSet<string> { label }, Stages.Ready, 0, blockers ?? [], -1, false, 0, 0)
        {
            Assignees = assignees ?? [],
        };
    }

    static Uri Link(int n)
    {
        return new Uri($"https://board.example/{n}");
    }

    [Fact]
    public void AFiringIsDueUntilAMailIsSentAfterIt()
    {
        Assert.True(HarnessLoop.ScheduledDue([], Context, Fired));
        Assert.True(HarnessLoop.ScheduledDue([Sent(Fired.AddDays(-1))], Context, Fired));
        Assert.False(HarnessLoop.ScheduledDue([Sent(Fired.AddMinutes(3))], Context, Fired));
        Assert.False(HarnessLoop.ScheduledDue([], Context, null));
    }

    [Fact]
    public void ADueStandupIsPlannedAndOneNotDueIsNot()
    {
        var o = new HarnessOptions { Workers = { ["standup"] = new WorkerOptions { Type = "Standup", To = ["a@example.com"] } } };
        var workers = Worker.Compile(o);

        var due = WorkerPlanner.Make(new Fixture().Build() with { DueScheduled = ["standup"] }, workers, new PlannerOptions());
        var idle = WorkerPlanner.Make(new Fixture().Build(), workers, new PlannerOptions());

        var item = Assert.Single(due.Items);
        Assert.Equal(WorkKind.Standup, item.Kind);
        Assert.Equal("standup", item.Worker);
        Assert.Equal("standup-standup", HarnessLoop.CutOf(item));
        Assert.Empty(idle.Items);
    }

    [Fact]
    public void AHeldStoryGoesToWhoeverCanFreeIt()
    {
        var people = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ana-g"] = "Ana" };
        var holders = StandupJob.HoldersOf(
        [
            Held(1, Labels.Unwalkable),
            Held(2, Labels.Ruling, ["ana-g"]),
            Held(3, Labels.Blocked, blockers: [7, 8]),
            Held(4, Labels.Hand, ["bo"]),
            Held(5, Labels.Unwalkable, ["ANA-G"]),
            Held(6, Labels.Stalled),
        ], people, Link);

        Assert.Equal(["Ana", "bo", StandupJob.Crew, StandupJob.Nobody], holders.Select(h => h.Owner));
        Assert.Equal([2, 5], holders[0].Stories.Select(s => s.Number));
        Assert.Equal(["espera un ruling", "QA no puede probarla"], holders[0].Stories.Select(s => s.Note));
        Assert.Equal("espera #7, #8", Assert.Single(holders[2].Stories).Note);
        Assert.Equal([1, 6], holders[3].Stories.Select(s => s.Number));
        Assert.Equal(Link(1), holders[3].Stories[0].Link);
    }

    const string Notes = "## What's Changed\r\n* acme#21: feat(web): the cart keeps its items by @bot in https://example/pull/31\r\n* acme#22: fix(web): a price rounds once by @bot in https://example/pull/32\r\n* acme#21: feat(web): the cart keeps its items, its follow-up by @bot in https://example/pull/33\r\n\r\n**Full Changelog**: https://example/compare";

    static StandupFacts Facts(IReadOnlyList<Andon>? andon = null)
    {
        var web = new Release("web/1.4.0", Fired.AddHours(-2), Notes);
        return new StandupFacts(
            Fired.AddDays(-1),
            Fired,
            [(Stages.Backlog, 20), (Stages.Analyze, 0), (Stages.Ready, 10), (Stages.InProgress, 3), (Stages.Review, 2), (Stages.Merged, 5), (Stages.Released, 4), (Stages.Qa, 1)],
            9,
            [(Labels.Ruling, 1), (Labels.Blocked, 0), (Labels.Stalled, 0), (Labels.Hand, 0), (Labels.Unwalkable, 1)],
            StandupJob.HoldersOf([Held(13, Labels.Ruling, ["ana-g"]), Held(14, Labels.Unwalkable)], new Dictionary<string, string> { ["ana-g"] = "Ana" }, Link),
            [new Release("api/2.0.1", Fired.AddDays(-3)), web, new Release("shop/3.1.0", Fired.AddDays(-2))],
            [new StandupRelease(web, StandupJob.Carried(Notes, Link))],
            [new StandupStory(15, "Cash close", "p1"), .. Enumerable.Range(100, 9).Select(n => new StandupStory(n, $"story {n}", ""))],
            andon ?? []);
    }

    [Fact]
    public void AReleaseCarriesTheStoriesItsNotesName()
    {
        var carried = StandupJob.Carried(Notes, Link);

        Assert.Equal([21, 22], carried.Select(s => s.Number));
        Assert.Equal("feat(web): the cart keeps its items", carried[0].Title);
        Assert.Equal(Link(22), carried[1].Link);
        Assert.Empty(StandupJob.Carried("", Link));
        Assert.Empty(StandupJob.Carried("* ci: a workflow step by @bot in https://example/pull/34\n* acme#99999999999: too long by @bot in https://example/pull/35", Link));
    }

    [Fact]
    public void TheTextReadsTheBoardWhoOwesWhatTheVersionsWhatShippedAndWhatFollows()
    {
        var mail = StandupJob.Render(Facts([new Andon("Shop", 77, Fired, "the fix of #77: its PR, then its merge")]), Art, "dev1", logo: true);

        Assert.Equal("Standup 2026-12-04: 9 Closed, 5 In-Progress/Review, 2 retenidas, 1 versiones", mail.Subject);
        Assert.Contains("Viernes 4 de diciembre · desde ayer 09:00\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Board: Backlog 20 · Analyze 0 · Ready 10 · In-Progress 3 · Review 2 · Merged 5 · Released 4 · QA 1 · Closed 9\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Retenidas: ruling 1 · blocked 0 · stalled 0 · hand 0 · unwalkable 1 · versiones 1\n\nAndon: Shop frenada por #77", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Quién debe qué: 2\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("  Ana: 1\n  #13 story 13 [espera un ruling]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains($"  {StandupJob.Nobody}: 1\n  #14 story 14 [QA no puede probarla]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("  api/2.0.1  (01/12 09:00)  no salió\n  web/1.4.0  (04/12 07:00)  salió\n  shop/3.1.0  (02/12 09:00)  no salió: frenada por #77\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Qué salió nuevo: 1 versiones\n\n  web/1.4.0: 2\n  #21 the cart keeps its items\n  #22 a price rounds once\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Qué sigue (p1 primero): 10\n  #15 Cash close [p1]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("… y 2 más", mail.Text, StringComparison.Ordinal);
        Assert.True(mail.Text.IndexOf("Quién debe qué", StringComparison.Ordinal) < mail.Text.IndexOf("Versiones", StringComparison.Ordinal));
        Assert.True(mail.Text.IndexOf("Qué salió nuevo", StringComparison.Ordinal) < mail.Text.IndexOf("Qué sigue", StringComparison.Ordinal));
        Assert.EndsWith("— el Harness, desde dev1\n", mail.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHtmlCarriesTheLogoLinksEveryStoryAndLightsTheAndon()
    {
        var calm = StandupJob.Render(Facts(), Art, "dev1", logo: true);
        var lit = StandupJob.Render(Facts([new Andon("Shop", 77, Fired, "the fix of #77: its PR, then its merge")]), Art, "dev1", logo: false);

        Assert.StartsWith("<!DOCTYPE html>", calm.Html, StringComparison.Ordinal);
        Assert.Contains("src=\"cid:logo\"", calm.Html, StringComparison.Ordinal);
        Assert.Contains("Viernes 4 de diciembre · desde ayer 09:00</div>", calm.Html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://board.example/21\"", calm.Html, StringComparison.Ordinal);
        Assert.Contains(">In-Progress</div>", calm.Html, StringComparison.Ordinal);
        Assert.Contains(">unwalkable</div>", calm.Html, StringComparison.Ordinal);
        Assert.Contains(">Sin dueño <span", calm.Html, StringComparison.Ordinal);
        Assert.Contains("Andon vacío", calm.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("cid:logo", lit.Html, StringComparison.Ordinal);
        Assert.Contains("Andon: Shop frenada por #77, the fix of #77: its PR, then its merge", lit.Text, StringComparison.Ordinal);
        Assert.Contains("no salió: frenada por #77", lit.Html, StringComparison.Ordinal);
        Assert.Contains("#fdecec", lit.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void AMailGoesAsTextAndHtmlWithItsLogoInside()
    {
        var logo = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(logo, [0x89, 0x50, 0x4E, 0x47]);
            using var message = SmtpMailSender.Compose(new OutgoingMail(["a@example.com"], "s", "text", "<img src=\"cid:logo\">")
            {
                Images = [new MailImage("logo", logo), new MailImage("gone", logo + ".missing")],
            }, "Harness <h@example.com>");

            Assert.Equal("text", message.TextBody);
            Assert.Contains("cid:logo", message.HtmlBody, StringComparison.Ordinal);
            var image = Assert.Single(message.BodyParts.OfType<MimePart>(), p => p.ContentId is not null);
            Assert.Equal("logo", image.ContentId);
        }
        finally
        {
            File.Delete(logo);
        }
    }

    [Fact]
    public async Task AStandupWithNoOneToWriteToOrNoSenderFailsSaying()
    {
        var nobody = await Run(new WorkerOptions { Type = "Standup" }, new Outbox());
        var unsent = await Run(new WorkerOptions { Type = "Standup", To = ["a@example.com"] }, null);

        Assert.True(nobody.Failed);
        Assert.Contains("names no one in To", nobody.Summary, StringComparison.Ordinal);
        Assert.True(unsent.Failed);
        Assert.Contains("no mail sender", unsent.Summary, StringComparison.Ordinal);
    }

    static async Task<JobOutcome> Run(WorkerOptions worker, IMailSender? mail)
    {
        var o = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }], Workers = { ["standup"] = worker } };
        var repo = new GitHubRepository(null!, o.Repositories[0], o.Names(), "t");
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Lanes.Workspace>(), new NoAgent(), o, [],
            NullLoggerFactory.Instance, new BuildLeases(1)) { Mail = mail };
        var log = Path.GetTempFileName();
        try
        {
            return await new StandupJob(new WorkItem(WorkKind.Standup, null, null, "standup", "due", Worker: "standup"), ctx, () => []).Run(0, log, CancellationToken.None);
        }
        finally
        {
            File.Delete(log);
        }
    }
}
