// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Builds;

// A browser suite a pin's gate owes: a Release worker's Suite, `{Product}` filled in.
public sealed record FleetSuite(string Worker, string Product, string Suite)
{
    // The test project's name, as a green verdict names the suites it ran.
    public string Project => Path.GetFileNameWithoutExtension(Suite);
}

// The browser suites every pin's gate runs before it lands: those the fleet's Release workers name for
// the default repository — every Release worker of the shared configuration with a Suite, enabled on
// this machine or not, since a machine turns one off only in its Local. A machine gates a pin only when
// it runs them all, and a pin lands only on a green that ran them, whichever machine gave it.
public static class PinSuites
{
    // The default repository's suites, or those of the repository `repo` names.
    public static IReadOnlyList<FleetSuite> Fleet(HarnessOptions o, string? repo = null)
    {
        var home = o.Repositories.Count(r => r.Label is null) == 1 ? o.DefaultRepository.Name : null;
        return o.Workers
            .Where(w => string.Equals(w.Value.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Value.Suite is not null && !w.Value.Integration
                && (repo is null
                    ? w.Value.Repository is null || w.Value.Repository == home
                    : w.Value.Repository == repo || (w.Value.Repository is null && repo == o.DefaultRepository.Name)))
            .OrderBy(w => w.Value.Product ?? w.Key, StringComparer.OrdinalIgnoreCase)
            .Select(w => new FleetSuite(w.Key, w.Value.Product ?? w.Key, w.Value.Suite!.Replace("{Product}", w.Value.Product ?? w.Key, StringComparison.Ordinal)))
            .ToList();
    }

    // The fleet's suites a pin's gate on this machine would skip: every one when its gate is a worker's
    // Command (which runs none), else each whose worker is off, whose cut left no record here, or whose
    // record here holds more reds than a whole run leaves out (DotNetBuilder.WholeLeavesOutMost): without
    // them the suite is not run whole. The records are the default repository's unless `repo` names one.
    public static IReadOnlyList<FleetSuite> Skipped(HarnessOptions o, string? repo, bool command)
    {
        var fleet = Fleet(o);
        if (command || fleet.Count == 0) return fleet;
        var whole = SuiteRecords.Load(o.WorkRoot, repo ?? o.DefaultRepository.Name).Where(r => r.Suite is not null && r.Red.Count <= DotNetBuilder.WholeLeavesOutMost)
            .Select(r => r.Worker).ToHashSet(StringComparer.Ordinal);
        return fleet.Where(s => !o.Workers[s.Worker].Enabled || !whole.Contains(s.Worker)).ToList();
    }

    // Products as a note names their suites: «Optical's, Site's and Therapy's».
    public static string Possessive(IReadOnlyList<string> products)
    {
        var owned = products.Select(p => $"{p}'s").ToList();
        return owned.Count <= 1 ? string.Concat(owned) : $"{string.Join(", ", owned[..^1])} and {owned[^1]}";
    }

    // The browser suites of those products, as the planner's note names them: «Optical's browser suite».
    public static string Owned(IReadOnlyList<string> products)
    {
        return $"{Possessive(products)} browser suite{(products.Count == 1 ? "" : "s")}";
    }

    // What a machine lacks of the fleet's suites: «all three» when it lacks every one.
    public static string Lacked(IReadOnlyList<string> lacks, int fleet)
    {
        if (lacks.Count < fleet) return Possessive(lacks);
        return fleet switch
        {
            1 => "it",
            2 => "both",
            3 => "all three",
            _ => $"all {fleet}",
        };
    }
}
