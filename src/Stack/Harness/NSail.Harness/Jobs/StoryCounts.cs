// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// How many tries a story used, as one line of a builder's and an analyst's dossier. The first three
// counts are read from what every machine sees, the thread's markers and the board's label events; the
// last is this machine's, as the daily cap counts it (HarnessLoop.Capped). It decides nothing: the
// dead-voyage stall and the cap keep their own reads.
public sealed class StoryCounts(JobContext ctx, JobHistory history)
{
    // How long before its `harness:elsewhere-asked` the `stalled` that routes a story was put on: the builder labels
    // just before it says, so an older one is a real stall the story already wore.
    static readonly TimeSpan RoutedWithin = TimeSpan.FromMinutes(5);

    // The builder's: `dead` is the run of dead voyages the voyage starting now was let sail on.
    public Task<string> ForBuilder(WorkItem item, int n, string title, int dead, CancellationToken ct)
    {
        return Line(item, n, title, dead, ct);
    }

    // The analyst's: on a story stalled, the run of dead voyages that ran up to the stall, not the
    // nothing the count starts from after it.
    public async Task<string> ForAnalyst(WorkItem item, int n, string title, bool stalled, CancellationToken ct)
    {
        var dead = stalled && (await ctx.Board.LabelEvents(n, [Labels.Stalled], ct)).LastOrDefault(e => e.On) is { } stall
            ? await DeadBefore(n, stall.At, ct)
            : (await DevJob.DeadVoyages(ctx, n, ct)).Tries;
        return await Line(item, n, title, dead, ct);
    }

    async Task<string> Line(WorkItem item, int n, string title, int dead, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var thread = await ctx.Board.Comments(n, ct);
        var lift = await ctx.LastLift(n, ct);
        var voyages = thread.Count(c => ctx.Markers.Says(c, Markers.Sailed, login) || ctx.Markers.VoyageFromOf(c, login) is not null);
        var asked = thread.Where(c => ctx.Markers.Says(c, Markers.ElsewhereAsked, login)).Select(c => c.At).ToList();
        var stalled = (await ctx.Board.LabelEvents(n, [Labels.Stalled], ct)).Where(e => e.On).Select(e => e.At).ToList();
        var routing = Routing(stalled, asked);
        var stalls = stalled.Count(at => (lift is null || at > lift) && !routing.Contains(at));
        var seated = history.Seated(JobContext.HolderOf(item), CapSince(lift, DateTimeOffset.UtcNow));
        var cap = CapOf(ctx.Options, item) is { } c && !ctx.Texts.IsRed(title) ? $" of {c}" : "";
        return $"Voyages so far: {voyages} · dead in a row: {dead} · stalls since a person last moved it: {stalls} · {Kind(item.Kind)} today on {ctx.Options.Machine}: {seated}{cap}";
    }

    // The `stalled` a builder's ending (an `elsewhere`, a `done`, a red's question) put on only to route a story
    // with a PR open to the analysis, which it says right after (DevJob.Deliver): the last one put on within
    // RoutedWithin before each such comment. No stall.
    static HashSet<DateTimeOffset> Routing(IReadOnlyList<DateTimeOffset> stalled, IReadOnlyList<DateTimeOffset> asked)
    {
        var routing = new HashSet<DateTimeOffset>();
        foreach (var a in asked)
        {
            if (stalled.Where(at => at <= a).DefaultIfEmpty().Max() is var at && at != default && a - at <= RoutedWithin) routing.Add(at);
        }
        return routing;
    }

    // DevJob.DeadVoyages's run as it stood when `stall` was labeled: since the later of a hand's lift, the
    // stall before it and the comment that stalled the story for its dead voyages before it.
    async Task<int> DeadBefore(int n, DateTimeOffset stall, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var lift = await ctx.LastLift(n, ct);
        var before = (await ctx.Board.LabelEvents(n, [Labels.Stalled], ct)).Where(e => e.On && e.At < stall).Select(e => (DateTimeOffset?)e.At).Max();
        var thread = (await ctx.Board.Comments(n, ct)).Where(c => c.At < stall).OrderBy(c => c.At).ToList();
        var notice = thread.LastOrDefault(c => ctx.Markers.Says(c, Markers.DeadStalled, login))?.At;
        var since = new[] { lift, before, notice }.Max();
        var said = thread.Where(c => (since is null || c.At > since) && ctx.Markers.Says(c, Markers.Voyage, login) && !ctx.Markers.Says(c, Markers.DeadStalled, login))
            .Select(c => (From: ctx.Markers.VoyageFromOf(c, login), c.At)).ToList();
        return DevJob.Count(said, await ctx.PushTimes(n, ct), since);
    }

    static string Kind(WorkKind kind)
    {
        return kind switch
        {
            WorkKind.Dev => "builds",
            WorkKind.Analyze => "analyses",
            _ => $"{kind.ToString().ToLowerInvariant()} jobs",
        };
    }

    // The worker's daily cap over the job, null where none applies: none set, or a job sent by hand. A
    // red's story is exempt too, by its title.
    internal static int? CapOf(HarnessOptions options, WorkItem item)
    {
        return item.Tier != "manual" && item.Worker is { } name && options.Workers.TryGetValue(name, out var worker) ? worker.DailyCap : null;
    }

    // What the cap counts from: a day back, or a hand's last lift when later.
    internal static DateTimeOffset CapSince(DateTimeOffset? lifted, DateTimeOffset now)
    {
        var day = now - TimeSpan.FromDays(1);
        return lifted > day ? lifted.Value : day;
    }
}
