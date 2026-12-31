// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using System.Security.Cryptography;
using System.Text;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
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
        public List<OutgoingMail> Sent { get; } = [];

        public Task Send(OutgoingMail mail, CancellationToken ct = default)
        {
            Sent.Add(mail);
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
        Assert.Contains("Desde 03/12 09:00 hasta 04/12 09:00", mail.Text, StringComparison.Ordinal);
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
        Assert.Contains("Viernes 4 de diciembre", calm.Html, StringComparison.Ordinal);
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

    static readonly PlannerOptions Releasing = new() { ReleaseLabel = "release", Products = ReleaseIssues.Products(SampleWorkers.Options) };

    // The releases as a pass over this board reads them. `dated`: by its title, when a milestone is due and
    // how many issues wear it, open or closed.
    static StandupPlan Planned(Fixture board, params (string Title, DateTimeOffset? Due, int Issues)[] dated)
    {
        var read = board.Build();
        var snapshot = read with { Milestones = [.. read.Milestones.Select(m => dated.FirstOrDefault(x => x.Title == m.Title) is { Title: not null } d ? m with { Due = d.Due, Issues = d.Issues } : m)] };
        return new StandupPlan(WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Releasing), snapshot.Issues, WorkerPlanner.Make(snapshot, SampleWorkers.Workers, Releasing).Notes);
    }

    static StandupMilestones Milestones(StandupPlan plan)
    {
        return StandupJob.MilestonesOf(plan, "release", Releasing.Products, new Dictionary<string, string>(), Link);
    }

    const string Sprint = "Sprint <12> & co";

    // Three products: Admin with a release issue whose milestone is no version; Clinic with a late version
    // whose release a hand holds; Shop with a version that waits for its stories, one of them held — an
    // epic of it holds one story of its own and one of the next version —, the next version with no issue
    // yet, and a preview.
    // Two milestones are no version.
    static StandupPlan Board()
    {
        var board = new Fixture().Planned("shop/v1.3").Planned("shop/v1.4").Planned("clinic/v2.0").Planned(Sprint).Planned("1.0")
            .Story(7, "Ready", "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3")
            .Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3")
            .Story(42, "Ready", "area:shop,ruling", title: "acme#42: fix(shop): a <price> & its tax").Wears(42, "shop/v1.3")
            .Story(43, "Merged", "area:shop").Wears(43, "shop/v1.3")
            .Story(44, "Ready", "area:shop", subs: 2).Wears(44, "shop/v1.3").OpenSubIssues(44, 2)
            .Story(45, "Ready", "area:shop", parent: 44)
            .Story(46, "Backlog", "area:shop", parent: 44).Wears(46, "shop/v1.4")
            .Story(8, "In-Progress", "release,area:clinic,hand", title: "Release clinic/v2.0").Wears(8, "clinic/v2.0")
            .Story(9, "Ready", "release,area:shop", title: "Shop <as it is>")
            .Story(10, "Ready", "release,area:admin", title: "Admin, by sprint").Wears(10, Sprint)
            .Story(50, "Ready", "area:shop").Wears(50, "1.0");
        return Planned(board, ("shop/v1.3", Fired.AddDays(3).AddHours(-4), 12), ("shop/v1.4", null, 1), ("clinic/v2.0", Fired.AddDays(-2).AddHours(-4), 3), (Sprint, null, 9), ("1.0", Fired.AddHours(-4), 4));
    }

    static StandupMail Mail(StandupPlan plan, StandupFacts? facts = null, IReadOnlyDictionary<int, string>? names = null)
    {
        return StandupJob.Render(facts ?? Facts(), Milestones(plan), names ?? new Dictionary<int, string>(), Art, "dev1", logo: false);
    }

    // What is under way with what each lacks, the first due on top; what has not started and what is no
    // version comes after; a release issue of no version stands apart.
    [Fact]
    public void TheOpenMilestonesAreReadWithWhatEachLacksAndWhatBrakesIt()
    {
        var plan = Board();

        var read = Milestones(plan);

        Assert.Equal(["Clinic 2.0.0", "Shop 1.3.0"], read.Running.Select(v => v.Name));
        var late = read.Running[0];
        Assert.Equal((2, 2), (late.Progress!.Landed, late.Progress.Stories));
        Assert.Equal([$"en sus manos — {StandupJob.Nobody}"], late.Held);
        Assert.Empty(late.Lacks);
        var waits = read.Running[1];
        Assert.Equal((8, 11), (waits.Progress!.Landed, waits.Progress.Stories));
        Assert.Empty(waits.Held);
        Assert.Equal(StandupJob.OnCourse, waits.Course);
        // An epic is told by its stories, and what landed is lacking no more.
        Assert.Equal([(41, "en curso"), (42, "espera un ruling"), (45, "")], waits.Lacks.Select(s => (s.Number, s.Note)));
        Assert.Equal(Link(45), waits.Lacks[2].Link);
        Assert.Empty(read.Walked);
        Assert.Equal(["1.0", "Shop 1.4.0", Sprint], read.Later.Select(v => v.Name));
        Assert.Equal([(9, true), (10, false)], read.Loose.Select(l => (l.Release.Number, l.Preview)).Order());
        Assert.Equal(StandupJob.Ready, read.Loose.Single(l => l.Preview).Course);
        Assert.Contains("reads as no version of Admin", Assert.Single(read.Loose.Single(l => !l.Preview).Held), StringComparison.Ordinal);
        Assert.Null(read.Brake);
    }

    [Fact]
    public void TheMailSaysEachMilestoneWithItsBarAndWhatItLacksByNameAndCountsNoStory()
    {
        var plan = Board();
        var astray = Assert.Single(plan.Notes, n => n.StartsWith("release #10 ", StringComparison.Ordinal));

        var mail = Mail(plan, names: new Dictionary<int, string> { [42] = "precio con su impuesto" });

        Assert.Equal("Standup 4/12 · Shop 1.3.0 al 72%, Clinic 2.0.0 atrasado", mail.Subject);
        Assert.Equal($"""
            Viernes 4 de diciembre

            Milestones en marcha

              Clinic 2.0.0 · venció hace 2 días
              ████████████████████ 100%
              Frenada: en sus manos — Sin dueño
              Saliendo

              Shop 1.3.0 · 7/12, faltan 3 días
              ██████████████░░░░░░ 72%
              Falta: story 41 (#41, en curso), precio con su impuesto (#42, espera un ruling), story 45 (#45)

              Preview #9 Shop <as it is>: lista para salir

              Release #10 Admin, by sprint: frenada: {astray}

            Después
              1.0 (4/12) · Shop 1.4.0 (sin fecha) · Sprint <12> & co (sin fecha)

            Espera de una persona
              Sin dueño: Release clinic/v2.0 (#8, en sus manos, para Clinic 2.0.0), precio con su impuesto (#42, espera un ruling, para Shop 1.3.0)

            Salió desde el último mail
              web/1.4.0

            — el Harness, desde dev1

            """.ReplaceLineEndings("\n"), mail.Text);
    }

    [Fact]
    public void TheHtmlLinksEachStoryDrawsEachBarAndEscapesEveryName()
    {
        var html = Mail(Board()).Html;

        Assert.Contains(">Shop 1.3.0<", html, StringComparison.Ordinal);
        Assert.Contains(">72%</td>", html, StringComparison.Ordinal);
        Assert.Contains(StandupJob.Bar(72, null), html, StringComparison.Ordinal);
        Assert.Contains("color:#d64545\">&nbsp; venció hace 2 días</span>", html, StringComparison.Ordinal);
        Assert.Contains("a &lt;price&gt; &amp; its tax (<a href=\"https://board.example/42\"", html, StringComparison.Ordinal);
        Assert.Contains("Preview <a href=\"https://board.example/9\"", html, StringComparison.Ordinal);
        Assert.Contains("Shop &lt;as it is&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Sprint &lt;12&gt; &amp; co (sin fecha)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<12>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<price>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<as it is>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Andon", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ALitAndonIsSaidAndAPublishedVersionByItsProduct()
    {
        var web = new Release("shop/v1.2.1", Fired.AddHours(-2), Notes);
        var lit = Facts([new Andon("Shop", 77, Fired, "the fix of #77: its PR, then its merge")]) with { Released = [new StandupRelease(web, [])] };

        var mail = Mail(Board(), lit);
        var quiet = Mail(Board(), Facts() with { Released = [] });

        Assert.Contains("\nAndon: Shop frenada por #77, the fix of #77: its PR, then its merge\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Andon: Shop frenada por #77", mail.Html, StringComparison.Ordinal);
        Assert.Contains("Salió desde el último mail\n  Shop 1.2.1\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Salió desde el último mail\n  Nada nuevo\n", quiet.Text, StringComparison.Ordinal);
    }

    // The bar's cells: what landed, what is left, and the mark at the share of the time gone, wherever it falls.
    [Theory]
    [InlineData(67, null, "67% 33%")]
    [InlineData(67, 14, "14% | 53% 33%")]
    [InlineData(20, 50, "20% 30% | 50%")]
    [InlineData(0, 100, "100% |")]
    [InlineData(100, 0, "| 100%")]
    [InlineData(50, 50, "50% | 50%")]
    public void ABarMarksWhereItsTimeGoes(int done, int? spent, string cells)
    {
        var read = System.Text.RegularExpressions.Regex.Matches(StandupJob.Bar(done, spent), "<td width=\"([^\"]+)\"").Select(m => m.Groups[1].Value == "2" ? "|" : m.Groups[1].Value);

        Assert.Equal(cells, string.Join(' ', read));
    }

    // The stamp of a cut already made, left open: with nothing open in it it is not said; with a story
    // still walked, or one that came back, it is out and being walked, and no longer under way.
    [Theory]
    [InlineData(null, null)]
    [InlineData("QA", "Shop 1.2.0")]
    [InlineData("Ready", "Shop 1.2.0. Falta: story 51 (#51)")]
    public void AVersionAlreadyPublishedIsSaidOnlyWhileItHoldsAnOpenStory(string? stage, string? said)
    {
        var board = new Fixture().Tagged("shop/v1.2.0").Planned("shop/v1.2");
        if (stage is not null) board.Story(51, stage, "area:shop").Wears(51, "shop/v1.2");

        var mail = Mail(Planned(board, ("shop/v1.2", null, 6)));

        Assert.DoesNotContain("en marcha", mail.Text, StringComparison.Ordinal);
        if (said is null) Assert.DoesNotContain("en prueba", mail.Text, StringComparison.Ordinal);
        else Assert.Contains($"\nYa salió, en prueba\n  {said}\n", mail.Text, StringComparison.Ordinal);
    }

    // The story that brakes the most versions, counted through what blocks theirs; of several waited for
    // alike, the one that waits for nothing. A version that has not started counts for none.
    [Fact]
    public void TheStoryMostVersionsWaitForIsSaidFirstWithWhoWaits()
    {
        var board = new Fixture().Story(40, "Review", "area:clinic").Wears(40, "clinic/v2.0")
            .Story(41, "Backlog", "area:shop,blocked", blockers: [40]).Wears(41, "shop/v1.3")
            .Story(42, "Backlog", "area:admin,blocked", blockers: [41]).Wears(42, "admin/v1.0")
            .Story(43, "Backlog", "area:shop,blocked", blockers: [40]).Wears(43, "shop/v1.4")
            .Story(6, "Ready", "release,area:clinic", title: "Release clinic/v2.0").Wears(6, "clinic/v2.0")
            .Story(7, "Ready", "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3")
            .Story(8, "Ready", "release,area:admin", title: "Release admin/v1.0").Wears(8, "admin/v1.0");

        var mail = Mail(Planned(board));

        Assert.Contains("\nLo que más frena hoy: story 40 (#40, Clinic 2.0.0). Lo esperan Admin, Clinic y Shop.\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("Lo que más frena hoy: story 40 (<a href=\"https://board.example/40\"", mail.Html, StringComparison.Ordinal);
        Assert.Contains("  Falta: story 41 (#41, espera #40)\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("\nDespués\n  Shop 1.4.0 (sin fecha)\n", mail.Text, StringComparison.Ordinal);
        // What waits only for other stories waits for no person.
        Assert.DoesNotContain("Espera de una persona", mail.Text, StringComparison.Ordinal);
    }

    // A preview takes its turn as a version does, and says whose it waits for.
    [Fact]
    public void APreviewThatWaitsItsTurnSaysBehindWhichRelease()
    {
        var board = new Fixture().Story(9, "Ready", "release,area:shop", title: "Shop as it is")
            .Story(8, "In-Progress", "release,area:clinic", title: "Release clinic/v2.0").Wears(8, "clinic/v2.0");

        Assert.Contains("  Preview #9 Shop as it is: lista para salir, espera su turno detrás de #8\n", Mail(Planned(board)).Text, StringComparison.Ordinal);
    }

    // What is said under a version's bar: what it lacks, what holds its release beyond that, and where its
    // release stands when that is more than waiting for what it lacks.
    [Theory]
    [InlineData("building", "Falta: story 41 (#41, en curso)")]
    [InlineData("blocked inside", "Falta: story 41 (#41, en curso), story 42 (#42, espera #41)")]
    [InlineData("landed", "Lista para salir")]
    [InlineData("landed and held", "Lista para salir")]
    [InlineData("unarmed", "Falta armarla")]
    [InlineData("release blocked outside", "Falta: story 41 (#41, en curso)\n  Frenada: espera #99")]
    [InlineData("story blocked outside", "Falta: story 41 (#41, en curso), story 42 (#42, espera #41, #99)")]
    [InlineData("four", "Falta: story 44 (#44), story 41 (#41, espera un ruling), story 42 (#42, en sus manos) y otra")]
    [InlineData("five", "Falta: story 44 (#44), story 41 (#41, espera un ruling), story 42 (#42, en sus manos) y otras")]
    [InlineData("cutting", "Saliendo")]
    [InlineData("gave the turn up", "Falta: story 41 (#41, en curso)\n  Cedió el turno")]
    [InlineData("another cuts", "Lista para salir, espera su turno detrás de #8")]
    [InlineData("not asked for", "Falta: story 42 (#42, espera un ruling)")]
    [InlineData("not asked for and landed", "Terminado lo que tiene; sigue abierta")]
    public void AVersionSaysWhatItLacksWhatHoldsItAndWhereItsReleaseStands(string state, string said)
    {
        var board = new Fixture();
        if (!state.StartsWith("not asked for", StringComparison.Ordinal))
        {
            board.Story(7, state == "unarmed" ? "Backlog" : state is "cutting" or "gave the turn up" ? "In-Progress" : "Ready", "release,area:shop", title: "Release shop/v1.3",
                blockers: state == "release blocked outside" ? [99] : null).Wears(7, "shop/v1.3");
        }
        _ = state switch
        {
            "building" or "release blocked outside" or "gave the turn up" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3"),
            "blocked inside" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,blocked", blockers: [41]).Wears(42, "shop/v1.3"),
            "another cuts" => board.Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3").Story(8, "In-Progress", "release,area:clinic", title: "Release clinic/v2.0", quiet: TimeSpan.FromMinutes(5)).Wears(8, "clinic/v2.0"),
            "landed and held" => board.Story(41, "QA", "area:shop,unwalkable").Wears(41, "shop/v1.3"),
            "story blocked outside" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,blocked", blockers: [41, 99]).Wears(42, "shop/v1.3"),
            "four" or "five" => board.Story(41, "Ready", "area:shop,ruling").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,hand").Wears(42, "shop/v1.3")
                .Story(43, "Ready", "area:shop,stalled").Wears(43, "shop/v1.3").Story(44, "Ready", "area:shop,p1").Wears(44, "shop/v1.3"),
            "not asked for" => board.Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,ruling").Wears(42, "shop/v1.3"),
            _ => board.Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3"),
        };
        if (state == "five") board.Story(45, "Ready", "area:shop").Wears(45, "shop/v1.3");

        var text = Mail(Planned(board)).Text;

        var from = text.IndexOf("%\n", text.IndexOf("  Shop 1.3.0 · ", StringComparison.Ordinal), StringComparison.Ordinal) + 2;
        Assert.Equal($"  {said}", text[from..text.IndexOf("\n\n", from, StringComparison.Ordinal)]);
    }

    // Behind an earlier version of its product and with work of its own landed it is under way, in its turn.
    [Fact]
    public void AVersionBehindAnEarlierOneThatStartedIsUnderWayInItsTurn()
    {
        var board = new Fixture().Story(7, "Ready", "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3").Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3")
            .Story(9, "Ready", "release,area:shop", title: "Release shop/v1.4").Wears(9, "shop/v1.4").Story(46, "Merged", "area:shop").Wears(46, "shop/v1.4");

        var text = Mail(Planned(board)).Text;

        Assert.Contains("  Shop 1.4.0 · sin fecha\n  ████████████████████ 100%\n  Después de 1.3.0\n\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDespués\n", text, StringComparison.Ordinal);
    }

    // A release with a build out is said where the build is and never as published: waiting for its ring, being walked
    // there, walked, or held — by its own hold, with its build when that is the ring's, or by a story still to walk.
    [Theory]
    [InlineData("built", "1.3.0-rc.1 espera su ring")]
    [InlineData("up", "Probando 1.3.0-rc.1 en su ring")]
    [InlineData("ring of the build before", "1.3.0-rc.1 espera su ring")]
    [InlineData("found", "Falta: story 41 (#41)\n  Probando 1.3.0-rc.1 en su ring")]
    [InlineData("ring failed", "Frenada: en sus manos — Sin dueño; 1.3.0-rc.1 sin ring\n  1.3.0-rc.1 espera su ring")]
    [InlineData("story held", "Frenada: #41 QA no puede probarla\n  Probando 1.3.0-rc.1 en su ring")]
    [InlineData("walked", "1.3.0-rc.1 probada, saliendo")]
    [InlineData("one more", "Falta: story 41 (#41)\n  1.3.0-rc.1 probada, falta el próximo build")]
    [InlineData("on test", "Probando 1.3.0-rc.1 en el ambiente de test")]
    [InlineData("waits for test", "1.3.0-rc.1 espera el ambiente de test")]
    public void AReleaseWithABuildOutIsSaidWhereItsBuildIs(string state, string said)
    {
        var now = DateTimeOffset.UtcNow;
        var mode = state.Contains("test", StringComparison.Ordinal) ? RingMode.None : RingMode.Own;
        var ringed = Releasing with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() { Mode = mode } } };
        var run = new ReleaseRun { Builds = [new ReleaseBuild("shop/v1.3.0-rc.1", "abcdef1234567890", now) { Shipped = [41] }] };
        run = state switch
        {
            "built" or "waits for test" => run,
            "ring of the build before" => run with { Ring = ("https://r7.shop.test", "shop/v1.3.0-rc.0", now) },
            "ring failed" => run with { Held = true },
            "one more" => run with { LeftAt = now },
            _ => run with { Ring = ("https://r7.shop.test", "shop/v1.3.0-rc.1", now) },
        };
        var board = new Fixture().Story(7, "In-Progress", state is "ring failed" ? "release,area:shop,hand" : "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3");
        if (state is not "walked") board.Story(41, state is "found" or "one more" ? "Ready" : "QA", state == "story held" ? "area:shop,unwalkable" : "area:shop").Wears(41, "shop/v1.3");
        var snapshot = board.Build() with { Runs = new Dictionary<int, ReleaseRun> { [7] = run } };
        var releases = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, ringed);
        // What the pass that keeps the rings adds to the plan's own notes.
        var notes = WorkerPlanner.Make(snapshot, SampleWorkers.Workers, ringed).Notes.Append(state == "waits for test" ? $"release #7 {ReleaseRings.TestTaken}, where release #6 is walked" : "release #7: its ring at `shop/v1.3.0-rc.1` waits");

        var text = Mail(new StandupPlan(releases, snapshot.Issues, [.. notes])).Text;

        Assert.Contains($"%\n  {said}\n\n", text, StringComparison.Ordinal);
    }

    // The seat's answer, whatever it wrote around it; one that is no such object names nothing.
    [Fact]
    public void TheSeatsNamesAreReadByNumber()
    {
        var read = StandupJob.Answered("Acá van:\n```json\n{\"41\": \" botón  de\\nayuda \", \"#42\": \"precio\", \"x\": \"no\", \"43\": 7, \"44\": \"\"}\n```");

        Assert.Equal([(41, "botón de ayuda"), (42, "precio")], read.Select(n => (n.Key, n.Value)));
        Assert.EndsWith("…", StandupJob.Answered($"{{\"1\": \"{string.Concat(Enumerable.Repeat("palabra ", 30))}\"}}")[1], StringComparison.Ordinal);
        Assert.Empty(StandupJob.Answered(null));
        Assert.Empty(StandupJob.Answered("no names"));
        Assert.Empty(StandupJob.Answered("{\"41\": "));
        Assert.Empty(StandupJob.Answered("{41}"));
    }

    // The day a milestone is due and today are both read in the mail's zone: half an hour to midnight in
    // Buenos Aires is already the next day in UTC.
    [Theory]
    [InlineData("2026-12-29T02:30:00Z", "America/Argentina/Buenos_Aires", "31/12, faltan 3 días", 3)]
    [InlineData("2026-12-29T02:30:00Z", "UTC", "31/12, faltan 2 días", 2)]
    [InlineData("2026-12-30T02:59:00Z", "America/Argentina/Buenos_Aires", "31/12, faltan 2 días", 2)]
    [InlineData("2026-12-30T03:00:00Z", "America/Argentina/Buenos_Aires", "31/12, falta 1 día", 1)]
    [InlineData("2026-12-31T03:00:00Z", "America/Argentina/Buenos_Aires", "vence hoy", 0)]
    [InlineData("2027-01-01T02:59:00Z", "America/Argentina/Buenos_Aires", "vence hoy", 0)]
    [InlineData("2027-01-01T03:00:00Z", "America/Argentina/Buenos_Aires", "venció ayer", -1)]
    [InlineData("2027-01-03T12:00:00Z", "America/Argentina/Buenos_Aires", "venció hace 3 días", -3)]
    public void TheDaysToAMilestonesDateAreCountedInTheMailsZone(string now, string zone, string said, int days)
    {
        var due = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);

        var read = StandupJob.Due(due, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById(zone));

        Assert.Equal((said, (int?)days), (read.Said, read.Days));
        Assert.Equal(("sin fecha", (int?)null), StandupJob.Due(null, due, Art));
    }

    // The code host keeps a date set through its API as midnight in UTC, which is the evening before west of it.
    [Fact]
    public void AMilestonesDateIsTheDayTheBoardKeepsWhateverTheMailsZone()
    {
        var due = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(("30/12, falta 1 día", 1), StandupJob.Due(due, now, Art));
    }

    // The mail of a repository where no issue is a release: this text, and this HTML by its SHA-256.
    const string Plain = """
        Desde 03/12 09:00 hasta 04/12 09:00 (America/Argentina/Buenos_Aires).

        Board: Backlog 20 · Analyze 0 · Ready 10 · In-Progress 3 · Review 2 · Merged 5 · Released 4 · QA 1 · Closed 9
        Retenidas: ruling 1 · blocked 0 · stalled 0 · hand 0 · unwalkable 1 · versiones 1

        Andon: Shop frenada por #77, the fix of #77: its PR, then its merge

        Quién debe qué: 2

          Ana: 1
          #13 story 13 [espera un ruling]

          Sin dueño: 1
          #14 story 14 [QA no puede probarla]

        Versiones
          api/2.0.1  (01/12 09:00)  no salió
          web/1.4.0  (04/12 07:00)  salió
          shop/3.1.0  (02/12 09:00)  no salió: frenada por #77

        Qué salió nuevo: 1 versiones

          web/1.4.0: 2
          #21 the cart keeps its items
          #22 a price rounds once

        Qué sigue (p1 primero): 10
          #15 Cash close [p1]
          #100 story 100
          #101 story 101
          #102 story 102
          #103 story 103
          #104 story 104
          #105 story 105
          #106 story 106
          … y 2 más

        — el Harness, desde dev1
        """;

    [Fact]
    public void WithNoReleaseLabelTheMailIsByteForByteTheOneWithNoMilestones()
    {
        var mail = StandupJob.Render(Facts([new Andon("Shop", 77, Fired, "the fix of #77: its PR, then its merge")]), Art, "dev1", logo: true);

        Assert.Equal(Plain.ReplaceLineEndings("\n") + "\n", mail.Text);
        Assert.Equal("16202a38f3a7e08f0fb44bef467d490bc5d103b6c6b431a721300a4e996eaa05", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(mail.Html.ReplaceLineEndings("\n")))));
    }

    // A seat that names the stories, or dies trying.
    sealed class Namer(string? answer) : IAgent
    {
        public AgentRun? Ran { get; private set; }

        public string Driver => "test";

        public Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            Ran = run;
            return answer is null ? throw new InvalidOperationException("the seat broke") : Task.FromResult(new AgentResult(0, false, null, false, answer));
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // Through the job: with a release label the mail is the milestones' of the loop's last plan, its stories
    // named by the worker's seat, by their titles when it names none; with no label it reads no plan and
    // asks no seat.
    [Theory]
    [InlineData("release", "{\"41\": \"botón de ayuda\"}", "botón de ayuda")]
    [InlineData("release", null, "story 41")]
    [InlineData(null, "{}", "")]
    public async Task TheJobMailsTheMilestonesOfTheLastPlanOnlyWhereAnIssueIsARelease(string? label, string? answer, string named)
    {
        var o = new HarnessOptions
        {
            Machine = "box",
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Board = { ReleaseLabel = label },
            Seats = { ["namer"] = new AgentOptions { Model = "small", Prompt = "Name these:\n__STORIES__" } },
            Products = SampleWorkers.Options.Products,
            Workers = { ["standup"] = new WorkerOptions { Type = "Standup", To = ["a@example.com"], Seat = "namer" } },
        };
        var board = new MemoryBoard();
        board.Add(7, "Release shop/v1.3", stage: Stages.InProgress, labels: ["release", "area:shop"]).Milestone = board.Plan("shop/v1.3").Number;
        board.Add(41, "a story", stage: Stages.InProgress, labels: ["area:shop"]).Milestone = 1;
        var marked = new List<string>();
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["get_DefaultBranch"] = _ => "main",
            ["Statuses"] = _ => Task.FromResult<IReadOnlyList<StatusMark>>([]),
            ["Releases"] = _ => Task.FromResult<IReadOnlyList<Release>>([]),
            ["Head"] = _ => Task.FromResult("abc"),
            ["SetStatus"] = a =>
            {
                marked.Add((string)a[1]!);
                return Task.CompletedTask;
            },
        });
        var outbox = new Outbox();
        var root = Directory.CreateTempSubdirectory("standup-").FullName;
        var origin = Path.Combine(root, "origin.git");
        await Shell.Git(root, "init", "-q", "--bare", "-b", "main", origin);
        await Shell.Git(root, "clone", "-q", origin, "seed");
        var seed = Path.Combine(root, "seed");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "M");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:main");
        var seat = new Namer(answer);
        var workspace = new Workspace(Path.Combine(root, "ws"), origin, null, 1, "Harness", "h@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Workspace> { ["acme/app"] = workspace }, seat, o, [],
            NullLoggerFactory.Instance, new BuildLeases(1)) { Mail = outbox };
        var asked = 0;
        var plan = Planned(new Fixture().Story(7, "In-Progress", "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3").Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3"),
            ("shop/v1.3", null, 5));
        var log = Path.Combine(root, "job.log");

        JobOutcome outcome;
        string logged;
        try
        {
            outcome = await new StandupJob(new WorkItem(WorkKind.Standup, null, null, "standup", "due", Worker: "standup"), ctx, () => [], () =>
            {
                asked++;
                return plan;
            }).Run(1, log, CancellationToken.None);
            logged = await File.ReadAllTextAsync(log);
        }
        finally
        {
            await Shell.Remove(root, null, CancellationToken.None);
        }

        Assert.False(outcome.Failed, outcome.Summary);
        var mail = Assert.Single(outbox.Sent);
        Assert.Equal([Context], marked);
        if (label is null)
        {
            Assert.Equal(0, asked);
            Assert.Null(seat.Ran);
            Assert.Contains(" · In-Progress 2 · ", mail.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Milestones", mail.Text, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(1, asked);
        Assert.Equal("Name these:\n#41 story 41", seat.Ran!.Prompt);
        Assert.Equal(("small", AgentAccess.Reader), (seat.Ran.Model, seat.Ran.Access));
        Assert.Equal(answer is null, logged.Contains("the seat named none: the seat broke", StringComparison.Ordinal));
        Assert.Contains($"\n  Shop 1.3.0 · sin fecha\n  ███████████████░░░░░ 75%\n  Falta: {named} (#41, en curso)\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains(">Milestones en marcha</div>", mail.Html, StringComparison.Ordinal);
    }

    static async Task<JobOutcome> Run(WorkerOptions worker, IMailSender? mail)
    {
        var o = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }], Workers = { ["standup"] = worker } };
        var repo = new GitHubRepository(null!, o.Repositories[0], o.Names(), "t");
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Workspace>(), new NoAgent(), o, [],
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
