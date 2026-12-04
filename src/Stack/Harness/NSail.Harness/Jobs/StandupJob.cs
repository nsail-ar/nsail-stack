// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Mailing;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A Standup worker's mail: what closed since its last mail, what is being worked, what is held and
// who it waits for, what the queue holds next, the release andon and the releases published — read
// from the board, the repository and the loop's last plan, written to the worker's To through
// Harness:Mail as text and HTML. One harness sends it per firing (its lock, then its mark on main's
// head). No agent runs: it reads and says.
public sealed partial class StandupJob(WorkItem item, JobContext ctx, Func<IReadOnlyList<Andon>> andon) : IJob
{
    // The most stories a list names, and a holder's group; past that it says how many more.
    const int ListMax = 8;
    const int GroupMax = 5;

    internal const string Crew = "Otra historia (la tripulación)";
    internal const string Nobody = "Sin dueño";
    internal const string LogoId = "logo";

    static readonly string[] Holds = [Labels.Ruling, Labels.Blocked, Labels.Stalled, Labels.Unwalkable, Labels.Hand];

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
        var context = Markers.StandupContext(name);
        var marks = await ctx.Repo.Statuses(ct: ct);
        var fired = w.When.Schedule is { } schedule ? Conditions.LastFiring(schedule, now) : null;
        // The plan may be older than another harness's mail of this firing, sent since: read again under the lock.
        if (fired is not null && !HarnessLoop.StandupDue(marks, name, fired))
        {
            return new JobOutcome("this firing's standup was already sent", Idle: true);
        }

        var since = StatusMark.LastAt(marks, context) ?? now.AddDays(-1);
        var facts = await Read(since, now, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(w.When.Schedule?.TimeZone ?? "UTC");
        var logo = ctx.Options.Mail.Logo is { Length: > 0 } path ? Path.GetFullPath(path, AppContext.BaseDirectory) : null;
        var rendered = Render(facts, zone, ctx.Options.Machine, logo is not null && File.Exists(logo));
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
        return new JobOutcome($"standup sent: {facts.Closed.Count} closed, {facts.Working.Count} in progress, {facts.Released.Count} release(s)");
    }

    async Task<StandupFacts> Read(DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var board = ctx.Board;
        var closed = new List<StandupStory>();
        foreach (var (number, _) in (await board.ClosedSince(since, ct)).OrderBy(c => c.Number))
        {
            closed.Add(new StandupStory(number, (await board.Story(number, ct)).Title, "", board.Link(number)));
        }

        var open = (await board.Stories(ct)).Where(i => i.Stage != Stages.Closed).OrderBy(i => i.Number).ToList();
        StandupStory Of(Issue i)
        {
            return new StandupStory(i.Number, i.Title, Area(i), board.Link(i.Number));
        }

        bool Held(Issue i)
        {
            return Holds.Any(i.Has);
        }

        var releases = await ctx.Repo.Releases(ct);
        return new StandupFacts(
            since,
            now,
            closed,
            open.Where(i => i.Stage is Stages.InProgress or Stages.Review && !Held(i)).Select(Of).ToList(),
            open.Where(i => i.Stage is Stages.Merged or Stages.Released or Stages.Qa && !Held(i)).Select(Of).ToList(),
            HoldersOf(open.Where(Held).ToList(), ctx.Options.People, board.Link),
            open.Where(i => i.Stage == Stages.Ready && !Held(i)).OrderByDescending(i => i.Has(Labels.P1)).ThenBy(i => i.Number)
                .Select(i => Of(i) with { Note = i.Has(Labels.P1) ? Labels.P1 : Area(i) }).ToList(),
            releases.Where(r => r.PublishedAt >= since).OrderBy(r => r.PublishedAt).ToList(),
            releases.GroupBy(r => ProductOf(r.Tag)).Select(g => g.MaxBy(r => r.PublishedAt)!).OrderBy(r => r.Tag, StringComparer.Ordinal).ToList(),
            andon());
    }

    // The held stories by who can free them: the people they are assigned to (by name where People
    // knows the login), the crew for one that waits only on other open stories, and nobody for the rest.
    // People first, the most held first; the crew, then nobody, last.
    internal static IReadOnlyList<StandupHolder> HoldersOf(IReadOnlyList<Issue> held, IReadOnlyDictionary<string, string> people, Func<int, Uri?> link)
    {
        var groups = new Dictionary<string, List<StandupStory>>();
        foreach (var i in held)
        {
            var hold = Holds.First(i.Has);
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

    // A story's title without the reference and the commit type it may open with (`acme#12: fix(x): `).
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
        var subject = $"Standup {day:yyyy-MM-dd}: {f.Closed.Count} cerradas, {f.Working.Count} en curso, {held} trabadas, {f.Released.Count} versiones";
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

    static string Text(StandupFacts f, string span, string andon, string machine, Func<DateTimeOffset, string> stamp)
    {
        var b = new StringBuilder();
        b.Append(CultureInfo.InvariantCulture, $"{span}\n\n{andon}\n");
        void List(string title, IReadOnlyList<StandupStory> stories, int max)
        {
            b.Append(CultureInfo.InvariantCulture, $"\n{title}: {stories.Count}\n");
            foreach (var s in stories.Take(max))
            {
                b.Append(CultureInfo.InvariantCulture, $"  #{s.Number} {Plain(s.Title)}{(s.Note.Length > 0 ? $" [{s.Note}]" : "")}\n");
            }

            if (stories.Count > max) b.Append(CultureInfo.InvariantCulture, $"  … y {stories.Count - max} más\n");
        }

        List("Hecho", f.Closed, ListMax);
        List("En curso", f.Working, ListMax);
        List("Hecho, esperando su release o QA", f.Shipping, ListMax);
        b.Append(CultureInfo.InvariantCulture, $"\nTrabado, por quién lo destraba: {f.Holders.Sum(h => h.Stories.Count)}\n");
        foreach (var h in f.Holders)
        {
            List($"  {h.Owner}", h.Stories, GroupMax);
        }

        List("Lo que sigue (p1 primero)", f.Next, ListMax);
        b.Append("\nVersiones vigentes\n");
        foreach (var r in f.Latest)
        {
            b.Append(CultureInfo.InvariantCulture, $"  {r.Tag}  ({stamp(r.PublishedAt)}){(r.PublishedAt >= f.Since ? "  nueva" : "")}\n");
        }

        b.Append(CultureInfo.InvariantCulture, $"{f.Released.Count} versiones publicadas en el período.\n\n— el Harness, desde {machine}\n");
        return b.ToString();
    }

    const string Ink = "#1d2430", Soft = "#5c6470", Line = "#e6e9ee", Brand = "#00a5ff", Ok = "#1f9d55", Bad = "#d64545", Warn = "#c27c0e";

    static string Html(StandupFacts f, string span, string andon, string machine, bool logo, Func<DateTimeOffset, string> stamp, string day)
    {
        static string E(string s)
        {
            // Only what HTML reads as markup: the text stays UTF-8 as written.
            return s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);
        }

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

        static string Section(string title, IReadOnlyList<StandupStory> stories, string accent, string chipColor = Soft)
        {
            return $"<tr><td style=\"padding:22px 28px 0\">{Heading(title, stories.Count, accent)}<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">{string.Concat(stories.Take(ListMax).Select(s => Row(s, chipColor)))}{More(stories.Count, ListMax)}</table></td></tr>";
        }

        static string Kpi(int n, string label, string color)
        {
            return $"<td align=\"center\" style=\"padding:14px 6px;background:#fff;border:1px solid {Line};border-radius:8px\"><div style=\"font-size:26px;font-weight:700;color:{color}\">{n}</div><div style=\"font-size:12px;color:{Soft}\">{E(label)}</div></td>";
        }

        var held = f.Holders.Sum(h => h.Stories.Count);
        var holders = string.Concat(f.Holders.Select(h =>
            $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin-top:12px\"><tr><td style=\"font-size:14px;font-weight:700;color:{(h.Owner == Nobody ? Bad : Ink)};padding-bottom:4px\">{E(h.Owner)} <span style=\"font-weight:400;color:{Soft}\">· {h.Stories.Count}</span></td></tr>{string.Concat(h.Stories.Take(GroupMax).Select(s => Row(s, Warn)))}{More(h.Stories.Count, GroupMax)}</table>"));
        var versions = string.Concat(f.Latest.Select(r =>
        {
            var at = r.Tag.IndexOf('/', StringComparison.Ordinal);
            var (product, version) = at < 0 ? (r.Tag, "") : (r.Tag[..at], r.Tag[(at + 1)..]);
            return $"<tr><td style=\"padding:6px 0;border-top:1px solid {Line};font-weight:600\">{E(product)}</td><td style=\"padding:6px 0;border-top:1px solid {Line};font-family:Consolas,monospace\">{E(version)}{(r.PublishedAt >= f.Since ? Chip("nueva", Ok) : "")}</td><td align=\"right\" style=\"padding:6px 0;border-top:1px solid {Line};color:{Soft}\">{stamp(r.PublishedAt)}</td></tr>";
        }));
        var (andonBg, andonInk) = f.Andon.Count == 0 ? ("#ecf8f1", Ok) : ("#fdecec", Bad);

        return $"""
            <!DOCTYPE html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Standup</title></head>
            <body style="margin:0;padding:0;background:#f4f6f9;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif">
            <div style="display:none;max-height:0;overflow:hidden">{f.Closed.Count} cerradas, {f.Working.Count} en curso, {held} trabadas, {f.Released.Count} versiones.</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f6f9"><tr><td align="center" style="padding:24px 12px">
            <table role="presentation" width="640" cellpadding="0" cellspacing="0" style="max-width:640px;width:100%;background:#fff;border-radius:12px;overflow:hidden;border:1px solid {Line}">
              <tr><td style="padding:22px 28px;border-bottom:1px solid {Line}"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
                {(logo ? $"<td width=\"64\"><img src=\"cid:{LogoId}\" width=\"56\" alt=\"\" style=\"display:block\"></td>" : "")}
                <td style="padding-left:{(logo ? 12 : 0)}px"><div style="font-size:20px;font-weight:700;color:{Ink}">Standup</div><div style="font-size:13px;color:{Soft}">{E(day)} · {E(span)}</div></td>
              </tr></table></td></tr>
              <tr><td style="padding:20px 22px 4px"><table role="presentation" width="100%" cellpadding="0" cellspacing="6"><tr>{Kpi(f.Closed.Count, "cerradas", Ok)}{Kpi(f.Working.Count, "en curso", Brand)}{Kpi(held, "trabadas", Warn)}{Kpi(f.Released.Count, "versiones", Ink)}</tr></table></td></tr>
              <tr><td style="padding:14px 28px 0"><div style="padding:10px 14px;border-radius:8px;background:{andonBg};color:{andonInk};font-size:14px">{E(andon)}</div></td></tr>
              {Section("Hecho", f.Closed, Ok)}
              {Section("En curso", f.Working, Brand)}
              {Section("Hecho, esperando su release o QA", f.Shipping, Soft)}
              <tr><td style="padding:22px 28px 0">{Heading("Trabado: quién lo destraba", held, Warn)}{holders}</td></tr>
              {Section("Lo que sigue (p1 primero)", f.Next, Ink, Bad)}
              <tr><td style="padding:22px 28px 0">{Heading("Versiones vigentes", f.Latest.Count, Ink)}
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="font-size:14px;color:{Ink}">{versions}</table>
                <div style="font-size:12px;color:{Soft};padding-top:6px">{f.Released.Count} versiones publicadas en el período.</div></td></tr>
              <tr><td style="padding:26px 28px 24px;font-size:12px;color:{Soft}">Cada número abre su historia.<br>— el Harness, desde {E(machine)}</td></tr>
            </table></td></tr></table></body></html>
            """;
    }
}

internal sealed record StandupStory(int Number, string Title, string Note, Uri? Link = null);

internal sealed record StandupHolder(string Owner, IReadOnlyList<StandupStory> Stories);

internal sealed record StandupMail(string Subject, string Text, string Html);

internal sealed record StandupFacts(
    DateTimeOffset Since,
    DateTimeOffset Now,
    IReadOnlyList<StandupStory> Closed,
    IReadOnlyList<StandupStory> Working,
    IReadOnlyList<StandupStory> Shipping,
    IReadOnlyList<StandupHolder> Holders,
    IReadOnlyList<StandupStory> Next,
    IReadOnlyList<Release> Released,
    IReadOnlyList<Release> Latest,
    IReadOnlyList<Andon> Andon);
