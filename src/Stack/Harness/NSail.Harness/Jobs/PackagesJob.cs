// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;
using NSail.Harness.Pruning;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A Packages worker's prune of the default repository owner's container packages (PackagePrune), once per
// firing of its schedule by one harness (its lock, then its mark on main's head). No agent runs.
public sealed class PackagesJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var name = Item.Worker!;
        var w = ctx.Options.Workers[name];
        if (ctx.Packages is not { } registry) return new JobOutcome("the host registers no container packages", Failed: true);
        var log = ctx.Logs.CreateLogger($"packages:{name}");

        var context = Markers.ScheduledContext(WorkKind.Packages, name);
        var marks = await ctx.Repo.Statuses(ct: ct);
        var fired = w.When.Schedule is { } schedule ? Conditions.LastFiring(schedule, DateTimeOffset.UtcNow) : null;
        // The plan may be older than another harness's prune of this firing, done since: read again under the lock.
        if (fired is not null && !HarnessLoop.ScheduledDue(marks, context, fired))
        {
            return new JobOutcome("this firing's prune was already done", Idle: true);
        }

        string said;
        bool failed;
        if (ctx.Options.Packages.ResolveToken() is null)
        {
            log.LogWarning("Harness:Packages resolves no token: no container package is pruned");
            said = "no token: nothing pruned";
            failed = true;
        }
        else
        {
            PruneTally tally;
            await using (var file = new StreamWriter(logPath, append: true) { AutoFlush = true })
            {
                var owner = ctx.Repo.Name.Split('/')[0];
                await file.WriteLineAsync($"== packages {name}: {owner}'s container packages, keep {w.Keep}{(w.DryRun ? ", dry run" : "")}");
                tally = await PackagePrune.Run(registry, owner, w.Keep, w.Pinned, w.DryRun, file, ct);
            }
            PackagePrune.Summarize(log, tally, w.DryRun);
            said = $"{tally.Packages} package(s), {tally.Kept} kept, {tally.Deleted} {(w.DryRun ? "would be deleted" : "deleted")}, {tally.Failed} failed";
            failed = tally.Failed > 0;
        }

        // Marked whatever it found: a firing is pruned once, and what failed waits for the next. The job
        // still ends failed when a package did or there was no token, so its record says so.
        var head = await ctx.Repo.Head(ctx.Repo.DefaultBranch, ct);
        await ctx.Repo.SetStatus(head, context, "success", $"packages pruned by {ctx.Options.Machine}", ct);
        return new JobOutcome(said, Failed: failed);
    }
}
