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

// A Standup worker's mail, in the order it is read: the board (each column's stories, then each hold's), the
// open milestones where an issue is a release (each product's versions with what they still hold, as the
// loop's last plan read them), who owes what (the held stories by who can free them), each product's
// newest release and whether one went out since its last mail (and, where one did not, the release andon
// that holds it), what each release since carried (the stories its notes name), and what the queue holds
// next — read from the board, the repository and the loop's last plan, written to the worker's To through
// Harness:Mail as text and HTML. One harness sends it per firing (its lock, then its mark on main's
// head). No agent runs: it reads and says.
// `planned`: the releases as the loop's last plan read them; null, or answering null, where no issue is a release.
public sealed partial class StandupJob(WorkItem item, JobContext ctx, Func<IReadOnlyList<Andon>> andon, Func<StandupPlan?>? planned = null) : IJob
{
    // The most stories a list names, and a holder's group; past that it says how many more.
    const int ListMax = 8;
    const int GroupMax = 5;

    internal const string Crew = "Otra historia (la tripulación)";
    internal const string Nobody = "Sin dueño";
    internal const string Unowned = "Sin producto";
    internal const string OnCourse = "en curso";
    internal const string Ready = "lista para salir";
    internal const string Unarmed = "falta armarla";
    internal const string Leaving = "saliendo";
    internal const string Yielded = "cedió el turno";
    internal const string InTest = "en test";
    const int StoppedMax = 2;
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

    // The open milestones as the mail says them, from the plan's own reading. A product's version: how
    // many of its issues are closed, of those and the open stories it still places (ReleaseIssues.PlacedIn:
    // a story's own milestone, else its nearest ancestor's; one with open stories under it is told by
    // them), its release issue and where it stands. Held: a hold on the release issue, what its cut waits
    // for beyond its own scope (ReleaseIssues.Waits), an earlier line whose branch is not cut
    // (ReleaseIssues.Ahead), the plan's other notes about it, and the stories still to land that are
    // themselves held — a blocker of its own scope is no hold. With nothing of those it is on course
    // while its cut waits for stories of its scope, and then ready, or still to arm. One with a build out is
    // where that build is: waiting for its ring, being walked, or walked and on its way out; there every
    // story it still has to see walked holds it when it is held. A version the product
    // already published that places nothing open is the stamp of a cut made, and is not said. An open release issue that is no version's
    // — a preview, or one whose milestone reads as none — has its own line under its product. A milestone
    // whose title is no version holds and cuts nothing: its name, its count and its date.
    internal static StandupMilestones MilestonesOf(StandupPlan plan, string label, IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, IReadOnlyDictionary<string, string> people, Func<int, Uri?> link)
    {
        var read = plan.Releases;
        var open = plan.Issues.Where(i => i.Stage != Stages.Closed).OrderBy(i => i.Number).ToList();
        var releases = open.Where(i => ReleaseIssues.Is(i, label)).ToList();
        var over = open.Select(i => i.Parent).ToHashSet();
        var placed = open.Where(i => !ReleaseIssues.Is(i, label)).Select(i => (Issue: i, In: read.PlacedIn(i))).Where(p => p.In is not null).ToLookup(p => p.In!.Number, p => p.Issue);
        var published = read.Unfiled().Where(u => u.Published).Select(u => u.Milestone.Number).ToHashSet();
        int Closed(Milestone m)
        {
            return Math.Max(0, m.Issues - open.Count(i => i.Milestone?.Number == m.Number));
        }

        HashSet<string> Scope(Milestone? m)
        {
            return m is null ? [] : [.. placed[m.Number].Select(i => $"#{i.Number}")];
        }

        // `Waits`: what the release's cut waits for, as the planner reads it. The note that says so names
        // the stories of its scope too, so what is beyond the scope is said from the reading.
        (List<string> Why, IReadOnlyList<string> Waits) Held(Issue release, HashSet<string> scope)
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
            if (waits.Where(w => !scope.Contains(w)).ToList() is { Count: > 0 } beyond) why.Add($"espera {string.Join(", ", beyond)}");
            var waiting = $" waits for {string.Join(", ", waits)}";
            why.AddRange(plan.Notes.Where(n => (n.StartsWith($"release #{release.Number} ", StringComparison.Ordinal) || n.StartsWith($"#{release.Number}: ", StringComparison.Ordinal))
                && !(waits.Count > 0 && n.EndsWith(waiting, StringComparison.Ordinal))
                && !(walking is not null && (walks is not null && n.EndsWith(walks, StringComparison.Ordinal) || n.StartsWith($"release #{release.Number} {ReleaseRings.TestTaken}", StringComparison.Ordinal)))));
            return (why, waits);
        }

        // Why a story still to land is itself held, or null: one blocked only by its own scope is not.
        string? Stopped(Issue story, HashSet<string> scope)
        {
            foreach (var hold in Labels.Held.Where(story.Has))
            {
                if (hold != Labels.Blocked || story.OpenBlockers.Count == 0) return $"#{story.Number} {Why[hold]}";
                if (story.OpenBlockers.Select(b => $"#{b}").Where(b => !scope.Contains(b)).ToList() is { Count: > 0 } beyond) return $"#{story.Number} espera {string.Join(", ", beyond)}";
            }

            return null;
        }

        string After(string version)
        {
            return $"después de {version}";
        }

        // The release's newest build, by its version alone (`1.3.0-rc.1`).
        string Build(Issue release)
        {
            var tag = read.Walking(release)!.Last!.Tag;
            return tag[(tag.LastIndexOf("/v", StringComparison.Ordinal) + 2)..];
        }

        // Published, it is being walked, whatever came back from the walk; with its cut running it is on its way out.
        string Course(Issue release, bool waits)
        {
            if (read.Published.Contains(release.Number)) return InTest;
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

        StandupStory Story(Issue i, string note)
        {
            return new StandupStory(i.Number, i.Title, note, link(i.Number));
        }

        // With nothing to wait for but the fleet's turn a release is ready, not held, and says whose turn it
        // is; one that gave the turn up in its cut is not on its way out.
        string Queued(List<string> held, string course)
        {
            if (held.RemoveAll(n => GaveUp().IsMatch(n)) > 0 && course == Leaving) course = Yielded;
            if (held.Select(n => FleetTurn().Match(n)).FirstOrDefault(t => t.Success) is not { } fleet) return course;
            held.RemoveAll(n => FleetTurn().IsMatch(n));
            return $"{Ready}, espera su turno detrás de #{fleet.Groups["release"].Value}";
        }

        var versions = new List<(string Product, string Version, StandupMilestone Said)>();
        var others = new List<StandupMilestone>();
        var shown = new HashSet<int>();
        foreach (var m in read.Milestones.Where(m => m.Open).OrderBy(m => m.Number))
        {
            if (read.VersionOf(m) is not { } named)
            {
                others.Add(new StandupMilestone(m.Title, Closed(m), m.Issues, m.Due, null, false, [], "", []));
                continue;
            }

            var missing = placed[m.Number].Where(i => !over.Contains(i.Number)).OrderBy(i => Array.IndexOf(Stages.Open, i.Stage)).ThenBy(i => i.Number)
                .Select(i => Story(i, Labels.Held.FirstOrDefault(i.Has) is { } hold ? $"{i.Stage} · {(hold == Labels.Blocked && i.OpenBlockers.Count > 0 ? "espera " + string.Join(", ", i.OpenBlockers.Select(b => $"#{b}")) : Why[hold])}" : i.Stage)).ToList();
            // The oldest, where a person left two: the one the planner pairs with the milestone.
            var release = releases.FirstOrDefault(i => i.Milestone?.Number == m.Number);
            if (release is null && published.Contains(m.Number) && missing.Count == 0) continue;
            if (release is not null) shown.Add(release.Number);
            var progress = MilestoneProgress.Of(m, open, placed[m.Number]);
            var scope = Scope(m);
            var unlanded = placed[m.Number].Where(i => !Stages.Landed.Contains(i.Stage)).ToList();
            var held = new List<string>();
            var course = "";
            // With no release issue the planner reads no cut: what has not landed is what one would wait for.
            var building = unlanded.Count > 0;
            if (release is null)
            {
                held.AddRange(plan.Notes.Where(n => n.StartsWith($"milestone `{m.Title}` ", StringComparison.Ordinal)));
            }
            else
            {
                var (why, waits) = Held(release, scope);
                held.AddRange(why);
                building = waits.Any(scope.Contains);
                course = Course(release, building);
            }

            // Behind an earlier version of its product it is in its turn, not held: no builder takes its
            // stories until that one cuts its branch, and its own cut waits for that one to publish.
            if (held.Select(n => Turn().Match(n)).FirstOrDefault(t => t.Success) is { } turn)
            {
                held.RemoveAll(n => Turn().IsMatch(n));
                course = After(turn.Groups["version"].Value);
            }
            else if (building && read.Ahead(m) is { } ahead && (release is null || read.Walking(release) is null)) course = After(ahead);
            course = Queued(held, course);
            var owed = release is not null && read.Walking(release) is not null ? unlanded.UnionBy(read.Unwalked(release), i => i.Number) : unlanded;
            var stopped = owed.Select(i => Stopped(i, scope)).OfType<string>().ToList();
            held.AddRange(stopped.Take(StoppedMax));
            if (stopped.Count > StoppedMax) held.Add($"y {stopped.Count - StoppedMax} más");
            versions.Add((named.Product, named.Version, new StandupMilestone(named.Version, progress.Landed, progress.Stories, m.Due, release is null ? null : Story(release, release.Stage),
                release is null && published.Contains(m.Number), held, course, missing) { Progress = progress }));
        }

        var loose = releases.Where(i => !shown.Contains(i.Number)).Select(i => (Product: ReleaseIssues.ProductOf(i.Labels, products) ?? Unowned, Said: Loose(i))).ToList();
        StandupLoose Loose(Issue release)
        {
            var scope = Scope(release.Milestone);
            var (held, waits) = Held(release, scope);
            var course = Queued(held, Course(release, waits.Any(scope.Contains)));
            return new StandupLoose(Story(release, release.Stage), release.Milestone is null, held, course);
        }

        string Order(string product)
        {
            return product == Unowned ? "\uffff" : read.Prefixes.GetValueOrDefault(product) ?? product.ToLowerInvariant();
        }

        var said = versions.Select(v => v.Product).Concat(loose.Select(l => l.Product)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Order, StringComparer.Ordinal)
            .Select(p => new StandupProduct(p,
                [.. versions.Where(v => string.Equals(v.Product, p, StringComparison.OrdinalIgnoreCase)).OrderBy(v => v.Version, Comparer<string>.Create(ReleaseVersion.Compare)).Select(v => v.Said)],
                [.. loose.Where(l => string.Equals(l.Product, p, StringComparison.OrdinalIgnoreCase)).Select(l => l.Said)]))
            .ToList();
        return new StandupMilestones(said, others);
    }

    // When a milestone is due, as the mail says it: its day and how far today is from it. The day is
    // the date as the board keeps it, a moment in UTC that stands for a date, never moved to the mail's zone;
    // today is the mail's zone's. `Days`: under zero once it is late; null with no date.
    internal static (string Said, int? Days) Due(DateTimeOffset? due, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (due is not { } at) return ("sin fecha", null);
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        var days = day.DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime).DayNumber;
        var far = days switch
        {
            0 => "hoy",
            1 => "falta 1 día",
            > 1 => $"faltan {days} días",
            -1 => "atrasado 1 día",
            _ => $"atrasado {-days} días",
        };
        return ($"{day.ToString("dd/MM", CultureInfo.InvariantCulture)}, {far}", days);
    }

    // How far a version is against its time, both as the planner orders by (MilestoneProgress): null with no
    // date, with no story, or once its product published it. Within `Apart` points it is on time.
    internal const int Apart = 10;

    // `Well`: false behind, true ahead or complete.
    internal static (string Said, bool? Well)? Pace(StandupMilestone v, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (v.Published || v.Progress is not { Stories: > 0 } progress || progress.Spent(now, zone) is not { } spent) return null;
        var behind = spent - progress.Done;
        (string How, bool? Well) said = progress.Landed == progress.Stories ? ("completo", true)
            : spent == 100 || behind >= Apart ? ("atrasado", false)
            : behind <= -Apart ? ("adelantado", true)
            : ("al día", null);
        return ($"{spent}% del tiempo, {progress.Done}% mergeado: {said.How}", said.Well);
    }

    // A release issue and where it stands, in one line.
    static string Said(StandupStory release, string kind, IReadOnlyList<string> held, string course, bool titled)
    {
        return $"{kind} #{release.Number}{(titled ? $" {Plain(release.Title)}" : "")} [{release.Note}] · {Brake(held, course)}";
    }

    static string Brake(IReadOnlyList<string> held, string course)
    {
        return held.Count == 0 ? course : $"frenada: {string.Join("; ", held)}";
    }

    // A version counts what landed, as its share of time and stories does; a milestone that is no version,
    // whose stories the plan does not place, counts what the board closed.
    static string Count(StandupMilestone m)
    {
        return $"{m.Done} de {m.Total} {(m.Progress is null ? "cerradas" : "mergeadas")}";
    }

    // What a version says in place of a release issue it has none of: nobody sent it yet, so it is open
    // and still being filled — what is done and what is left, its turn among its product's versions, and
    // what holds its stories, which is no brake on a release nobody asked for.
    static string Bare(StandupMilestone v)
    {
        if (v.Published) return "versión ya publicada";
        var left = v.Total - v.Done;
        var said = new List<string> { "abierta, se sigue llenando", $"{v.Done} {(v.Done == 1 ? "mergeada" : "mergeadas")}, {(left == 1 ? "falta" : "faltan")} {left}" };
        if (v.Course.Length > 0) said.Add(v.Course);
        said.AddRange(v.Held);
        return string.Join(" · ", said);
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

    // The plan's note of a release whose turn has not come (ReleaseIssues).
    [GeneratedRegex(@"^release #\d+ waits for #\d+ \((?<version>[^)]+)\) to publish$")]
    private static partial Regex Turn();

    // The plan's note of a release in its cut that gave the turn up (ReleaseIssues.Plan).
    [GeneratedRegex(@"^release #\d+ \(.*\) gives the turn up")]
    private static partial Regex GaveUp();

    // The plan's note of a release that waits for the fleet's turn (ReleaseIssues.AwaitsTurn).
    [GeneratedRegex(@"^release #\d+ \(.*\) waits its turn behind release #(?<release>\d+) \(")]
    private static partial Regex FleetTurn();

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
        (string Said, int? Days) Dated(DateTimeOffset? due)
        {
            return Due(due, f.Now, zone);
        }

        (string Said, bool? Well)? Run(StandupMilestone v)
        {
            return Pace(v, f.Now, zone);
        }

        return new StandupMail(subject, Text(f, span, andon, machine, Stamp, Dated, Run), Html(f, span, andon, machine, logo, Stamp, Day(day), Dated, Run));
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

    static string Text(StandupFacts f, string span, string andon, string machine, Func<DateTimeOffset, string> stamp, Func<DateTimeOffset?, (string Said, int? Days)> due, Func<StandupMilestone, (string Said, bool? Well)?> pace)
    {
        var b = new StringBuilder();
        b.Append(CultureInfo.InvariantCulture, $"{span}\n");
        b.Append(CultureInfo.InvariantCulture, $"\nBoard: {string.Join(" · ", f.Columns.Select(c => $"{c.Stage} {c.Count}"))} · {Stages.Closed} {f.Closed}\n");
        b.Append(CultureInfo.InvariantCulture, $"Retenidas: {string.Join(" · ", f.HoldCounts.Select(h => $"{h.Hold} {h.Count}"))} · versiones {f.Released.Count}\n");
        b.Append(CultureInfo.InvariantCulture, $"\n{andon}\n");
        if (f.Milestones is { } listed)
        {
            b.Append(CultureInfo.InvariantCulture, $"\nMilestones: {listed.Count}\n");
            foreach (var p in listed.Products)
            {
                b.Append(CultureInfo.InvariantCulture, $"  {p.Name}\n");
                foreach (var v in p.Versions)
                {
                    b.Append(CultureInfo.InvariantCulture, $"    {v.Name} · {Count(v)} · {due(v.Due).Said}\n");
                    if (pace(v) is { } run) b.Append(CultureInfo.InvariantCulture, $"      {run.Said}\n");
                    b.Append(CultureInfo.InvariantCulture, $"      {(v.Release is { } release ? Said(release, "release", v.Held, v.Course, titled: false) : Bare(v))}\n");
                    if (v.Missing.Count == 0) continue;
                    b.Append(CultureInfo.InvariantCulture, $"      Abiertas: {v.Missing.Count}\n");
                    foreach (var s in v.Missing.Take(ListMax))
                    {
                        b.Append(CultureInfo.InvariantCulture, $"        #{s.Number} {Plain(s.Title)} [{s.Note}]\n");
                    }

                    if (v.Missing.Count > ListMax) b.Append(CultureInfo.InvariantCulture, $"        … y {v.Missing.Count - ListMax} más\n");
                }

                foreach (var l in p.Loose)
                {
                    b.Append(CultureInfo.InvariantCulture, $"    {Said(l.Release, l.Preview ? "preview" : "release", l.Held, l.Course, titled: true)}\n");
                }
            }

            if (listed.Others.Count > 0) b.Append("  Otros\n");
            foreach (var o in listed.Others)
            {
                b.Append(CultureInfo.InvariantCulture, $"    {o.Name} · {Count(o)} · {due(o.Due).Said}\n");
            }
        }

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

    static string Html(StandupFacts f, string span, string andon, string machine, bool logo, Func<DateTimeOffset, string> stamp, string day, Func<DateTimeOffset?, (string Said, int? Days)> due, Func<StandupMilestone, (string Said, bool? Well)?> pace)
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

        static string Numbered(StandupStory s)
        {
            return s.Link is { } link
                ? $"<a href=\"{E(link.AbsoluteUri)}\" style=\"color:{Brand};text-decoration:none;font-weight:600\">#{s.Number}</a>"
                : $"<b style=\"color:{Brand}\">#{s.Number}</b>";
        }

        // A release issue, its stage and what holds it.
        static string Issued(StandupStory release, string kind, IReadOnlyList<string> held, string course, bool titled)
        {
            var color = held.Count > 0 || course is Unarmed or Yielded ? Warn : course == Ready ? Ok : Brand;
            return $"{E(kind)} {Numbered(release)}{(titled ? $"&nbsp; {E(Plain(release.Title))}" : "")}{Chip(release.Note)} <span style=\"color:{color}\">· {E(Brake(held, course))}</span>";
        }

        string Dated(DateTimeOffset? at)
        {
            var (said, days) = due(at);
            return Chip(said, days switch { < 0 => Bad, 0 => Warn, _ => Soft });
        }

        string Ran(StandupMilestone v)
        {
            return pace(v) is not { } run ? "" : $"<div style=\"font-size:12px;color:{(run.Well switch { false => Bad, true => Ok, _ => Soft })}\">{E(run.Said)}</div>";
        }

        string Block(StandupMilestone v)
        {
            var done = v.Total == 0 ? 0 : v.Done * 100 / v.Total;
            var line = v.Release is { } release
                ? Issued(release, "release", v.Held, v.Course, titled: false)
                : $"<span style=\"color:{(v.Published || v.Held.Count == 0 ? Soft : Warn)}\">{E(Bare(v))}</span>";
            return $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin-top:10px\"><tr><td style=\"font-size:14px;color:{Ink}\"><b style=\"font-family:Consolas,monospace\">{E(v.Name)}</b> <span style=\"color:{Soft}\">· {Count(v)}</span>{Dated(v.Due)}"
                + $"<div style=\"height:6px;border-radius:3px;background:{Line};margin:6px 0 4px\"><div style=\"height:6px;border-radius:3px;background:{Ok};width:{done}%\"></div></div>{Ran(v)}</td></tr>"
                + $"<tr><td style=\"padding:2px 0 6px;font-size:13px;line-height:1.4;color:{Ink}\">{line}</td></tr>{string.Concat(v.Missing.Take(ListMax).Select(s => Row(s, Soft)))}{More(v.Missing.Count, ListMax)}</table>";
        }

        var milestones = f.Milestones is not { } listed ? "" : $"<tr><td style=\"padding:22px 28px 0\">{Heading("Milestones", listed.Count, Brand)}"
            + string.Concat(listed.Products.Select(p => $"<div style=\"font-size:14px;font-weight:700;color:{Ink};margin-top:14px\">{E(p.Name)}</div>{string.Concat(p.Versions.Select(Block))}"
                + string.Concat(p.Loose.Select(l => $"<div style=\"padding:8px 0 0;font-size:13px;line-height:1.4;color:{Ink}\">{Issued(l.Release, l.Preview ? "preview" : "release", l.Held, l.Course, titled: true)}</div>"))))
            + (listed.Others.Count == 0 ? "" : $"<div style=\"font-size:14px;font-weight:700;color:{Soft};margin-top:14px\">Otros</div>"
                + string.Concat(listed.Others.Select(o => $"<div style=\"padding:6px 0 0;font-size:13px;color:{Ink}\">{E(o.Name)} <span style=\"color:{Soft}\">· {Count(o)}</span>{Dated(o.Due)}</div>")))
            + "</td></tr>";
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
              <tr><td style="padding:14px 28px 0"><div style="padding:10px 14px;border-radius:8px;background:{andonBg};color:{andonInk};font-size:14px">{E(andon)}</div></td></tr>{milestones}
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

// The releases as a pass's plan read them: the planner's view, the open issues it read and the plan's notes.
public sealed record StandupPlan(ReleaseIssues Releases, IReadOnlyList<Issue> Issues, IReadOnlyList<string> Notes);

// The open milestones of the mail: each product's versions and the release issues that are no version's,
// then the milestones whose title is no version.
internal sealed record StandupMilestones(IReadOnlyList<StandupProduct> Products, IReadOnlyList<StandupMilestone> Others)
{
    public int Count => Products.Sum(p => p.Versions.Count) + Others.Count;
}

internal sealed record StandupProduct(string Name, IReadOnlyList<StandupMilestone> Versions, IReadOnlyList<StandupLoose> Loose);

// Name: the version, or the title of a milestone that is none. Release: its release issue, with its stage
// as the note. Published: it has no issue and the product already published that version. Held: what
// stops it beyond its own stories still being built. Course: where its release stands with nothing held.
// Done: of Total, its stories that landed, or a milestone's closed ones when it is no version.
// Missing: the open stories it places, landed ones among them until they close, each with its stage and its hold.
internal sealed record StandupMilestone(string Name, int Done, int Total, DateTimeOffset? Due, StandupStory? Release, bool Published, IReadOnlyList<string> Held, string Course, IReadOnlyList<StandupStory> Missing)
{
    // How far it is against its time; null for a milestone that is no version.
    public MilestoneProgress? Progress { get; init; }
}

// An open release issue that is no version's: a preview, which wears no milestone, or one whose milestone
// reads as no version.
internal sealed record StandupLoose(StandupStory Release, bool Preview, IReadOnlyList<string> Held, string Course);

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
