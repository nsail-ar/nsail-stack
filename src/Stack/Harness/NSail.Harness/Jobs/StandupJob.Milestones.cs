// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The mail where an issue is a release: the open milestones, how far each is and what it lacks, by name and
// never by how many. In the order it is read: the story most of them wait for; the milestones under way, the
// first due on top, each with a bar of what landed marked where its time goes; the versions already out and
// still walked; the ones that come after; what waits for a person; what was published since the last mail.
public sealed partial class StandupJob
{
    // The most a milestone names of what it lacks, a person of what waits for them, and the subject of what is late.
    const int LacksMax = 3;
    const int LateMax = 2;

    // The longest a story is named, by its seat or by its title.
    const int NameMax = 80;

    static readonly TimeSpan NamingTimeout = TimeSpan.FromMinutes(4);

    // The open milestones from the plan's own reading. A version is told by its stories that have not landed
    // (ReleaseIssues.PlacedIn: a story's own milestone, else its nearest ancestor's; an epic by its stories),
    // by what holds its release beyond them, and by where that release stands. It comes after while nothing of
    // it is built or landed and it is behind an earlier version of its product or nobody created its release
    // issue. One its product already published is out while a story of it is still open. A milestone whose
    // title is no version cuts nothing, and is only named with its date. An open release issue that is no
    // version's — a preview, or one whose milestone reads as none — is said in a line of its own.
    internal static StandupMilestones MilestonesOf(StandupPlan plan, string label, IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, IReadOnlyDictionary<string, string> people, Func<int, Uri?> link)
    {
        var read = plan.Releases;
        var open = plan.Issues.Where(i => i.Stage != Stages.Closed).OrderBy(i => i.Number).ToList();
        var byNumber = open.ToDictionary(i => i.Number);
        var releases = open.Where(i => ReleaseIssues.Is(i, label)).ToList();
        var placed = open.Where(i => !ReleaseIssues.Is(i, label)).Select(i => (Issue: i, In: read.PlacedIn(i))).Where(p => p.In is not null).ToLookup(p => p.In!.Number, p => p.Issue);
        var published = read.Unfiled().Where(u => u.Published).Select(u => u.Milestone.Number).ToHashSet();
        var waited = open.SelectMany(i => i.OpenBlockers.Distinct()).CountBy(b => b).ToDictionary();

        static bool Unlanded(Issue i)
        {
            return i.SubIssues == 0 && !Stages.Landed.Contains(i.Stage);
        }

        static string Blockers(IEnumerable<int> on)
        {
            return $"espera {string.Join(", ", on.Select(b => $"#{b}"))}";
        }

        // What a story still to land waits for, or where it is being built; nothing for one in the queue.
        static string Standing(Issue i)
        {
            if (Labels.Held.FirstOrDefault(i.Has) is { } hold && !(hold == Labels.Blocked && i.OpenBlockers.Count > 0)) return Why[hold];
            if (i.OpenBlockers.Count > 0) return Blockers(i.OpenBlockers);
            return i.Stage switch { Stages.Review => "en revisión", Stages.InProgress => "en curso", _ => "" };
        }

        StandupStory Story(Issue i)
        {
            return new StandupStory(i.Number, i.Title, Standing(i), link(i.Number));
        }

        // What stops a release beyond the stories it lacks: its own hold, a ring it did not get, what its cut
        // waits for that none of those names, a story of its build that cannot be walked, the plan's other notes about it.
        (List<string> Why, bool Waits) Held(Issue release, IReadOnlyList<Issue> lacks)
        {
            var why = new List<string>();
            if (Labels.Held.Any(release.Has))
            {
                var holder = HoldersOf([release], people, link)[0];
                why.Add($"{holder.Stories[0].Note} — {holder.Owner}");
            }

            var walking = read.Walking(release);
            if (walking is { Held: true } && release.Has(Labels.Hand)) why.Add($"{Build(release)} sin ring");
            var walks = read.Walks(release);
            var waits = read.Waits(release);
            var named = lacks.SelectMany(i => i.OpenBlockers.Append(i.Number)).Concat(release.Milestone is { } m ? placed[m.Number].Select(i => i.Number) : []).Select(n => $"#{n}").ToHashSet();
            if (waits.Where(w => !named.Contains(w)).ToList() is { Count: > 0 } beyond) why.Add($"espera {string.Join(", ", beyond)}");
            if (walking is not null) why.AddRange(read.Unwalked(release).Where(i => !Unlanded(i) && Labels.Held.Any(i.Has)).Take(LacksMax).Select(i => $"#{i.Number} {Standing(i)}"));
            var waiting = $" waits for {string.Join(", ", waits)}";
            why.AddRange(plan.Notes.Where(n => (n.StartsWith($"release #{release.Number} ", StringComparison.Ordinal) || n.StartsWith($"#{release.Number}: ", StringComparison.Ordinal))
                && !(waits.Count > 0 && n.EndsWith(waiting, StringComparison.Ordinal))
                && !(walking is not null && (walks is not null && n.EndsWith(walks, StringComparison.Ordinal) || n.StartsWith($"release #{release.Number} {ReleaseRings.TestTaken}", StringComparison.Ordinal)))));
            return (why, waits.Count > 0);
        }

        // The release's newest build, by its version alone (`1.3.0-rc.1`).
        string Build(Issue release)
        {
            var tag = read.Walking(release)!.Last!.Tag;
            return tag[(tag.LastIndexOf("/v", StringComparison.Ordinal) + 2)..];
        }

        string Course(Issue release, bool waits)
        {
            if (read.Walking(release) is { } run)
            {
                if (read.AllWalked(release)) return $"{Build(release)} probada, {Leaving}";
                var own = ReleaseIssues.ProductOf(release.Labels, products) is not { } product || !read.Rings.TryGetValue(product, out var ring) || ring.Mode == RingMode.Own;
                if (run.Ring?.Tag == run.Last!.Tag) return $"probando {Build(release)} en {(own ? "su ring" : "el ambiente de test")}";
                return run.Left ? $"{Build(release)} probada, falta el próximo build" : $"{Build(release)} espera {(own ? "su ring" : "el ambiente de test")}";
            }
            if (release.Stage == Stages.InProgress) return Leaving;
            return waits ? OnCourse : release.Stage is Stages.Backlog or Stages.Analyze ? Unarmed : Ready;
        }

        // With nothing to wait for but the fleet's turn a release is ready, not held, and says whose turn it
        // is; one that gave the turn up in its cut is not on its way out. Behind an earlier version of its
        // product it is in its turn, not held.
        string Turned(List<string> held, string course)
        {
            if (held.Select(n => Turn().Match(n)).FirstOrDefault(t => t.Success) is { } turn)
            {
                held.RemoveAll(n => Turn().IsMatch(n));
                course = $"después de {turn.Groups["version"].Value}";
            }
            if (held.RemoveAll(n => GaveUp().IsMatch(n)) > 0 && course == Leaving) course = Yielded;
            if (held.Select(n => FleetTurn().Match(n)).FirstOrDefault(t => t.Success) is not { } fleet) return course;
            held.RemoveAll(n => FleetTurn().IsMatch(n));
            return $"{Ready}, espera su turno detrás de #{fleet.Groups["release"].Value}";
        }

        List<StandupMilestone> running = [], walked = [], later = [];
        var shown = new HashSet<int>();
        foreach (var m in read.Milestones.Where(m => m.Open).OrderBy(m => m.Number))
        {
            if (read.VersionOf(m) is not { } named)
            {
                later.Add(new StandupMilestone(m.Title, null, m.Due, null, "", [], []));
                continue;
            }

            // The oldest, where a person left two: the one the planner pairs with the milestone.
            var release = releases.FirstOrDefault(i => i.Milestone?.Number == m.Number);
            if (release is not null) shown.Add(release.Number);
            var name = $"{named.Product} {named.Version}";
            var progress = MilestoneProgress.Of(m, open, placed[m.Number]);
            var lacks = placed[m.Number].Where(Unlanded).OrderByDescending(i => i.Has(Labels.P1)).ThenByDescending(i => waited.GetValueOrDefault(i.Number)).ThenBy(i => i.Number).ToList();
            if (release is null ? published.Contains(m.Number) : read.Published.Contains(release.Number))
            {
                // With nothing open in it, it is the stamp of a cut already made.
                if (release is not null || placed[m.Number].Any()) walked.Add(new StandupMilestone(name, named.Product, m.Due, progress, InTest, [], [.. lacks.Select(Story)]));
                continue;
            }

            var held = new List<string>();
            var course = "";
            if (release is null)
            {
                // Nobody asked for its release yet: what the plan says of it brakes nothing.
                course = string.Join("; ", plan.Notes.Where(n => n.StartsWith($"milestone `{m.Title}` ", StringComparison.Ordinal)));
            }
            else
            {
                var (why, waits) = Held(release, lacks);
                held.AddRange(why);
                course = Turned(held, Course(release, waits));
            }

            var said = new StandupMilestone(name, named.Product, m.Due, progress, course, held, [.. lacks.Select(Story)]);
            var started = progress.Landed > 0 || lacks.Any(i => Stages.Building(i.Stage));
            (started || release is not null && read.Ahead(m) is null ? running : later).Add(said);
        }

        var loose = releases.Where(i => !shown.Contains(i.Number)).Select(i =>
        {
            var lacks = i.Milestone is { } m ? placed[m.Number].Where(Unlanded).ToList() : [];
            var (held, waits) = Held(i, lacks);
            return new StandupLoose(new StandupStory(i.Number, i.Title, "", link(i.Number)), i.Milestone is null, held, Turned(held, Course(i, waits)));
        }).ToList();

        running = [.. running.OrderBy(v => v.Due ?? DateTimeOffset.MaxValue).ThenByDescending(v => v.Progress!.Done).ThenBy(v => v.Name, StringComparer.Ordinal)];

        // The open story most of the versions under way wait for, themselves or through what blocks theirs: the
        // one that waits for nothing where several are waited for alike. None with fewer than two waiting.
        StandupBrake? Brake()
        {
            var waiting = new Dictionary<int, List<StandupMilestone>>();
            foreach (var v in running)
            {
                var ahead = new Queue<int>(v.Lacks.Select(s => s.Number));
                var seen = new HashSet<int>();
                while (ahead.TryDequeue(out var n))
                {
                    if (!byNumber.TryGetValue(n, out var i) || Stages.Landed.Contains(i.Stage) || ReleaseIssues.Is(i, label) || !seen.Add(n)) continue;
                    if (!waiting.TryGetValue(n, out var list)) waiting[n] = list = [];
                    list.Add(v);
                    foreach (var b in i.OpenBlockers) ahead.Enqueue(b);
                }
            }

            var most = waiting.Where(w => w.Value.Count > 1).OrderByDescending(w => w.Value.Count)
                .ThenBy(w => byNumber[w.Key].OpenBlockers.Count(b => byNumber.TryGetValue(b, out var i) && !Stages.Landed.Contains(i.Stage)))
                .ThenByDescending(w => byNumber[w.Key].Has(Labels.P1)).ThenBy(w => w.Key).Select(w => (w.Key, w.Value)).FirstOrDefault();
            if (most.Value is not { } versions) return null;
            var own = versions.FirstOrDefault(v => v.Lacks.Any(s => s.Number == most.Key));
            var names = versions.Select(v => v.Product!).Distinct().ToList();
            return new StandupBrake(Story(byNumber[most.Key]) with { Note = own?.Name ?? "" }, names.Count == versions.Count ? names : [.. versions.Select(v => v.Name)]);
        }

        // What waits for a person in a milestone with a date: never a story that waits only for other stories.
        var dated = read.Milestones.Where(m => m.Open && m.Due is not null).ToDictionary(m => m.Number);
        var persons = open.Where(i => Labels.Held.Any(h => i.Has(h) && !(h == Labels.Blocked && i.OpenBlockers.Count > 0)))
            .Select(i => (Issue: i, In: (read.PlacedIn(i) ?? i.Milestone)?.Number)).Where(i => i.In is { } at && dated.ContainsKey(at)).ToList();
        var forWhom = persons.ToDictionary(p => p.Issue.Number, p => read.VersionOf(dated[p.In!.Value]) is { } v ? $"{v.Product} {v.Version}" : dated[p.In!.Value].Title);
        var byWhom = HoldersOf([.. persons.Select(p => p.Issue)], people, link)
            .Select(h => new StandupHolder(h.Owner, [.. h.Stories.Select(s => s with { Note = $"{s.Note}, para {forWhom[s.Number]}" })])).ToList();

        return new StandupMilestones(running, walked, [.. later.OrderBy(v => v.Due ?? DateTimeOffset.MaxValue).ThenBy(v => v.Name, StringComparer.Ordinal)], loose, Brake(), byWhom, read.Prefixes);
    }

    // The day a milestone is due, as the board keeps it: a moment in UTC that stands for a date, never moved
    // to the mail's zone; today is the mail's zone's.
    static DateOnly DayOf(DateTimeOffset due)
    {
        return DateOnly.FromDateTime(due.UtcDateTime);
    }

    // When a milestone is due and how far today is from it. `Days`: under zero once it is late; null with no date.
    internal static (string Said, int? Days) Due(DateTimeOffset? due, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (due is not { } at) return ("sin fecha", null);
        var day = DayOf(at);
        var days = day.DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime).DayNumber;
        return (days switch
        {
            0 => "vence hoy",
            1 => $"{Short(day)}, falta 1 día",
            > 1 => $"{Short(day)}, faltan {days} días",
            -1 => "venció ayer",
            _ => $"venció hace {-days} días",
        }, days);
    }

    static string Short(DateOnly day)
    {
        return $"{day.Day}/{day.Month}";
    }

    // The short name of each story the mail names, asked of the worker's Seat; empty with no seat, and for
    // whatever it left out: those are named by their title. The mail never waits on it to go out.
    async Task<IReadOnlyDictionary<int, string>> NamesOf(StandupMilestones said, int slot, string logPath, CancellationToken ct)
    {
        var step = ctx.StepOf(Item);
        var stories = said.Named().DistinctBy(s => s.Number).ToList();
        if (step.Agent is not { } seat || stories.Count == 0) return new Dictionary<int, string>();
        try
        {
            var dir = await ctx.Workspace.Prepare(slot);
            var prompt = await SeatPrompt.Read(dir, seat, new Dictionary<string, string>
            {
                ["STORIES"] = string.Join('\n', stories.Select(s => $"#{s.Number} {Plain(s.Title).ReplaceLineEndings(" ")}")),
            }, ct);
            var env = await ctx.LaneEnv(DateTimeOffset.UtcNow + NamingTimeout, Item, step, ct);
            var result = await ctx.RunSeat(new AgentRun(prompt, dir, seat.Model, Access: AgentAccess.Reader, MaxTurns: 3, Timeout: NamingTimeout, Env: ctx.SeatEnv(env), LogPath: logPath), ct);
            return Answered(result.Result);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await File.AppendAllTextAsync(logPath, $"the stories go by their titles, the seat named none: {e.Message}{Environment.NewLine}", ct);
            return new Dictionary<int, string>();
        }
    }

    // The seat's answer: a JSON object of each story's number to its name, whatever it wrote around it.
    internal static IReadOnlyDictionary<int, string> Answered(string? answer)
    {
        var names = new Dictionary<int, string>();
        if (answer is null || answer.IndexOf('{') is var from && from < 0 || answer.LastIndexOf('}') is var to && to < from) return names;
        try
        {
            using var read = JsonDocument.Parse(answer[from..(to + 1)]);
            foreach (var p in read.RootElement.EnumerateObject())
            {
                if (!int.TryParse(p.Name.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || p.Value.ValueKind != JsonValueKind.String) continue;
                if (Cropped(p.Value.GetString()!) is { Length: > 0 } name) names[n] = name;
            }
        }
        catch (JsonException)
        {
            names.Clear();
        }
        return names;
    }

    static string Cropped(string name)
    {
        var line = Spaces().Replace(name, " ").Trim();
        if (line.Length <= NameMax) return line;
        var at = line.LastIndexOf(' ', NameMax);
        return $"{line[..(at > 0 ? at : NameMax)]}…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // The plan's note of a release whose turn has not come (ReleaseIssues).
    [GeneratedRegex(@"^release #\d+ waits for #\d+ \((?<version>[^)]+)\) to publish$")]
    private static partial Regex Turn();

    // The plan's note of a release in its cut that gave the turn up (ReleaseIssues.Plan).
    [GeneratedRegex(@"^release #\d+ \(.*\) gives the turn up")]
    private static partial Regex GaveUp();

    // The plan's note of a release that waits for the fleet's turn (ReleaseIssues.AwaitsTurn).
    [GeneratedRegex(@"^release #\d+ \(.*\) waits its turn behind release #(?<release>\d+) \(")]
    private static partial Regex FleetTurn();

    static string Capital(string s)
    {
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    // `a, b y c`.
    static string Listed(IReadOnlyList<string> names)
    {
        return names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} y {names[^1]}";
    }

    // A few of a list by what `say` makes of each, and that there are others, never how many.
    static string Few<T>(IReadOnlyList<T> all, int max, Func<T, string> say)
    {
        return string.Join(", ", all.Take(max).Select(say)) + (all.Count - max) switch { <= 0 => "", 1 => " y otra", _ => " y otras" };
    }

    // The lines under a version's bar: what it lacks, what brakes it, and where its release stands when that
    // is more than waiting for what it lacks.
    static IEnumerable<string> Lines(StandupMilestone v, Func<StandupStory, string> story, Func<string, string> text)
    {
        if (v.Lacks.Count > 0) yield return $"Falta: {Few(v.Lacks, LacksMax, story)}";
        if (v.Held.Count > 0) yield return text($"Frenada: {string.Join("; ", v.Held)}");
        var waits = v.Course is "" or OnCourse;
        if (!waits) yield return text(Capital(v.Course));
        else if (v.Lacks.Count == 0 && v.Held.Count == 0) yield return v.Course == "" ? "Terminado lo que tiene; sigue abierta" : "En curso";
    }

    // The mail from what was read: pure, so a test reads exactly what is sent. `names`: each story's short name.
    internal static StandupMail Render(StandupFacts f, StandupMilestones all, IReadOnlyDictionary<int, string> names, TimeZoneInfo zone, string machine, bool logo)
    {
        var today = TimeZoneInfo.ConvertTime(f.Now, zone);
        string Name(StandupStory s)
        {
            return names.GetValueOrDefault(s.Number) ?? Cropped(Plain(s.Title));
        }

        string Noted(StandupStory s)
        {
            return $"{Name(s)} (#{s.Number}{(s.Note.Length > 0 ? $", {s.Note}" : "")})";
        }

        string Linked(StandupStory s)
        {
            return $"{E(Name(s))} ({Anchor(s)}{(s.Note.Length > 0 ? $", {E(s.Note)}" : "")})";
        }

        static string Anchor(StandupStory s)
        {
            return s.Link is { } link ? $"<a href=\"{E(link.AbsoluteUri)}\" style=\"color:{Brand};text-decoration:none\">#{s.Number}</a>" : $"#{s.Number}";
        }

        string Published(Release r)
        {
            foreach (var (product, prefix) in all.Prefixes.OrderByDescending(p => p.Value.Length))
            {
                if (r.Tag.StartsWith($"{prefix}v", StringComparison.Ordinal)) return $"{product} {r.Tag[(prefix.Length + 1)..]}";
            }
            return r.Tag;
        }

        string Later(StandupMilestone v)
        {
            return $"{v.Name} ({(v.Due is { } due ? Short(DayOf(due)) : "sin fecha")})";
        }

        string Brake(StandupBrake b, Func<StandupStory, string> story)
        {
            return $"Lo que más frena hoy: {story(b.Story)}. Lo esperan {Listed(b.Versions)}.";
        }

        static string Loose(StandupLoose l, string number)
        {
            return $"{(l.Preview ? "Preview" : "Release")} {number}: {(l.Held.Count > 0 ? $"frenada: {string.Join("; ", l.Held)}" : l.Course)}";
        }

        var late = all.Running.Where(v => Due(v.Due, f.Now, zone).Days < 0).ToList();
        var nearest = all.Running.Except(late).Where(v => v.Progress!.Done > 0).MaxBy(v => v.Progress!.Done);
        var news = (nearest is null ? [] : new[] { $"{nearest.Name} al {nearest.Progress!.Done}%" }).Concat(late.Take(LateMax).Select(v => $"{v.Name} atrasado")).ToList();
        var subject = $"Standup {today.Day}/{today.Month}{(news.Count > 0 ? $" · {string.Join(", ", news)}{(late.Count > LateMax ? " y otros" : "")}" : "")}";
        var andon = f.Andon.Count == 0 ? null : string.Join("; ", f.Andon.Select(a => $"{a.Product} frenada por #{a.Story}, {a.Waits}"));
        var walked = all.Walked.Select(v => $"{v.Name}{(v.Lacks.Count > 0 ? $". Falta: {Few(v.Lacks, LacksMax, Noted)}" : "")}").ToList();
        var released = f.Released.Count == 0 ? "Nada nuevo" : string.Join(" · ", f.Released.Select(r => Published(r.Release)));

        var b = new StringBuilder();
        b.Append(CultureInfo.InvariantCulture, $"{Day(today)}\n");
        if (all.Brake is { } brake) b.Append(CultureInfo.InvariantCulture, $"\n{Brake(brake, Noted)}\n");
        if (andon is not null) b.Append(CultureInfo.InvariantCulture, $"\nAndon: {andon}\n");
        if (all.Running.Count + all.Loose.Count > 0) b.Append("\nMilestones en marcha\n");
        foreach (var v in all.Running)
        {
            var done = v.Progress!.Done;
            b.Append(CultureInfo.InvariantCulture, $"\n  {v.Name} · {Due(v.Due, f.Now, zone).Said}\n  {new string('█', done / 5)}{new string('░', 20 - done / 5)} {done}%\n");
            foreach (var line in Lines(v, Noted, s => s)) b.Append(CultureInfo.InvariantCulture, $"  {line}\n");
        }

        foreach (var l in all.Loose) b.Append(CultureInfo.InvariantCulture, $"\n  {Loose(l, $"#{l.Release.Number} {Name(l.Release)}")}\n");
        if (walked.Count > 0) b.Append(CultureInfo.InvariantCulture, $"\nYa salió, en prueba\n  {string.Join("\n  ", walked)}\n");
        if (all.Later.Count > 0) b.Append(CultureInfo.InvariantCulture, $"\nDespués\n  {string.Join(" · ", all.Later.Select(Later))}\n");
        if (all.Waiting.Count > 0) b.Append("\nEspera de una persona\n");
        foreach (var h in all.Waiting) b.Append(CultureInfo.InvariantCulture, $"  {h.Owner}: {Few(h.Stories, LacksMax, Noted)}\n");
        b.Append(CultureInfo.InvariantCulture, $"\nSalió desde el último mail\n  {released}\n\n— el Harness, desde {machine}\n");

        static string Section(string title, string body)
        {
            return $"<tr><td style=\"padding:22px 28px 0\"><div style=\"font-size:13px;font-weight:600;color:{Soft};padding-bottom:6px\">{E(title)}</div><div style=\"font-size:14px;line-height:1.5;color:{Ink}\">{body}</div></td></tr>";
        }

        static string Box(string said, string ground, string ink)
        {
            return $"<tr><td style=\"padding:16px 28px 0\"><div style=\"padding:10px 14px;border-radius:8px;background:{ground};color:{ink};font-size:14px;line-height:1.5\">{said}</div></td></tr>";
        }

        string Block(StandupMilestone v)
        {
            var (due, days) = Due(v.Due, f.Now, zone);
            var color = days switch { < 0 => Bad, 0 => Warn, _ => Soft };
            return $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-top:1px solid {Line}\"><tr><td style=\"padding-top:12px;font-size:15px;font-weight:600;color:{Ink}\">{E(v.Name)}<span style=\"font-size:13px;font-weight:400;color:{color}\">&nbsp; {E(due)}</span></td>"
                + $"<td align=\"right\" style=\"padding-top:12px;font-size:18px;font-weight:600;color:{Ink}\">{v.Progress!.Done}%</td></tr><tr><td colspan=\"2\" style=\"padding:6px 0 4px\">{Bar(v.Progress.Done, v.Progress.Spent(f.Now, zone))}</td></tr>"
                + $"<tr><td colspan=\"2\" style=\"padding-bottom:12px;font-size:13px;line-height:1.5;color:{Soft}\">{string.Join("<br>", Lines(v, Linked, E))}</td></tr></table>";
        }

        var running = string.Concat(all.Running.Select(Block))
            + string.Concat(all.Loose.Select(l => $"<div style=\"padding:10px 0;border-top:1px solid {Line};font-size:13px;color:{Soft}\">{E(Loose(l, "\0")).Replace("\0", $"{Anchor(l.Release)} {E(Name(l.Release))}", StringComparison.Ordinal)}</div>"))
            + (all.Running.Count == 0 ? "" : $"<div style=\"font-size:12px;color:{Soft}\">Barra verde: lo terminado. Raya: el tiempo que ya pasó.</div>");
        var html = $"""
            <!DOCTYPE html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Standup</title></head>
            <body style="margin:0;padding:0;background:#f4f6f9;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f6f9"><tr><td align="center" style="padding:24px 12px">
            <table role="presentation" width="640" cellpadding="0" cellspacing="0" style="max-width:640px;width:100%;background:#fff;border-radius:12px;overflow:hidden;border:1px solid {Line}">
              <tr><td style="padding:22px 28px;border-bottom:1px solid {Line}"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
                {(logo ? $"<td width=\"64\"><img src=\"cid:{LogoId}\" width=\"56\" alt=\"\" style=\"display:block\"></td>" : "")}
                <td style="padding-left:{(logo ? 12 : 0)}px"><div style="font-size:20px;font-weight:700;color:{Ink}">Standup</div><div style="font-size:13px;color:{Soft}">{Day(today)}</div></td>
              </tr></table></td></tr>
              {(all.Brake is { } most ? Box(Brake(most with { Versions = [.. most.Versions.Select(E)] }, Linked), "#fdf5e6", "#8a5a0a") : "")}
              {(andon is null ? "" : Box(E($"Andon: {andon}"), "#fdecec", Bad))}
              {(running.Length == 0 ? "" : Section("Milestones en marcha", running))}
              {(walked.Count == 0 ? "" : Section("Ya salió, en prueba", string.Join("<br>", all.Walked.Select(v => $"{E(v.Name)}{(v.Lacks.Count > 0 ? $". Falta: {Few(v.Lacks, LacksMax, Linked)}" : "")}"))))}
              {(all.Later.Count == 0 ? "" : Section("Después", E(string.Join(" · ", all.Later.Select(Later)))))}
              {(all.Waiting.Count == 0 ? "" : Section("Espera de una persona", string.Join("<br>", all.Waiting.Select(h => $"<b>{E(h.Owner)}:</b> {Few(h.Stories, LacksMax, Linked)}"))))}
              {Section("Salió desde el último mail", E(released))}
              <tr><td style="padding:26px 28px 24px;font-size:12px;color:{Soft}">Cada número abre su historia.<br>— el Harness, desde {E(machine)}</td></tr>
            </table></td></tr></table></body></html>
            """;
        return new StandupMail(subject, b.ToString(), html);
    }

    // What landed over what is left, with a mark where the time goes: cells of a table, the one layout every
    // mail reader draws alike.
    internal static string Bar(int done, int? spent)
    {
        static string Cell(int from, int to, string color)
        {
            if (to <= from) return "";
            var round = $"{(from == 0 ? 5 : 0)}px {(to == 100 ? 5 : 0)}px {(to == 100 ? 5 : 0)}px {(from == 0 ? 5 : 0)}px";
            return $"<td width=\"{to - from}%\"><div style=\"height:10px;font-size:0;line-height:0;background:{color};border-radius:{round}\">&nbsp;</div></td>";
        }

        string Span(int from, int to)
        {
            return Cell(from, Math.Min(to, Math.Max(from, done)), Ok) + Cell(Math.Max(from, Math.Min(to, done)), to, Line);
        }

        var mark = $"<td width=\"2\"><div style=\"width:2px;height:16px;font-size:0;line-height:0;background:{Ink}\">&nbsp;</div></td>";
        var cells = spent is { } at ? Span(0, at) + mark + Span(at, 100) : Span(0, 100);
        return $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\"><tr>{cells}</tr></table>";
    }
}

// The releases as a pass's plan read them: the planner's view, the open issues it read and the plan's notes.
public sealed record StandupPlan(ReleaseIssues Releases, IReadOnlyList<Issue> Issues, IReadOnlyList<string> Notes);

// The open milestones of the mail. Running: the versions under way, the first due on top; Walked: the ones
// already published with stories still open; Later: the ones not started, and the milestones that are no
// version; Loose: the release issues that are no version's; Waiting: what a person holds of the ones with a
// date, by who; Prefixes: what each product's tags start with.
internal sealed record StandupMilestones(
    IReadOnlyList<StandupMilestone> Running,
    IReadOnlyList<StandupMilestone> Walked,
    IReadOnlyList<StandupMilestone> Later,
    IReadOnlyList<StandupLoose> Loose,
    StandupBrake? Brake,
    IReadOnlyList<StandupHolder> Waiting,
    IReadOnlyDictionary<string, string> Prefixes)
{
    // Every story the mail may name, by its title.
    public IEnumerable<StandupStory> Named()
    {
        return (Brake is { } b ? [b.Story] : Enumerable.Empty<StandupStory>())
            .Concat(Running.Concat(Walked).SelectMany(v => v.Lacks))
            .Concat(Waiting.SelectMany(h => h.Stories));
    }
}

// Name: the product and its version, or the title of a milestone that is none, which has no product and no
// progress. Course: where its release stands, empty with no release issue. Held: what stops it beyond the
// stories it lacks. Lacks: its stories still to land, the ones that weigh most first.
internal sealed record StandupMilestone(string Name, string? Product, DateTimeOffset? Due, MilestoneProgress? Progress, string Course, IReadOnlyList<string> Held, IReadOnlyList<StandupStory> Lacks);

// An open release issue that is no version's: a preview, which wears no milestone, or one whose milestone
// reads as no version.
internal sealed record StandupLoose(StandupStory Release, bool Preview, IReadOnlyList<string> Held, string Course);

// The story the most versions wait for, with the version that places it as its note, and who waits.
internal sealed record StandupBrake(StandupStory Story, IReadOnlyList<string> Versions);
