// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using System.Security.Cryptography;
using System.Text;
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

    [Fact]
    public void TheOpenMilestonesAreReadPerProductWithWhatEachStillHoldsAsThePlanReadsIt()
    {
        var plan = Board();

        var read = Milestones(plan);

        Assert.Equal(["Admin", "Clinic", "Shop"], read.Products.Select(p => p.Name));
        Assert.Empty(read.Products[0].Versions);
        var astray = Assert.Single(read.Products[0].Loose);
        Assert.Equal((10, false), (astray.Release.Number, astray.Preview));
        Assert.Equal(Assert.Single(plan.Notes, n => n.StartsWith("release #10 ", StringComparison.Ordinal)), Assert.Single(astray.Held));
        Assert.Contains("reads as no version of Admin", astray.Held[0], StringComparison.Ordinal);
        var late = Assert.Single(read.Products[1].Versions);
        Assert.Equal(("2.0.0", 2, 2, 8, "In-Progress"), (late.Name, late.Done, late.Total, late.Release!.Number, late.Release.Note));
        Assert.Equal([$"en sus manos — {StandupJob.Nobody}"], late.Held);
        Assert.Empty(late.Missing);
        Assert.Equal(["1.3.0", "1.4.0"], read.Products[2].Versions.Select(v => v.Name));
        var waits = read.Products[2].Versions[0];
        Assert.Equal((8, 11, 7, "Ready"), (waits.Done, waits.Total, waits.Release!.Number, waits.Release.Note));
        Assert.Equal(["#42 espera un ruling"], waits.Held);
        Assert.Equal(StandupJob.OnCourse, waits.Course);
        Assert.Equal([(42, "Ready · espera un ruling"), (45, "Ready"), (41, "In-Progress"), (43, "Merged")], waits.Missing.Select(s => (s.Number, s.Note)));
        Assert.Equal(Link(45), waits.Missing[1].Link);
        var bare = read.Products[2].Versions[1];
        Assert.Equal((0, 1, false), (bare.Done, bare.Total, bare.Published));
        Assert.Null(bare.Release);
        Assert.Equal([46], bare.Missing.Select(s => s.Number));
        Assert.Empty(bare.Held);
        Assert.Equal("después de 1.3.0", bare.Course);
        var preview = Assert.Single(read.Products[2].Loose);
        Assert.Equal((9, true), (preview.Release.Number, preview.Preview));
        Assert.Empty(preview.Held);
        Assert.Equal(StandupJob.Ready, preview.Course);
        Assert.Equal([(Sprint, 8, 9), ("1.0", 3, 4)], read.Others.Select(o => (o.Name, o.Done, o.Total)));
        Assert.Equal(5, read.Count);
    }

    // The stamp of a cut already made, left open: with nothing open in it it is not said; with a story
    // still walked it is, as published and with no issue to ask for.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOpenMilestoneOfAVersionAlreadyPublishedIsSaidOnlyWhileItHoldsAnOpenStory(bool walking)
    {
        var board = new Fixture().Tagged("shop/v1.2.0").Planned("shop/v1.2");
        if (walking) board.Story(51, "QA", "area:shop").Wears(51, "shop/v1.2");

        var read = Milestones(Planned(board, ("shop/v1.2", null, 6)));

        if (!walking)
        {
            Assert.Empty(read.Products);
            Assert.Equal(0, read.Count);
            return;
        }

        var stamp = Assert.Single(Assert.Single(read.Products).Versions);
        Assert.Equal(("1.2.0", 6, 6, true), (stamp.Name, stamp.Done, stamp.Total, stamp.Published));
        Assert.Null(stamp.Release);
        var mail = StandupJob.Render(Facts() with { Milestones = read }, Art, "dev1", logo: false);
        Assert.Contains("    1.2.0 · 6 de 6 mergeadas · sin fecha\n      versión ya publicada\n      Abiertas: 1\n        #51 story 51 [QA]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains(">versión ya publicada</span>", mail.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTextSaysEachMilestoneAfterTheAndonAndBeforeWhoOwesWhat()
    {
        var plan = Board();
        var astray = Assert.Single(plan.Notes, n => n.StartsWith("release #10 ", StringComparison.Ordinal));

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(plan) }, Art, "dev1", logo: false);

        Assert.Contains($"""

            Andon vacío: ninguna release está frenada.

            Milestones: 5
              Admin
                release #10 Admin, by sprint [Ready] · frenada: {astray}
              Clinic
                2.0.0 · 2 de 2 mergeadas · 02/12, atrasado 2 días
                  release #8 [In-Progress] · frenada: en sus manos — Sin dueño
              Shop
                1.3.0 · 8 de 11 mergeadas · 07/12, faltan 3 días
                  release #7 [Ready] · frenada: #42 espera un ruling
                  Abiertas: 4
                    #42 a <price> & its tax [Ready · espera un ruling]
                    #45 story 45 [Ready]
                    #41 story 41 [In-Progress]
                    #43 story 43 [Merged]
                1.4.0 · 0 de 1 mergeadas · sin fecha
                  abierta, se sigue llenando · 0 mergeadas, falta 1 · después de 1.3.0
                  Abiertas: 1
                    #46 story 46 [Backlog]
                preview #9 Shop <as it is> [Ready] · lista para salir
              Otros
                Sprint <12> & co · 8 de 9 cerradas · sin fecha
                1.0 · 3 de 4 cerradas · 04/12, hoy

            Quién debe qué: 2

            """.ReplaceLineEndings("\n"), mail.Text, StringComparison.Ordinal);
        Assert.Equal("Standup 2026-12-04: 9 Closed, 5 In-Progress/Review, 2 retenidas, 1 versiones", mail.Subject);
    }

    [Fact]
    public void TheHtmlLinksEachReleaseAndStoryOfAMilestoneAndEscapesEveryName()
    {
        var plan = Board();

        var html = StandupJob.Render(Facts() with { Milestones = Milestones(plan) }, Art, "dev1", logo: false).Html;

        var section = html[html.IndexOf(">Milestones <", StringComparison.Ordinal)..html.IndexOf(">Quién debe qué <", StringComparison.Ordinal)];
        Assert.True(html.IndexOf("Andon vacío", StringComparison.Ordinal) < html.IndexOf(">Milestones <", StringComparison.Ordinal));
        Assert.Contains("· 5</span>", section, StringComparison.Ordinal);
        Assert.Contains(">Admin</div>", section, StringComparison.Ordinal);
        Assert.Contains(">1.3.0</b> <span style=\"color:#5c6470\">· 8 de 11 mergeadas</span>", section, StringComparison.Ordinal);
        Assert.Contains("width:72%", section, StringComparison.Ordinal);
        Assert.Contains(">07/12, faltan 3 días</span>", section, StringComparison.Ordinal);
        Assert.Contains("color:#d64545;font-size:11px;margin-left:6px;white-space:nowrap\">02/12, atrasado 2 días</span>", section, StringComparison.Ordinal);
        Assert.Contains("color:#c27c0e;font-size:11px;margin-left:6px;white-space:nowrap\">04/12, hoy</span>", section, StringComparison.Ordinal);
        Assert.Contains("release <a href=\"https://board.example/7\"", section, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#c27c0e\">· frenada: #42 espera un ruling</span>", section, StringComparison.Ordinal);
        Assert.Contains("· frenada: en sus manos — Sin dueño</span>", section, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://board.example/42\"", section, StringComparison.Ordinal);
        Assert.Contains("a &lt;price&gt; &amp; its tax", section, StringComparison.Ordinal);
        Assert.Contains(">Ready · espera un ruling</span>", section, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#5c6470\">abierta, se sigue llenando · 0 mergeadas, falta 1 · después de 1.3.0</span>", section, StringComparison.Ordinal);
        Assert.Contains("preview <a href=\"https://board.example/9\"", section, StringComparison.Ordinal);
        Assert.Contains("Shop &lt;as it is&gt;", section, StringComparison.Ordinal);
        Assert.Contains("<span style=\"color:#1f9d55\">· lista para salir</span>", section, StringComparison.Ordinal);
        Assert.Contains("its milestone `Sprint &lt;12&gt; &amp; co` reads as no version of Admin", section, StringComparison.Ordinal);
        Assert.Contains(">Otros</div>", section, StringComparison.Ordinal);
        Assert.Contains("Sprint &lt;12&gt; &amp; co <span", section, StringComparison.Ordinal);
        Assert.DoesNotContain("<12>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<price>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<as it is>", html, StringComparison.Ordinal);
    }

    // A preview takes its turn as a version does, and says whose it waits for.
    [Fact]
    public void APreviewThatWaitsItsTurnSaysBehindWhichRelease()
    {
        var board = new Fixture().Story(9, "Ready", "release,area:shop", title: "Shop as it is")
            .Story(8, "In-Progress", "release,area:clinic", title: "Release clinic/v2.0").Wears(8, "clinic/v2.0");

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(Planned(board)) }, Art, "dev1", logo: false);

        Assert.Contains("    preview #9 Shop as it is [Ready] · lista para salir, espera su turno detrás de #8\n", mail.Text, StringComparison.Ordinal);
    }

    // Where a release stands. Its cut waiting only for stories of its own scope is its course, whatever
    // blocks one of them inside it; what stops it is beyond them — a blocker of the release or of a story
    // from outside the scope, a story still to land that is held — and with nothing to wait for it is
    // ready, or still to arm. Behind an earlier version of its product it is in its turn. In its cut and
    // waiting for a story, it gave the fleet's turn up.
    [Theory]
    [InlineData("building", "release #7 [Ready] · en curso", "#00a5ff")]
    [InlineData("unarmed and building", "release #7 [Backlog] · en curso", "#00a5ff")]
    [InlineData("blocked inside", "release #7 [Ready] · en curso", "#00a5ff")]
    [InlineData("landed", "release #7 [Ready] · lista para salir", "#1f9d55")]
    [InlineData("landed and held", "release #7 [Ready] · lista para salir", "#1f9d55")]
    [InlineData("unarmed", "release #7 [Backlog] · falta armarla", "#c27c0e")]
    [InlineData("release blocked outside", "release #7 [Ready] · frenada: espera #99", "#c27c0e")]
    [InlineData("story blocked outside", "release #7 [Ready] · frenada: #42 espera #99", "#c27c0e")]
    [InlineData("three held", "release #7 [Ready] · frenada: #41 espera un ruling; #42 en sus manos; y 1 más", "#c27c0e")]
    [InlineData("earlier", "release #9 [Ready] · después de 1.3.0", "#00a5ff")]
    [InlineData("earlier and building", "release #9 [Ready] · después de 1.3.0", "#00a5ff")]
    [InlineData("earlier and held", "release #9 [Ready] · frenada: #46 espera un ruling", "#c27c0e")]
    [InlineData("cutting", "release #7 [In-Progress] · saliendo", "#00a5ff")]
    [InlineData("gave the turn up", "release #7 [In-Progress] · cedió el turno", "#c27c0e")]
    [InlineData("another cuts", "release #7 [Ready] · lista para salir, espera su turno detrás de #8", "#00a5ff")]
    [InlineData("published", "release #7 [QA] · en test", "#00a5ff")]
    [InlineData("published and returned", "release #7 [QA] · en test", "#00a5ff")]
    public void AReleaseIsOnCourseWhileItWaitsOnlyForItsOwnStoriesAndHeldByWhatIsBeyondThem(string state, string said, string color)
    {
        var stage = state.StartsWith("unarmed", StringComparison.Ordinal) ? "Backlog" : state is "cutting" or "gave the turn up" ? "In-Progress" : state.StartsWith("published", StringComparison.Ordinal) ? "QA" : "Ready";
        var board = new Fixture().Story(7, stage, "release,area:shop", title: "Release shop/v1.3",
            blockers: state == "release blocked outside" ? [99] : null).Wears(7, "shop/v1.3");
        _ = state switch
        {
            "building" or "unarmed and building" or "release blocked outside" or "gave the turn up" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3"),
            "blocked inside" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,blocked", blockers: [41]).Wears(42, "shop/v1.3"),
            "landed" or "unarmed" or "cutting" => board.Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3"),
            "another cuts" => board.Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3").Story(8, "In-Progress", "release,area:clinic", title: "Release clinic/v2.0", quiet: TimeSpan.FromMinutes(5)).Wears(8, "clinic/v2.0"),
            "published" => board.Story(41, "QA", "area:shop").Wears(41, "shop/v1.3").ReleasePublished(7),
            "published and returned" => board.Story(41, "Ready", "area:shop").Wears(41, "shop/v1.3").ReleasePublished(7),
            "landed and held" => board.Story(41, "QA", "area:shop,unwalkable").Wears(41, "shop/v1.3"),
            "story blocked outside" => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,blocked", blockers: [41, 99]).Wears(42, "shop/v1.3"),
            "three held" => board.Story(41, "Ready", "area:shop,ruling").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,hand").Wears(42, "shop/v1.3")
                .Story(43, "Ready", "area:shop,stalled").Wears(43, "shop/v1.3"),
            _ => board.Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3").Story(9, "Ready", "release,area:shop", title: "Release shop/v1.4").Wears(9, "shop/v1.4")
                .Story(46, state == "earlier" ? "Merged" : "Ready", state == "earlier and held" ? "area:shop,ruling" : "area:shop").Wears(46, "shop/v1.4"),
        };

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(Planned(board)) }, Art, "dev1", logo: false);

        Assert.Contains($"      {said}\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains($"<span style=\"color:{color}\">· {said[(said.IndexOf('·') + 2)..]}</span>", mail.Html, StringComparison.Ordinal);
    }

    // Nobody created its release issue: the version is open and still being filled, and the mail says what
    // is done, what is left and what holds its stories — never that a release nobody asked for is braked.
    [Fact]
    public void AVersionWithNoReleaseIssueIsOpenAndStillBeingFilledAndNeverBraked()
    {
        var board = new Fixture().Story(41, "Merged", "area:shop").Wears(41, "shop/v1.3").Story(42, "Ready", "area:shop,ruling").Wears(42, "shop/v1.3");

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(Planned(board, ("shop/v1.3", null, 3))) }, Art, "dev1", logo: false);

        Assert.Contains("    1.3.0 · 2 de 3 mergeadas · sin fecha\n      abierta, se sigue llenando · 2 mergeadas, falta 1 · #42 espera un ruling\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains(">abierta, se sigue llenando · 2 mergeadas, falta 1 · #42 espera un ruling</span>", mail.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("frenada:", mail.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("frenada:", mail.Html, StringComparison.Ordinal);
    }

    // A release with a build out is said where the build is and never as published: waiting for its ring, being walked
    // there, walked, or held — by its own hold, with its build when that is the ring's, or by a story still to walk.
    [Theory]
    [InlineData("built", "release #7 [In-Progress] · 1.3.0-rc.1 espera su ring", "#00a5ff")]
    [InlineData("up", "release #7 [In-Progress] · probando 1.3.0-rc.1 en su ring", "#00a5ff")]
    [InlineData("ring of the build before", "release #7 [In-Progress] · 1.3.0-rc.1 espera su ring", "#00a5ff")]
    [InlineData("found", "release #7 [In-Progress] · probando 1.3.0-rc.1 en su ring", "#00a5ff")]
    [InlineData("ring failed", "release #7 [In-Progress] · frenada: en sus manos — Sin dueño; 1.3.0-rc.1 sin ring", "#c27c0e")]
    [InlineData("a hand's", "release #7 [In-Progress] · frenada: en sus manos — Sin dueño", "#c27c0e")]
    [InlineData("story held", "release #7 [In-Progress] · frenada: #41 QA no puede probarla", "#c27c0e")]
    [InlineData("walked", "release #7 [In-Progress] · 1.3.0-rc.1 probada, saliendo", "#00a5ff")]
    [InlineData("one more", "release #7 [In-Progress] · 1.3.0-rc.1 probada, falta el próximo build", "#00a5ff")]
    [InlineData("on test", "release #7 [In-Progress] · probando 1.3.0-rc.1 en el ambiente de test", "#00a5ff")]
    [InlineData("waits for test", "release #7 [In-Progress] · 1.3.0-rc.1 espera el ambiente de test", "#00a5ff")]
    public void AReleaseWithABuildOutIsSaidWhereItsBuildIs(string state, string said, string color)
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
        var board = new Fixture().Story(7, "In-Progress", state is "ring failed" or "a hand's" ? "release,area:shop,hand" : "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3");
        if (state is not "walked") board.Story(41, state is "found" or "one more" ? "Ready" : "QA", state == "story held" ? "area:shop,unwalkable" : "area:shop").Wears(41, "shop/v1.3");
        var snapshot = board.Build() with { Runs = new Dictionary<int, ReleaseRun> { [7] = run } };
        var releases = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, ringed);
        // What the pass that keeps the rings adds to the plan's own notes.
        var notes = WorkerPlanner.Make(snapshot, SampleWorkers.Workers, ringed).Notes.Append(state == "waits for test" ? $"release #7 {ReleaseRings.TestTaken}, where release #6 is walked" : "release #7: its ring at `shop/v1.3.0-rc.1` waits");

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(new StandupPlan(releases, snapshot.Issues, [.. notes])) }, Art, "dev1", logo: false);

        Assert.Contains($"      {said}\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains($"<span style=\"color:{color}\">· {said[(said.IndexOf('·') + 2)..]}</span>", mail.Html, StringComparison.Ordinal);
    }

    // A version names the first stories it still holds and counts the rest, as every list of the mail.
    [Fact]
    public void AVersionNamesEightOfTheStoriesItStillHoldsAndCountsTheRest()
    {
        var board = new Fixture().Story(7, "Backlog", "release,area:shop").Wears(7, "shop/v1.3");
        foreach (var n in Enumerable.Range(60, 10)) board.Story(n, "Ready", "area:shop").Wears(n, "shop/v1.3");

        var mail = StandupJob.Render(Facts() with { Milestones = Milestones(Planned(board, ("shop/v1.3", null, 11))) }, Art, "dev1", logo: false);

        Assert.Contains("    1.3.0 · 0 de 10 mergeadas · sin fecha\n      release #7 [Backlog] · en curso\n      Abiertas: 10\n        #60 story 60 [Ready]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains("        #67 story 67 [Ready]\n        … y 2 más\n\nQuién debe qué", mail.Text, StringComparison.Ordinal);
        var section = mail.Html[mail.Html.IndexOf(">Milestones <", StringComparison.Ordinal)..mail.Html.IndexOf(">Quién debe qué <", StringComparison.Ordinal)];
        Assert.Contains("https://board.example/67", section, StringComparison.Ordinal);
        Assert.DoesNotContain("https://board.example/68", section, StringComparison.Ordinal);
        Assert.Contains("… y 2 más", section, StringComparison.Ordinal);
    }

    // How a version runs against its time, in the text and under its bar: ten points apart either way is
    // behind or ahead, past its date it is behind whatever landed, and with no date nothing is said.
    [Theory]
    [InlineData(20, 1, 20, "50% del tiempo, 5% mergeado: atrasado", "#d64545")]
    [InlineData(20, 8, 20, "50% del tiempo, 40% mergeado: atrasado", "#d64545")]
    [InlineData(20, 9, 20, "50% del tiempo, 45% mergeado: al día", "#5c6470")]
    [InlineData(20, 12, 20, "50% del tiempo, 60% mergeado: adelantado", "#1f9d55")]
    [InlineData(20, 20, 20, "50% del tiempo, 100% mergeado: completo", "#1f9d55")]
    [InlineData(20, 19, 5, "100% del tiempo, 95% mergeado: atrasado", "#d64545")]
    [InlineData(20, 1, null, null, null)]
    public void AVersionSaysHowItRunsAgainstItsTime(int stories, int landed, int? days, string? said, string? color)
    {
        // Opened ten days before now; its time ends with its due day in the mail's zone.
        var now = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero);
        var since = now.AddDays(-10);
        DateTimeOffset? due = days is { } d ? new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero).AddDays(d) : null;
        var board = new Fixture().Planned("shop/v1.3", due, since);
        foreach (var n in Enumerable.Range(1, stories)) board.Story(n, n <= landed ? "Merged" : "Ready", "area:shop").Wears(n, "shop/v1.3");

        var mail = StandupJob.Render(Facts() with { Now = now, Milestones = Milestones(Planned(board)) }, Art, "dev1", logo: false);

        if (said is null)
        {
            Assert.DoesNotContain("del tiempo", mail.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("del tiempo", mail.Html, StringComparison.Ordinal);
            return;
        }
        Assert.Contains($"\n      {said}\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains($"color:{color}\">{said}</div>", mail.Html, StringComparison.Ordinal);
    }

    // The day a milestone is due and today are both read in the mail's zone: half an hour to midnight in
    // Buenos Aires is already the next day in UTC.
    [Theory]
    [InlineData("2026-12-29T02:30:00Z", "America/Argentina/Buenos_Aires", "31/12, faltan 3 días", 3)]
    [InlineData("2026-12-29T02:30:00Z", "UTC", "31/12, faltan 2 días", 2)]
    [InlineData("2026-12-30T02:59:00Z", "America/Argentina/Buenos_Aires", "31/12, faltan 2 días", 2)]
    [InlineData("2026-12-30T03:00:00Z", "America/Argentina/Buenos_Aires", "31/12, falta 1 día", 1)]
    [InlineData("2026-12-31T03:00:00Z", "America/Argentina/Buenos_Aires", "31/12, hoy", 0)]
    [InlineData("2027-01-01T02:59:00Z", "America/Argentina/Buenos_Aires", "31/12, hoy", 0)]
    [InlineData("2027-01-01T03:00:00Z", "America/Argentina/Buenos_Aires", "31/12, atrasado 1 día", -1)]
    [InlineData("2027-01-03T12:00:00Z", "America/Argentina/Buenos_Aires", "31/12, atrasado 3 días", -3)]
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

    // Through the job: with a release label the mail carries the milestones of the loop's last plan and
    // counts no release issue among the stories being built; with none it reads no plan and says none.
    [Theory]
    [InlineData("release")]
    [InlineData(null)]
    public async Task TheJobMailsTheMilestonesOfTheLastPlanOnlyWhereAnIssueIsARelease(string? label)
    {
        var o = new HarnessOptions
        {
            Machine = "box",
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Board = { ReleaseLabel = label },
            Products = SampleWorkers.Options.Products,
            Workers = { ["standup"] = new WorkerOptions { Type = "Standup", To = ["a@example.com"] } },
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
        var ctx = new JobContext(board, new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Lanes.Workspace>(), new NoAgent(), o, [],
            NullLoggerFactory.Instance, new BuildLeases(1)) { Mail = outbox };
        var asked = 0;
        var plan = Planned(new Fixture().Story(7, "In-Progress", "release,area:shop", title: "Release shop/v1.3").Wears(7, "shop/v1.3").Story(41, "In-Progress", "area:shop").Wears(41, "shop/v1.3"),
            ("shop/v1.3", null, 5));
        var log = Path.GetTempFileName();

        JobOutcome outcome;
        try
        {
            outcome = await new StandupJob(new WorkItem(WorkKind.Standup, null, null, "standup", "due", Worker: "standup"), ctx, () => [], () =>
            {
                asked++;
                return plan;
            }).Run(0, log, CancellationToken.None);
        }
        finally
        {
            File.Delete(log);
        }

        Assert.False(outcome.Failed, outcome.Summary);
        var mail = Assert.Single(outbox.Sent);
        Assert.Equal([Context], marked);
        if (label is null)
        {
            Assert.Equal(0, asked);
            Assert.Contains(" · In-Progress 2 · ", mail.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Milestones", mail.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Milestones", mail.Html, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(1, asked);
        Assert.Contains(" · In-Progress 1 · ", mail.Text, StringComparison.Ordinal);
        Assert.Contains(", 1 In-Progress/Review, ", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("\nMilestones: 1\n  Shop\n    1.3.0 · 3 de 4 mergeadas · sin fecha\n      release #7 [In-Progress] · ", mail.Text, StringComparison.Ordinal);
        Assert.Contains("      Abiertas: 1\n        #41 story 41 [In-Progress]\n", mail.Text, StringComparison.Ordinal);
        Assert.Contains(">Milestones <", mail.Html, StringComparison.Ordinal);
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
