// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// A run's failed tests run once more, by name, on the tree a checkout holds. Red: the ones red there too,
// as the failure set names them, a theory's case by its arguments. Unsaid: what the run could not judge,
// each with why. Ran: false when it judged no test at all.
public sealed record FailedAgain(IReadOnlySet<string> Red, IReadOnlyList<string> Unsaid, string Output, bool Ran = true)
{
    // A filter past this could outrun a command line: the project runs whole instead.
    const int FilterMost = 20_000;

    public static FailedAgain NotRun(string why)
    {
        return new FailedAgain(new HashSet<string>(), [why], "", Ran: false);
    }

    // Each test runs in the project whose name opens its own, a browser suite's in its worker's environment.
    public static async Task<FailedAgain> Run(IBuilder builder, string dir, IReadOnlySet<string> failed, IReadOnlyList<GateSuite> suites, IDictionary<string, string> env, DateTimeOffset until, TextWriter log, CancellationToken ct, string? runAs = null)
    {
        var projects = (await Shell.GitOut(ct, dir, "ls-files", "*.csproj")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var red = new HashSet<string>(StringComparer.Ordinal);
        var unsaid = new List<string>();
        var output = new System.Text.StringBuilder();
        var ran = false;
        foreach (var group in SuiteRecords.Reds(failed).GroupBy(t => ProjectOf(t, projects)))
        {
            if (group.Key is not { } project)
            {
                unsaid.Add($"no test project there is named for {string.Join(", ", group.Take(5).Select(t => $"`{t}`"))}{(group.Count() > 5 ? $" and {group.Count() - 5} more" : "")}");
                continue;
            }
            var name = $"`{Path.GetFileNameWithoutExtension(project)}`";
            var left = until - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                unsaid.Add($"no time was left on the gate's clock for {name}");
                continue;
            }
            // A display name that is no plain one would break the filter for the rest: it goes unmatched.
            var names = group.Where(SuiteRecords.Plain).ToList();
            if (names.Count == 0)
            {
                unsaid.Add($"no test of {name} can be asked for by its name");
                continue;
            }
            var filter = ReleaseJob.Filter(names);
            var suite = suites.FirstOrDefault(s => DotNetBuilder.Normalize(s.Record.Suite!) == project);
            var result = await builder.Suite(dir, project, filter.Length > FilterMost ? null : filter, suite?.Env ?? env, left, log, ct, runAs);
            output.AppendLine(result.Output);
            var found = GateJob.FailureSet(result.Output, dir);
            var tests = found.Where(f => f.StartsWith("Failed ", StringComparison.Ordinal)).ToList();
            red.UnionWith(tests.Where(failed.Contains));
            var none = result.Output.Contains(ReleaseJob.NoMatch, StringComparison.Ordinal);
            ran |= tests.Count > 0 || result.ExitCode == 0 && !none;
            if (result.TimedOut) unsaid.Add($"{name} ran out of the gate's clock");
            else if (result.ExitCode != 0 && tests.Count == 0) unsaid.Add(found.Count > 0 ? $"{name} does not build" : $"the run of {name} broke");
            else if (result.ExitCode == 0 && none) unsaid.Add($"{name} has no test by those names");
        }
        return new FailedAgain(red, unsaid, output.ToString(), ran);
    }

    static string? ProjectOf(string test, IReadOnlyList<string> projects)
    {
        return projects.Where(p => test.StartsWith(Path.GetFileNameWithoutExtension(p) + ".", StringComparison.Ordinal))
            .MaxBy(p => Path.GetFileNameWithoutExtension(p).Length);
    }
}
