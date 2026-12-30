// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;

namespace NSail.Harness.Pruning;

// Which versions of a container package stay and which go. A package with no tagged version is not
// touched. Of one with tags, the Keep newest tagged versions stay, the ones that wear a pre-release's tags alone
// (ReleaseVersion.PreRelease) counted apart — the builds of one release push no version out —, and every version wearing a pinned tag;
// each kept tagged version keeps the untagged ones created in the window before it (its own instant
// included), since a multi-arch list points at untagged platform manifests and deleting them breaks its
// pulls; every untagged version newer than the newest tagged one stays, a push in flight. The rest goes.
public static class PackagePrune
{
    public static readonly TimeSpan SiblingWindow = TimeSpan.FromMinutes(15);

    public static PrunePlan Select(IReadOnlyList<ContainerVersion> versions, int keep, IReadOnlyCollection<string> pinned)
    {
        var tagged = versions.Where(v => v.Tags.Count > 0).OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).ToList();
        if (tagged.Count == 0) return new PrunePlan(versions, []);
        var builds = tagged.ToLookup(v => v.Tags.All(ReleaseVersion.PreRelease));
        var keptTagged = builds[false].Take(keep).Concat(builds[true].Take(keep)).Concat(tagged.Where(v => v.Tags.Any(t => pinned.Contains(t, StringComparer.Ordinal)))).ToList();
        var newest = tagged[0].CreatedAt;
        var kept = keptTagged.Select(v => v.Id).ToHashSet();
        foreach (var v in versions.Where(v => v.Tags.Count == 0))
        {
            if (v.CreatedAt > newest || keptTagged.Any(k => v.CreatedAt <= k.CreatedAt && v.CreatedAt >= k.CreatedAt - SiblingWindow)) kept.Add(v.Id);
        }
        return new PrunePlan(versions.Where(v => kept.Contains(v.Id)).ToList(), versions.Where(v => !kept.Contains(v.Id)).ToList());
    }

    // Every container package of the owner, pruned as Select says: one whose versions were not read whole
    // loses nothing, and a dry run deletes nothing. What each package keeps and loses goes to `log`.
    public static async Task<PruneTally> Run(IContainerPackages registry, string owner, int keep, IReadOnlyDictionary<string, List<string>> pinned, bool dryRun, TextWriter log, CancellationToken ct)
    {
        IReadOnlyList<string> names;
        try
        {
            names = await registry.Names(owner, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await log.WriteLineAsync($"the container packages of {owner} were not read: {e.Message}");
            return new PruneTally(0, 0, 0, 1);
        }

        int kept = 0, deleted = 0, failed = 0;
        foreach (var name in names)
        {
            IReadOnlyList<ContainerVersion> versions;
            try
            {
                versions = await registry.Versions(owner, name, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed++;
                await log.WriteLineAsync($"{name}: its versions were not read whole, nothing deleted: {e.Message}");
                continue;
            }

            var plan = Select(versions, keep, pinned.TryGetValue(name, out var tags) ? tags : []);
            kept += plan.Keep.Count;
            await log.WriteLineAsync($"{name}: {versions.Count} version(s), {plan.Keep.Count} kept, {plan.Delete.Count} {(dryRun ? "would be deleted" : "to delete")}");
            var broke = false;
            foreach (var v in plan.Delete)
            {
                var said = $"  {v.Id} {v.CreatedAt:yyyy-MM-dd HH:mm} {(v.Tags.Count == 0 ? "untagged" : string.Join(",", v.Tags))}";
                if (dryRun)
                {
                    deleted++;
                    await log.WriteLineAsync($"{said}: would delete");
                    continue;
                }
                try
                {
                    await registry.Delete(owner, name, v.Id, ct);
                    deleted++;
                    await log.WriteLineAsync($"{said}: deleted");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    broke = true;
                    await log.WriteLineAsync($"{said}: not deleted: {e.Message}");
                }
            }
            if (broke) failed++;
        }
        return new PruneTally(names.Count, kept, deleted, failed);
    }

    // The run's one line for the log store, which keeps numbers and drops every string a record carries.
    public static void Summarize(ILogger log, PruneTally tally, bool dryRun)
    {
        var level = tally.Failed > 0 ? LogLevel.Warning : LogLevel.Information;
        if (dryRun)
        {
            log.Log(level, "container packages pruned, dry run: {Packages} packages, {Kept} versions kept, {Deleted} would be deleted, {Failed} failed",
                tally.Packages, tally.Kept, tally.Deleted, tally.Failed);
        }
        else
        {
            log.Log(level, "container packages pruned: {Packages} packages, {Kept} versions kept, {Deleted} deleted, {Failed} failed",
                tally.Packages, tally.Kept, tally.Deleted, tally.Failed);
        }
    }
}

public sealed record PrunePlan(IReadOnlyList<ContainerVersion> Keep, IReadOnlyList<ContainerVersion> Delete);

// A run's counts: packages read, versions kept and deleted (or that a dry run would delete), and packages
// that failed (their versions not read whole, or a deletion refused); a listing that failed is one.
public sealed record PruneTally(int Packages, int Kept, int Deleted, int Failed);
