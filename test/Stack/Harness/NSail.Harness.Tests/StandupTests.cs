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
        return new StatusMark("abc", Markers.StandupContext("standup"), true, at);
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
        Assert.True(HarnessLoop.StandupDue([], "standup", Fired));
        Assert.True(HarnessLoop.StandupDue([Sent(Fired.AddDays(-1))], "standup", Fired));
        Assert.False(HarnessLoop.StandupDue([Sent(Fired.AddMinutes(3))], "standup", Fired));
        Assert.False(HarnessLoop.StandupDue([], "standup", null));
    }

    [Fact]
    public void ADueStandupIsPlannedAndOneNotDueIsNot()
    {
        var o = new HarnessOptions { Workers = { ["standup"] = new WorkerOptions { Type = "Standup", To = ["a@example.com"] } } };
        var workers = Worker.Compile(o);

        var due = WorkerPlanner.Make(new Fixture().Build() with { DueStandups = ["standup"] }, workers, new PlannerOptions());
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

    static StandupFacts Facts(IReadOnlyList<Andon>? andon = null)
    {
        return new StandupFacts(
            Fired.AddDays(-1),
            Fired,
            [new StandupStory(10, "acme#10: feat(sales): Quotes print their total", "", Link(10))],
            [new StandupStory(11, "Invoices list by date", "shop", Link(11))],
            [new StandupStory(12, "Logo on the receipt", "")],
            StandupJob.HoldersOf([Held(13, Labels.Ruling, ["ana-g"]), Held(14, Labels.Unwalkable)], new Dictionary<string, string> { ["ana-g"] = "Ana" }, Link),
            [new StandupStory(15, "Cash close", "p1"), .. Enumerable.Range(100, 9).Select(n => new StandupStory(n, $"story {n}", ""))],
            [new Release("web/1.4.0", Fired.AddHours(-2))],
            [new Release("api/2.0.1", Fired.AddDays(-3)), new Release("web/1.4.0", Fired.AddHours(-2))],
            andon ?? []);
    }

    [Fact]
    public void TheTextSaysWhatClosedWhatRunsWhoHoldsWhatAndWhatShipped()
    {
        var mail = StandupJob.Render(Facts(), Art, "dev1", logo: true);

        Assert.Equal("Standup 2026-12-04: 1 cerradas, 1 en curso, 2 trabadas, 1 versiones", mail.Subject);
        Assert.Contains("Desde 03/12 09:00 hasta 04/12 09:00", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Andon vacío: ninguna release está frenada.", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Hecho: 1\n  #10 Quotes print their total\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("En curso: 1\n  #11 Invoices list by date [shop]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Trabado, por quién lo destraba: 2\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("  Ana: 1\n  #13 story 13 [espera un ruling]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains($"  {StandupJob.Nobody}: 1\n  #14 story 14 [QA no puede probarla]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Lo que sigue (p1 primero): 10\n  #15 Cash close [p1]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("… y 2 más", mail.Text, StringComparison.Ordinal);
        Assert.Contains("  api/2.0.1  (01/12 09:00)\n  web/1.4.0  (04/12 07:00)  nueva\n", mail.Text, StringComparison.Ordinal);
        Assert.EndsWith("— el Harness, desde dev1\n", mail.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHtmlCarriesTheLogoLinksEveryStoryAndLightsTheAndon()
    {
        var calm = StandupJob.Render(Facts(), Art, "dev1", logo: true);
        var lit = StandupJob.Render(Facts([new Andon("Shop", 77, Fired, "the fix of #77: its PR, then its merge")]), Art, "dev1", logo: false);

        Assert.StartsWith("<!DOCTYPE html>", calm.Html, StringComparison.Ordinal);
        Assert.Contains("src=\"cid:logo\"", calm.Html, StringComparison.Ordinal);
        Assert.Contains("Viernes 4 de diciembre", calm.Html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://board.example/10\"", calm.Html, StringComparison.Ordinal);
        Assert.Contains(">Sin dueño <span", calm.Html, StringComparison.Ordinal);
        Assert.Contains("Andon vacío", calm.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("cid:logo", lit.Html, StringComparison.Ordinal);
        Assert.Contains("Andon: Shop frenada por #77, the fix of #77: its PR, then its merge", lit.Text, StringComparison.Ordinal);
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
