// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text;
using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A Standup worker's mail: what closed since the last day, what is being worked and what waits for a
// hand, what the queue holds next, every product's suite and the releases published — read from the
// board and the repository, written to the worker's To through Harness:Mail. One harness sends it per
// firing (its lock, then its mark on main's head). No agent runs: it reads and says.
public sealed class StandupJob(WorkItem item, JobContext ctx) : IJob
{
    // The most stories a list names; past that it says how many more.
    const int ListMax = 15;

    static readonly string[] Holds = [Labels.Ruling, Labels.Blocked, Labels.Stalled, Labels.Unwalkable];

    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var name = Item.Worker!;
        var w = ctx.Options.Workers[name];
        if (w.To.Count == 0) return new JobOutcome($"standup {name} names no one in To", Failed: true);
        if (ctx.Mail is not { } mail) return new JobOutcome("the host registers no mail sender", Failed: true);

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
        var facts = await Read(since, now, marks, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(w.When.Schedule?.TimeZone ?? "UTC");
        var (subject, body) = Render(facts, zone, ctx.Options.Machine);
        await using (var file = new StreamWriter(logPath, append: true) { AutoFlush = true })
        {
            await file.WriteLineAsync($"== standup {name} to {w.To.Count} address(es)\n{body}");
        }

        await mail.Send(w.To, subject, body, ct);
        var head = await ctx.Repo.Head(ctx.Repo.DefaultBranch, ct);
        await ctx.Repo.SetStatus(head, context, "success", $"standup sent by {ctx.Options.Machine}", ct);
        return new JobOutcome($"standup sent: {facts.Closed.Count} closed, {facts.Working.Count} in progress, {facts.Released.Count} release(s)");
    }

    async Task<StandupFacts> Read(DateTimeOffset since, DateTimeOffset now, IReadOnlyList<StatusMark> marks, CancellationToken ct)
    {
        var board = ctx.Board;
        var closed = new List<StandupStory>();
        foreach (var (number, _) in (await board.ClosedSince(since, ct)).OrderBy(c => c.Number))
        {
            closed.Add(new StandupStory(number, (await board.Story(number, ct)).Title, ""));
        }

        var open = await board.Stories(ct);
        StandupStory Of(Issue i)
        {
            return new StandupStory(i.Number, i.Title, string.Join(", ", Holds.Where(i.Has)));
        }

        var releases = await ctx.Repo.Releases(ct);
        var suites = ctx.Options.Workers.Values
            .Where(o => o.Enabled && o.Type == "Release" && o.Product is not null)
            .Select(o => o.Product!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)
            .Select(p => (Product: p, Mark: StatusMark.Newest(marks, Markers.SuiteContext(p.ToLowerInvariant()))))
            .Select(s => new StandupSuite(s.Product, s.Mark?.Ok, s.Mark?.Sha, s.Mark?.At))
            .ToList();

        return new StandupFacts(
            since,
            now,
            closed,
            open.Where(i => i.Stage is Stages.InProgress or Stages.Review && !Holds.Any(i.Has)).OrderBy(i => i.Number).Select(Of).ToList(),
            open.Where(i => i.Stage is Stages.Merged or Stages.Released or Stages.Qa && !Holds.Any(i.Has)).OrderBy(i => i.Number).Select(Of).ToList(),
            open.Where(i => i.Stage != Stages.Closed && Holds.Any(i.Has)).OrderBy(i => i.Number).Select(Of).ToList(),
            open.Where(i => i.Stage == Stages.Ready && !Holds.Any(i.Has)).OrderByDescending(i => i.Has(Labels.P1)).ThenBy(i => i.Number).Select(Of).ToList(),
            releases.Where(r => r.PublishedAt >= since).OrderBy(r => r.PublishedAt).ToList(),
            releases.GroupBy(r => ProductOf(r.Tag)).Select(g => g.MaxBy(r => r.PublishedAt)!).OrderBy(r => r.Tag, StringComparer.Ordinal).ToList(),
            suites);
    }

    // A release's tag names its product before the first slash (`web/1.4.0`); one with none is its own.
    static string ProductOf(string tag)
    {
        var at = tag.IndexOf('/', StringComparison.Ordinal);
        return at < 0 ? tag : tag[..at];
    }

    // The mail, plain text, from what was read: pure, so a test reads exactly what is sent.
    internal static (string Subject, string Body) Render(StandupFacts f, TimeZoneInfo zone, string machine)
    {
        string Stamp(DateTimeOffset at)
        {
            return TimeZoneInfo.ConvertTime(at, zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        }

        var day = TimeZoneInfo.ConvertTime(f.Now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var subject = $"Standup {day}: {f.Closed.Count} cerradas, {f.Working.Count} en curso, {f.Released.Count} releases";
        var b = new StringBuilder();
        b.Append(CultureInfo.InvariantCulture, $"Desde {Stamp(f.Since)} hasta {Stamp(f.Now)} ({zone.Id}).\n");

        List(b, "Hecho (cerradas)", f.Closed);
        List(b, "En curso (In-Progress y Review)", f.Working);
        List(b, "Hecho, esperando release o QA", f.Shipping);
        List(b, "Trabado: espera una mano", f.Held);
        List(b, "Lo que sigue (Ready, p1 primero)", f.Next);

        b.Append("\nReleases publicadas\n");
        if (f.Released.Count == 0) b.Append("  ninguna\n");
        foreach (var r in f.Released)
        {
            b.Append(CultureInfo.InvariantCulture, $"  {r.Tag}  ({Stamp(r.PublishedAt)})\n");
        }

        b.Append("\nVersión vigente por producto\n");
        if (f.Latest.Count == 0) b.Append("  ninguna\n");
        foreach (var r in f.Latest)
        {
            b.Append(CultureInfo.InvariantCulture, $"  {r.Tag}  ({Stamp(r.PublishedAt)})\n");
        }

        b.Append("\nSuites\n");
        if (f.Suites.Count == 0) b.Append("  ninguna\n");
        foreach (var s in f.Suites)
        {
            var said = s.Green switch
            {
                true => "verde",
                false => "ROJA (frena su release)",
                null => "sin veredicto",
            };
            var where = s.Sha is { } sha ? $" en {sha[..Math.Min(8, sha.Length)]}, {Stamp(s.At!.Value)}" : "";
            b.Append(CultureInfo.InvariantCulture, $"  {s.Product}: {said}{where}\n");
        }

        b.Append(CultureInfo.InvariantCulture, $"\n— el Harness, desde {machine}\n");
        return (subject, b.ToString());
    }

    static void List(StringBuilder b, string title, IReadOnlyList<StandupStory> stories)
    {
        b.Append(CultureInfo.InvariantCulture, $"\n{title}: {stories.Count}\n");
        foreach (var s in stories.Take(ListMax))
        {
            b.Append(CultureInfo.InvariantCulture, $"  #{s.Number} {s.Title}{(s.Note.Length > 0 ? $" [{s.Note}]" : "")}\n");
        }

        if (stories.Count > ListMax) b.Append(CultureInfo.InvariantCulture, $"  … y {stories.Count - ListMax} más\n");
    }
}

internal sealed record StandupStory(int Number, string Title, string Note);

internal sealed record StandupSuite(string Product, bool? Green, string? Sha, DateTimeOffset? At);

internal sealed record StandupFacts(
    DateTimeOffset Since,
    DateTimeOffset Now,
    IReadOnlyList<StandupStory> Closed,
    IReadOnlyList<StandupStory> Working,
    IReadOnlyList<StandupStory> Shipping,
    IReadOnlyList<StandupStory> Held,
    IReadOnlyList<StandupStory> Next,
    IReadOnlyList<Release> Released,
    IReadOnlyList<Release> Latest,
    IReadOnlyList<StandupSuite> Suites);
