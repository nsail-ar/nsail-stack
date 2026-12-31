// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Dates;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Mailing;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A Standup worker's mail, read from the board, the repository and the loop's last plan, and written to the
// worker's To through Harness:Mail as text and HTML. Where an issue is a release it is the milestones'
// (StandupJob.Milestones). Anywhere else, in the order it is read: the board (each column's stories, then each
// hold's), who owes what (the held stories by who can free them), each product's newest release and whether
// one went out since its last mail (and, where one did not, the release andon that holds it), what each
// release since carried (the stories its notes name), and what the queue holds next. One harness sends it per
// firing (its lock, then its mark on main's head). No agent decides what it says: the worker's Seat, where it
// has one, only gives the stories of the milestones their short names.
// `planned`: the releases as the loop's last plan read them; null, or answering null, where no issue is a release.
public sealed partial class StandupJob(WorkItem item, JobContext ctx, Func<IReadOnlyList<Andon>> andon, Func<StandupPlan?>? planned = null) : IJob
{
    // The most stories a list names, and a holder's group; past that it says how many more.
    const int ListMax = 8;
    const int GroupMax = 5;

    internal const string Crew = "Otra historia (la tripulación)";
    internal const string Nobody = "Sin dueño";
    internal const string OnCourse = "en curso";
    internal const string Ready = "lista para salir";
    internal const string Unarmed = "falta armarla";
    internal const string Leaving = "saliendo";
    internal const string Yielded = "cedió el turno";
    internal const string InTest = "en test";
    internal const string LogoId = "logo";

    static readonly Dictionary<string, string> Why = new()
    {
        [Labels.Ruling] = "espera un ruling",
        [Labels.Blocked] = "bloqueada",
        [Labels.Stalled] = "trabada",
        [Labels.Unwalkable] = "QA no puede probarla",
        [Labels.Hand] = "en sus manos",
    };

    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var name = Item.Worker!;
        var w = ctx.Options.Workers[name];
        if (w.To.Count == 0) return new JobOutcome($"standup {name} names no one in To", Failed: true);
        if (ctx.Mail is not { } sender) return new JobOutcome("the host registers no mail sender", Failed: true);

        var now = DateTimeOffset.UtcNow;
        var context = Markers.ScheduledContext(WorkKind.Standup, name);
        var marks = await ctx.Repo.Statuses(ct: ct);
        var fired = w.When.Schedule is { } schedule ? Conditions.LastFiring(schedule, now) : null;
        // The plan may be older than another harness's mail of this firing, sent since: read again under the lock.
        if (fired is not null && !HarnessLoop.ScheduledDue(marks, context, fired))
        {
            return new JobOutcome("this firing's standup was already sent", Idle: true);
        }

        var since = StatusMark.LastAt(marks, context) ?? now.AddDays(-1);
        var facts = await Read(since, now, ct);
        var zone = Zones.Find(w.When.Schedule?.TimeZone ?? "UTC");
        var logo = ctx.Options.Mail.Logo is { Length: > 0 } path ? Path.GetFullPath(path, AppContext.BaseDirectory) : null;
        var pictured = logo is not null && File.Exists(logo);
        var rendered = facts.Milestones is { } milestones
            ? Render(facts, milestones, await NamesOf(milestones, slot, logPath, ct), zone, ctx.Options.Machine, pictured)
            : Render(facts, zone, ctx.Options.Machine, pictured);
        await using (var file = new StreamWriter(logPath, append: true) { AutoFlush = true })
        {
            await file.WriteLineAsync($"== standup {name} to {w.To.Count} address(es)\n{rendered.Text}");
        }

        await sender.Send(new OutgoingMail(w.To, rendered.Subject, rendered.Text, rendered.Html)
        {
            Images = logo is null ? [] : [new MailImage(LogoId, logo)],
        }, ct);
        var head = await ctx.Repo.Head(ctx.Repo.DefaultBranch, ct);
        await ctx.Repo.SetStatus(head, context, "success", $"standup sent by {ctx.Options.Machine}", ct);
        return new JobOutcome($"standup sent: {facts.Closed} closed, {facts.Released.Count} release(s)");
    }

    async Task<StandupFacts> Read(DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var board = ctx.Board;
        var closed = (await board.ClosedSince(since, ct)).Count;
        var open = (await board.Stories(ct)).Where(i => i.Stage != Stages.Closed).OrderBy(i => i.Number).ToList();
        bool Held(Issue i)
        {
            return Labels.Held.Any(i.Has);
        }

        var label = string.IsNullOrWhiteSpace(ctx.Options.Board.ReleaseLabel) ? null : ctx.Options.Board.ReleaseLabel;
        var plan = label is null ? null : planned?.Invoke();
        var releases = (await ctx.Repo.Releases(ct)).ToList();
        // A product idle past the newest page still stands in the standup with its last release.
        foreach (var worker in ctx.Options.Workers.Values.Where(r => string.Equals(r.Type, "Release", StringComparison.OrdinalIgnoreCase)).Where(r => r.Product is not null && r.Repository is null && (r.Workflow is not null || r.Ships)))
        {
            var prefix = $"{worker.TagPrefixOf(worker.Product!)}v";
            if (releases.Any(r => r.Tag.StartsWith(prefix, StringComparison.Ordinal))) continue;
            if (await ctx.Repo.LatestRelease(prefix, ct) is { } idle) releases.Add(idle);
        }
        return new StandupFacts(
            since,
            now,
            // A release issue being cut is no story being built.
            Stages.Open.Select(s => (s, open.Count(i => i.Stage == s && !(Stages.Building(s) && ReleaseIssues.Is(i, label))))).ToList(),
            closed,
            Labels.Held.Select(h => (h, open.Count(i => i.Has(h)))).ToList(),
            HoldersOf(open.Where(Held).ToList(), ctx.Options.People, board.Link),
            releases.GroupBy(r => ProductOf(r.Tag)).Select(g => g.MaxBy(r => r.PublishedAt)!).OrderBy(r => r.Tag, StringComparer.Ordinal).ToList(),
            releases.Where(r => r.PublishedAt >= since).OrderBy(r => r.PublishedAt).Select(r => new StandupRelease(r, Carried(r.Notes, board.Link))).ToList(),
            open.Where(i => i.Stage == Stages.Ready && !Held(i)).OrderByDescending(i => i.Has(Labels.P1)).ThenBy(i => i.Number)
                .Select(i => new StandupStory(i.Number, i.Title, i.Has(Labels.P1) ? Labels.P1 : Area(i), board.Link(i.Number))).ToList(),
            andon())
        {
            Milestones = plan is null ? null : MilestonesOf(plan, label!, ReleaseIssues.Products(ctx.Options), ctx.Options.People, board.Link),
        };
    }

    // The held stories by who can free them: the people they are assigned to (by name where People
    // knows the login), the crew for one that waits only on other open stories, and nobody for the rest.
    // People first, the most held first; the crew, then nobody, last.
    internal static IReadOnlyList<StandupHolder> HoldersOf(IReadOnlyList<Issue> held, IReadOnlyDictionary<string, string> people, Func<int, Uri?> link)
    {
        var groups = new Dictionary<string, List<StandupStory>>();
        foreach (var i in held)
        {
            var hold = Labels.Held.First(i.Has);
            var waits = i.OpenBlockers.Count > 0 ? "espera " + string.Join(", ", i.OpenBlockers.Select(b => $"#{b}")) : null;
            var owner = i.Assignees.Count > 0 ? string.Join(", ", i.Assignees.Select(a => people.TryGetValue(a, out var n) ? n : a))
                : waits is not null ? Crew : Nobody;
            var story = new StandupStory(i.Number, i.Title, hold == Labels.Blocked && waits is not null ? waits : Why[hold], link(i.Number));
            if (!groups.TryGetValue(owner, out var list)) groups[owner] = list = [];
            list.Add(story);
        }

        return groups
            .OrderBy(g => g.Key == Nobody ? 2 : g.Key == Crew ? 1 : 0)
            .ThenByDescending(g => g.Value.Count)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new StandupHolder(g.Key, g.Value))
            .ToList();
    }

    // The stories a release's notes name: each change line opens with its story's reference (`* <repo>#<n>: fix(x): …`).
    internal static IReadOnlyList<StandupStory> Carried(string notes, Func<int, Uri?> link)
    {
        var carried = new List<StandupStory>();
        foreach (Match m in Change().Matches(notes))
        {
            if (!int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) continue;
            if (carried.All(c => c.Number != n)) carried.Add(new StandupStory(n, m.Groups["title"].Value.Trim(), "", link(n)));
        }

        return carried;
    }

    [GeneratedRegex(@"^\*\s+\S+#(?<n>\d+):\s*(?<title>.+?)(\s+by\s+@\S+)?(\s+in\s+\S+)?\s*$", RegexOptions.Multiline)]
    private static partial Regex Change();

    // The release andon that holds a product, by its name in either case.
    static Andon? Holding(IReadOnlyList<Andon> andon, string product)
    {
        return andon.FirstOrDefault(a => string.Equals(a.Product, product, StringComparison.OrdinalIgnoreCase));
    }

    static string Area(Issue i)
    {
        return i.Labels.Where(l => l.StartsWith("area:", StringComparison.Ordinal)).Select(l => l[5..]).Order(StringComparer.Ordinal).FirstOrDefault() ?? "";
    }

    // A release's tag names its product before the first slash (`web/1.4.0`); one with none is its own.
    static string ProductOf(string tag)
    {
        var at = tag.IndexOf('/', StringComparison.Ordinal);
        return at < 0 ? tag : tag[..at];
    }

    // A story's title without the reference and the commit type it may open with (`<repo>#<n>: fix(x): `).
    internal static string Plain(string title)
    {
        return CommitType().Replace(Reference().Replace(title, ""), "");
    }

    [GeneratedRegex(@"^\S+#\d+:\s*")]
    private static partial Regex Reference();

    [GeneratedRegex(@"^[a-z]+(\([^)]*\))?!?:\s*")]
    private static partial Regex CommitType();

    // The mail from what was read: pure, so a test reads exactly what is sent. The HTML carries the
    // logo only when the mail carries it (cid:logo).
    internal static StandupMail Render(StandupFacts f, TimeZoneInfo zone, string machine, bool logo)
    {
        string Stamp(DateTimeOffset at)
        {
            return TimeZoneInfo.ConvertTime(at, zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        }

        var held = f.Holders.Sum(h => h.Stories.Count);
        var day = TimeZoneInfo.ConvertTime(f.Now, zone);
        var building = f.Columns.Where(c => Stages.Building(c.Stage)).Sum(c => c.Count);
        var subject = $"Standup {day:yyyy-MM-dd}: {f.Closed} {Stages.Closed}, {building} {Stages.InProgress}/{Stages.Review}, {held} retenidas, {f.Released.Count} versiones";
        var span = $"Desde {Stamp(f.Since)} hasta {Stamp(f.Now)} ({zone.Id}).";
        var andon = f.Andon.Count == 0
            ? "Andon vacío: ninguna release está frenada."
            : "Andon: " + string.Join("; ", f.Andon.Select(a => $"{a.Product} frenada por #{a.Story}, {a.Waits}"));
        return new StandupMail(subject, Text(f, span, andon, machine, Stamp), Html(f, span, andon, machine, logo, Stamp, Day(day)));
    }

    static readonly string[] Days = ["Domingo", "Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado"];
    static readonly string[] Months = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    // Spelled here, not by a culture: a host may run with invariant globalization.
    static string Day(DateTimeOffset at)
    {
        return $"{Days[(int)at.DayOfWeek]} {at.Day} de {Months[at.Month - 1]}";
    }

    // A product's newest release: new in the period, or not out, held by its andon where one holds it.
    static (string Product, string Version, string Said, bool New) Version(Release r, StandupFacts f)
    {
        var product = ProductOf(r.Tag);
        var version = r.Tag.Length > product.Length ? r.Tag[(product.Length + 1)..] : "";
        if (r.PublishedAt >= f.Since) return (product, version, "salió", true);
        return (product, version, Holding(f.Andon, product) is { } a ? $"no salió: frenada por #{a.Story}" : "no salió", false);
    }

    static string Text(StandupFacts f, string span, string andon, string machine, Func<DateTimeOffset, string> stamp)
    {
        var b = new StringBuilder();
        b.Append(CultureInfo.InvariantCulture, $"{span}\n");
        b.Append(CultureInfo.InvariantCulture, $"\nBoard: {string.Join(" · ", f.Columns.Select(c => $"{c.Stage} {c.Count}"))} · {Stages.Closed} {f.Closed}\n");
        b.Append(CultureInfo.InvariantCulture, $"Retenidas: {string.Join(" · ", f.HoldCounts.Select(h => $"{h.Hold} {h.Count}"))} · versiones {f.Released.Count}\n");
        b.Append(CultureInfo.InvariantCulture, $"\n{andon}\n");
        void List(string title, IReadOnlyList<StandupStory> stories, int max)
        {
            b.Append(CultureInfo.InvariantCulture, $"\n{title}: {stories.Count}\n");
            foreach (var s in stories.Take(max))
            {
                b.Append(CultureInfo.InvariantCulture, $"  #{s.Number} {Plain(s.Title)}{(s.Note.Length > 0 ? $" [{s.Note}]" : "")}\n");
            }

            if (stories.Count > max) b.Append(CultureInfo.InvariantCulture, $"  … y {stories.Count - max} más\n");
        }

        b.Append(CultureInfo.InvariantCulture, $"\nQuién debe qué: {f.Holders.Sum(h => h.Stories.Count)}\n");
        foreach (var h in f.Holders)
        {
            List($"  {h.Owner}", h.Stories, GroupMax);
        }

        b.Append("\nVersiones\n");
        foreach (var r in f.Latest)
        {
            var v = Version(r, f);
            b.Append(CultureInfo.InvariantCulture, $"  {r.Tag}  ({stamp(r.PublishedAt)})  {v.Said}\n");
        }

        b.Append(CultureInfo.InvariantCulture, $"\nQué salió nuevo: {f.Released.Count} versiones\n");
        foreach (var r in f.Released)
        {
            List($"  {r.Release.Tag}", r.Stories, ListMax);
        }

        List("Qué sigue (p1 primero)", f.Next, ListMax);
        b.Append(CultureInfo.InvariantCulture, $"\n— el Harness, desde {machine}\n");
        return b.ToString();
    }

    const string Ink = "#1d2430", Soft = "#5c6470", Line = "#e6e9ee", Brand = "#00a5ff", Ok = "#1f9d55", Bad = "#d64545", Warn = "#c27c0e";

    static string E(string s)
    {
        // Only what HTML reads as markup: the text stays UTF-8 as written.
        return s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);
    }

    static string Html(StandupFacts f, string span, string andon, string machine, bool logo, Func<DateTimeOffset, string> stamp, string day)
    {
        static string Chip(string text, string color = Soft)
        {
            return text.Length == 0 ? "" : $"<span style=\"display:inline-block;padding:1px 8px;border-radius:10px;border:1px solid {Line};color:{color};font-size:11px;margin-left:6px;white-space:nowrap\">{E(text)}</span>";
        }

        static string Row(StandupStory s, string chipColor)
        {
            var number = s.Link is { } link
                ? $"<a href=\"{E(link.AbsoluteUri)}\" style=\"color:{Brand};text-decoration:none;font-weight:600\">#{s.Number}</a>"
                : $"<b style=\"color:{Brand}\">#{s.Number}</b>";
            return $"<tr><td style=\"padding:7px 0;border-top:1px solid {Line};font-size:14px;line-height:1.4;color:{Ink}\">{number}&nbsp; {E(Plain(s.Title))}{Chip(s.Note, chipColor)}</td></tr>";
        }

        static string More(int count, int max)
        {
            return count > max ? $"<tr><td style=\"padding:7px 0;border-top:1px solid {Line};font-size:13px;color:{Soft}\">… y {count - max} más</td></tr>" : "";
        }

        static string Heading(string title, int count, string accent)
        {
            return $"<div style=\"font-size:12px;letter-spacing:.08em;text-transform:uppercase;color:{Soft};font-weight:700;padding-bottom:6px;border-bottom:2px solid {accent}\">{E(title)} <span style=\"color:{accent}\">· {count}</span></div>";
        }

        static string Group(string title, IReadOnlyList<StandupStory> stories, int max, string titleColor, string chipColor)
        {
            return $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin-top:12px\"><tr><td style=\"font-size:14px;font-weight:700;color:{titleColor};padding-bottom:4px\">{E(title)} <span style=\"font-weight:400;color:{Soft}\">· {stories.Count}</span></td></tr>{string.Concat(stories.Take(max).Select(s => Row(s, chipColor)))}{More(stories.Count, max)}</table>";
        }

        // A board count: dimmed when nothing is there.
        static string Kpi(int n, string label, string color)
        {
            return $"<td align=\"center\" style=\"padding:10px 2px;background:#fff;border:1px solid {Line};border-radius:8px\"><div style=\"font-size:20px;font-weight:700;color:{(n == 0 ? Line : color)}\">{n}</div><div style=\"font-size:11px;color:{Soft};white-space:nowrap\">{E(label)}</div></td>";
        }

        static string Kpis(string title, IEnumerable<string> cells)
        {
            return $"<div style=\"font-size:11px;color:{Soft};padding:0 4px 2px\">{E(title)}</div><table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"4\" style=\"table-layout:fixed\"><tr>{string.Concat(cells)}</tr></table>";
        }

        var held = f.Holders.Sum(h => h.Stories.Count);
        var columns = Kpis("Board", f.Columns.Select(c => Kpi(c.Count, c.Stage, Stages.Building(c.Stage) ? Brand : Ink)).Append(Kpi(f.Closed, Stages.Closed, Ok)));
        var holds = Kpis("Retenidas", f.HoldCounts.Select(h => Kpi(h.Count, h.Hold, Warn)).Append(Kpi(f.Released.Count, "versiones", Ink)));
        var holders = string.Concat(f.Holders.Select(h => Group(h.Owner, h.Stories, GroupMax, h.Owner == Nobody ? Bad : Ink, Warn)));
        var versions = string.Concat(f.Latest.Select(r =>
        {
            var v = Version(r, f);
            return $"<tr><td style=\"padding:6px 0;border-top:1px solid {Line};font-weight:600\">{E(v.Product)}</td><td style=\"padding:6px 0;border-top:1px solid {Line};font-family:Consolas,monospace\">{E(v.Version)}{Chip(v.Said, v.New ? Ok : Holding(f.Andon, v.Product) is null ? Soft : Bad)}</td><td align=\"right\" style=\"padding:6px 0;border-top:1px solid {Line};color:{Soft}\">{stamp(r.PublishedAt)}</td></tr>";
        }));
        var carried = string.Concat(f.Released.Select(r => Group(r.Release.Tag, r.Stories, ListMax, Ink, Soft)));
        var next = $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">{string.Concat(f.Next.Take(ListMax).Select(s => Row(s, Bad)))}{More(f.Next.Count, ListMax)}</table>";
        var (andonBg, andonInk) = f.Andon.Count == 0 ? ("#ecf8f1", Ok) : ("#fdecec", Bad);

        return $"""
            <!DOCTYPE html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Standup</title></head>
            <body style="margin:0;padding:0;background:#f4f6f9;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif">
            <div style="display:none;max-height:0;overflow:hidden">{f.Closed} {Stages.Closed}, {held} retenidas, {f.Released.Count} versiones.</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f6f9"><tr><td align="center" style="padding:24px 12px">
            <table role="presentation" width="640" cellpadding="0" cellspacing="0" style="max-width:640px;width:100%;background:#fff;border-radius:12px;overflow:hidden;border:1px solid {Line}">
              <tr><td style="padding:22px 28px;border-bottom:1px solid {Line}"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
                {(logo ? $"<td width=\"64\"><img src=\"cid:{LogoId}\" width=\"56\" alt=\"\" style=\"display:block\"></td>" : "")}
                <td style="padding-left:{(logo ? 12 : 0)}px"><div style="font-size:20px;font-weight:700;color:{Ink}">Standup</div><div style="font-size:13px;color:{Soft}">{E(day)} · {E(span)}</div></td>
              </tr></table></td></tr>
              <tr><td style="padding:16px 20px 0">{columns}</td></tr>
              <tr><td style="padding:8px 20px 4px">{holds}</td></tr>
              <tr><td style="padding:14px 28px 0"><div style="padding:10px 14px;border-radius:8px;background:{andonBg};color:{andonInk};font-size:14px">{E(andon)}</div></td></tr>
              <tr><td style="padding:22px 28px 0">{Heading("Quién debe qué", held, Warn)}{holders}</td></tr>
              <tr><td style="padding:22px 28px 0">{Heading("Versiones", f.Latest.Count, Ink)}
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="font-size:14px;color:{Ink}">{versions}</table></td></tr>
              <tr><td style="padding:22px 28px 0">{Heading("Qué salió nuevo", f.Released.Count, Ok)}{carried}</td></tr>
              <tr><td style="padding:22px 28px 0">{Heading("Qué sigue (p1 primero)", f.Next.Count, Ink)}{next}</td></tr>
              <tr><td style="padding:26px 28px 24px;font-size:12px;color:{Soft}">Cada número abre su historia.<br>— el Harness, desde {E(machine)}</td></tr>
            </table></td></tr></table></body></html>
            """;
    }
}

internal sealed record StandupStory(int Number, string Title, string Note, Uri? Link = null);

internal sealed record StandupHolder(string Owner, IReadOnlyList<StandupStory> Stories);

internal sealed record StandupRelease(Release Release, IReadOnlyList<StandupStory> Stories);

internal sealed record StandupMail(string Subject, string Text, string Html);

// Columns: each open stage's stories, in the board's order; Closed: the stories closed in the period;
// HoldCounts: each hold's open stories (a story wearing two counts in both).
internal sealed record StandupFacts(
    DateTimeOffset Since,
    DateTimeOffset Now,
    IReadOnlyList<(string Stage, int Count)> Columns,
    int Closed,
    IReadOnlyList<(string Hold, int Count)> HoldCounts,
    IReadOnlyList<StandupHolder> Holders,
    IReadOnlyList<Release> Latest,
    IReadOnlyList<StandupRelease> Released,
    IReadOnlyList<StandupStory> Next,
    IReadOnlyList<Andon> Andon)
{
    // The open milestones, where an issue is a release; null where none is.
    public StandupMilestones? Milestones { get; init; }
}
