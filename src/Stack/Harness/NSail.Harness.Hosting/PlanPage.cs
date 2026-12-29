// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.RegularExpressions;
using NSail.Harness.Planning;

namespace NSail.Harness.Hosting;

// What the last pass planned and what it holds back, past the few rows the status page shows:
// /plan, searched and a page at a time. The plan and the held notes page on their own, so reading
// the notes does not throw a person back to the first page of the plan.
static partial class PlanPage
{
    internal const int Glance = 10;
    internal const int PageSize = 25;

    [GeneratedRegex(@"^#(\d+): stalled in (\w+), not Analyze")]
    private static partial Regex HeldNote();

    // The release andon, above the plan: which product, since when, what it waits for; under one that
    // stands still, since when it does, and under one whose red story a job has locked, whose job.
    internal static void Banner(StringBuilder html, HarnessOptions o, IReadOnlyList<Andon> lit, IReadOnlyList<StandingAndon>? stands, DateTimeOffset now, IReadOnlyDictionary<int, HeldLock>? hands = null)
    {
        foreach (var a in lit)
        {
            var still = stands?.FirstOrDefault(s => s.Story == a.Story) is { Since: var idle } && now - idle >= HarnessLoop.AndonStill
                ? $"<br><b>Standing still since {StatusPage.Local(idle):HH:mm} ({StatusPage.Time((now - idle).TotalSeconds)}): nothing of it to start, nothing running.</b>"
                : hands is not null && hands.TryGetValue(a.Story, out var l)
                    ? $"<br>{StatusPage.Linked(o, $"#{a.Story}: locked by {l.Machine}'s {l.Job}, renewed {StatusPage.Local(l.Renewed):HH:mm}")}"
                    : "";
            var since = a.Since is { } at ? $" since {StatusPage.Local(at):yyyy-MM-dd HH:mm} ({StatusPage.Time((now - at).TotalSeconds)})" : "";
            html.Append($"<div style=\"background:var(--badbg);color:var(--bad);border-radius:8px;padding:10px 14px;margin:10px 0\"><b>Release andon — {StatusPage.Esc(a.Product)}</b>{StatusPage.Esc(since)}<br>Only its fix and its cut start; everything else waits behind them.<br>Waits for: {StatusPage.Linked(o, a.Waits)}{Cap(o, a, now)}{still}</div>");
        }
    }

    // The andon's countdown to its cap (ReleaseAndon.Cap): past it, the harness reverts the culprit
    // and cuts, once a PR of the red's own is proved.
    internal static string Cap(HarnessOptions o, Andon a, DateTimeOffset now)
    {
        if (a.RevertsAt is not { } at) return "";
        if (at <= now && a.AwaitsPr is { } pr) return $"<br><b>Past its two hours since {StatusPage.Local(at):HH:mm}: it waits for {StatusPage.Linked(o, pr)}.</b>";
        return at > now
            ? $"<br>With no fix merged, the harness reverts the culprit and cuts in {StatusPage.Time((at - now).TotalSeconds)} ({StatusPage.Local(at):HH:mm})."
            : $"<br><b>Past its two hours since {StatusPage.Local(at):HH:mm}: the harness reverts the culprit and cuts.</b>";
    }

    // A pin PR red at its tests for longer than a day: what it waits on, while every product stays on
    // the older pin. A younger one is a note of the plan.
    internal static void HeldPins(StringBuilder html, HarnessOptions o, IReadOnlyList<HeldPin> held, DateTimeOffset now)
    {
        foreach (var p in held.Where(p => now - p.Since > HeldPinAge))
        {
            var since = $" since {StatusPage.Local(p.Since):yyyy-MM-dd HH:mm} ({StatusPage.Time((now - p.Since).TotalSeconds)})";
            var waits = string.Join(", ", p.Stories.Select(s => $"#{s}"));
            html.Append($"<div style=\"background:var(--warnbg);color:var(--warn);border-radius:8px;padding:10px 14px;margin:10px 0\"><b>Pin to {StatusPage.Esc(p.Version)} red</b>{StatusPage.Esc(since)}<br>{StatusPage.Linked(o, $"PR #{p.Pr} waits open on a red of its tests; it waits for {waits}.")}</div>");
        }
    }

    // A test tenant that has not taken, for longer than a day, a published build its waiting walks need.
    // A younger one is a line of the plan's notes.
    internal static void AwaitedBuilds(StringBuilder html, IReadOnlyList<AwaitedBuild> awaited, DateTimeOffset now)
    {
        foreach (var b in awaited.Where(b => b.IsLate(now)))
        {
            var since = $" since {StatusPage.Local(b.Since!.Value):yyyy-MM-dd HH:mm} ({StatusPage.Time((now - b.Since.Value).TotalSeconds)})";
            var runs = b.Runs is { } tag ? $"runs {tag}" : $"says no build ({b.Why})";
            html.Append($"<div style=\"background:var(--warnbg);color:var(--warn);border-radius:8px;padding:10px 14px;margin:10px 0\"><b>{StatusPage.Esc(b.Tenant)} has not taken {StatusPage.Esc(b.Needs ?? "")}</b>{StatusPage.Esc(since)}<br>{StatusPage.Esc($"It {runs}; {b.Stories} {(b.Stories == 1 ? "story waits" : "stories wait")} for its walk. A person updates the tenant.")}</div>");
        }
    }

    // How long a pin PR waits open on a red before the status page says so.
    internal static readonly TimeSpan HeldPinAge = TimeSpan.FromDays(1);

    // The status page's plan: the first rows, what is left counted by tier, and the way to the rest; under
    // Held, the locked held stories first, then one line per hold a person owns, then the plan's notes.
    internal static void Summary(StringBuilder html, HarnessOptions o, Plan plan, BoardView? board = null)
    {
        html.Append($"<div class=logbar><h2>Plan ({plan.Items.Count})</h2><a href=\"/plan\" style=\"font-size:13px\">All {plan.Items.Count}, with search ›</a></div>");
        if (plan.Items.Count > 0)
        {
            Table(html, o, plan.Items.Select((item, i) => (Rank: i + 1, Item: item)).Take(Glance));
            if (plan.Items.Count > Glance)
            {
                var rest = plan.Items.Skip(Glance).GroupBy(item => item.Tier).Select(g => $"{g.Count()} {StatusPage.Esc(g.Key)}");
                html.Append($"<p class=muted style=\"font-size:12px\">and {plan.Items.Count - Glance} more: {string.Join(" · ", rest)}</p>");
            }
        }

        var locked = Locked(o, board);
        var notes = Held(plan.Notes);
        var holds = Holds(o, board, [.. locked, .. plan.Notes]);
        var held = locked.Concat(holds).Concat(notes).ToList();
        if (held.Count == 0)
        {
            return;
        }

        html.Append($"<div class=logbar><h2>Held ({locked.Count + holds.Count + plan.Notes.Count})</h2><a href=\"/plan\" style=\"font-size:13px\">All, with search ›</a></div>");
        foreach (var line in held.Take(Glance))
        {
            html.Append($"<p class=muted style=\"font-size:12px\">{line}</p>");
        }

        if (held.Count > Glance)
        {
            html.Append($"<p class=muted style=\"font-size:12px\">and {held.Count - Glance} more lines</p>");
        }
    }

    // A held story some harness's job has locked: the lock first (machine, job, last renewal), then the
    // holds it wears, which wait for the job to end.
    internal static List<string> Locked(HarnessOptions o, BoardView? board)
    {
        var lines = new List<string>();
        foreach (var story in (board?.Held ?? []).GroupBy(h => h.Story))
        {
            if (story.FirstOrDefault(h => h.Lock is not null)?.Lock is not { } l) continue;
            var holds = story.Where(h => h.Lock is null).Select(h => $"`{h.Hold}`");
            lines.Add(StatusPage.Linked(o, $"#{story.Key}: locked by {l.Machine}'s {l.Job}, renewed {StatusPage.Local(l.Renewed):HH:mm} — then {string.Join(", ", holds)}"));
        }
        return lines;
    }

    // One line per hold a person owns (Labels.Held), naming its stories: a story another line of the
    // section already names for that hold (its lock's line, a stalled note's, a PR's) is left out of it.
    internal static List<string> Holds(HarnessOptions o, BoardView? board, IReadOnlyList<string> others)
    {
        var lines = new List<string>();
        foreach (var hold in Labels.Held)
        {
            var stories = (board?.Held ?? []).Where(h => h.Hold == hold).Select(h => h.Story).Distinct()
                .Where(story => !others.Any(line => Names(line, story, hold))).ToList();
            if (stories.Count == 0) continue;
            var more = stories.Count > Glance ? $" and {stories.Count - Glance} more" : "";
            lines.Add(StatusPage.Linked(o, $"`{hold}` ({stories.Count}): {string.Join(" ", stories.Take(Glance).Select(n => $"#{n}"))}{more}"));
        }
        return lines;
    }

    static bool Names(string line, int story, string hold)
    {
        var said = line.Contains($"`{hold}`", StringComparison.Ordinal) || hold == Labels.Stalled && line.Contains(" stalled in ", StringComparison.Ordinal);
        return said && Regex.IsMatch(line, $@"(?<!PR )#{story}(?!\d)");
    }

    // A stalled story is one note each; they read as one line per stage, the first few named. Any other
    // note stays a line of its own.
    internal static List<string> Held(IReadOnlyList<string> notes)
    {
        var parsed = notes.Select(n => (Note: n, Match: HeldNote().Match(n))).ToList();
        var lines = parsed.Where(h => !h.Match.Success).Select(h => StatusPage.Esc(h.Note)).ToList();

        foreach (var stage in parsed.Where(h => h.Match.Success).GroupBy(h => h.Match.Groups[2].Value))
        {
            var stories = stage.Select(h => $"#{h.Match.Groups[1].Value}").ToList();
            var more = stories.Count > Glance ? $" and {stories.Count - Glance} more" : "";
            lines.Add($"{stories.Count} stalled in {StatusPage.Esc(stage.Key)}, a hand moves them: {string.Join(" ", stories.Take(Glance))}{more}");
        }

        return lines;
    }

    public static string List(HarnessOptions o, Plan? plan, string? q, string? tier, int? page, int? held)
    {
        var html = JobsPage.Head("Plan");
        html.Append($"<p class=muted style=\"font-size:13px\"><a href=\"/\">← Status</a></p><h1>Plan <small class=muted>{StatusPage.Esc(o.Machine)} · what the last pass planned</small></h1>");
        if (plan is null)
        {
            html.Append("<p class=muted>No pass has run yet.</p>");
            return html.ToString();
        }

        var tiers = plan.Items.Select(item => item.Tier).Distinct().Order().ToList();
        html.Append("<form class=filters method=get action=\"/plan\">");
        html.Append($"<input name=q placeholder=\"Search\" size=24 value=\"{StatusPage.Esc(q ?? "")}\">");
        html.Append(JobsPage.Select("tier", "Every tier", tiers.Select(t => (t, t)), tier));
        html.Append("<button>Filter</button>");
        if (!string.IsNullOrEmpty(q) || !string.IsNullOrEmpty(tier))
        {
            html.Append("<a href=\"/plan\">Clear</a>");
        }

        html.Append("</form>");

        var items = plan.Items
            .Select((item, i) => (Rank: i + 1, Item: item))
            .Where(r => string.IsNullOrEmpty(tier) || r.Item.Tier == tier)
            .Where(r => Matches(q, r.Item.ToString(), r.Item.Tier, r.Item.Why))
            .ToList();
        var at = Pager.Clamp(page, items.Count, PageSize);

        html.Append($"<h2>Plan ({plan.Items.Count})</h2>");
        if (items.Count == 0)
        {
            html.Append("<p class=muted>Nothing in the plan matches.</p>");
        }
        else
        {
            Table(html, o, items.Skip((at - 1) * PageSize).Take(PageSize));
            Pager.Render(html, at, items.Count, PageSize, "item", p => Query(q, tier, p, held), "‹ Previous", "Next ›");
        }

        var notes = plan.Notes.Where(n => Matches(q, n)).ToList();
        if (plan.Notes.Count == 0)
        {
            return html.ToString();
        }

        var heldAt = Pager.Clamp(held, notes.Count, PageSize);
        html.Append($"<h2>Held ({plan.Notes.Count})</h2>");
        if (notes.Count == 0)
        {
            html.Append("<p class=muted>No held story matches.</p>");
            return html.ToString();
        }

        foreach (var note in notes.Skip((heldAt - 1) * PageSize).Take(PageSize))
        {
            html.Append($"<p class=muted style=\"font-size:12px;margin:3px 0\">{StatusPage.Linked(o, note)}</p>");
        }

        Pager.Render(html, heldAt, notes.Count, PageSize, "note", p => Query(q, tier, page, p), "‹ Previous", "Next ›");
        return html.ToString();
    }

    static void Table(StringBuilder html, HarnessOptions o, IEnumerable<(int Rank, WorkItem Item)> rows)
    {
        html.Append("<table class=r><tr><th class=n>#</th><th>Tier</th><th>Work</th></tr>");
        foreach (var (rank, item) in rows)
        {
            html.Append($"<tr><td class=n>{rank}</td><td><span class=b>{StatusPage.Esc(item.Tier)}</span></td><td>{StatusPage.Linked(o, item.ToString())}</td></tr>");
        }

        html.Append("</table>");
    }

    internal static bool Matches(string? q, params string[] fields)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return true;
        }

        return q.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => fields.Any(f => f.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    static string Query(string? q, string? tier, int? page, int? held)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(q))
        {
            parts.Add($"q={Uri.EscapeDataString(q)}");
        }

        if (!string.IsNullOrEmpty(tier))
        {
            parts.Add($"tier={Uri.EscapeDataString(tier)}");
        }

        if (page is > 1)
        {
            parts.Add($"page={page}");
        }

        if (held is > 1)
        {
            parts.Add($"held={held}");
        }

        return parts.Count == 0 ? "/plan" : "/plan?" + string.Join("&amp;", parts);
    }
}
