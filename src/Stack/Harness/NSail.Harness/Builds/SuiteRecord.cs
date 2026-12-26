// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NSail.Harness.Builds;

// What a release worker's whole suite run leaves for the gates after it, on its machine's disk and on
// the fleet's (FleetRecords): the tests it found red, which are the release's and not a change's, and
// for a suite that writes one (HARNESS_SUITE_MAP) its map — each test class, the seconds it took and
// the projects whose pages it opened.
public sealed record SuiteRecord
{
    public required string Worker { get; init; }

    // The suite's project, repository-relative; null for the integration suite.
    public string? Suite { get; init; }

    public required string Sha { get; init; }

    public DateTimeOffset At { get; init; }

    public IReadOnlyList<string> Red { get; init; } = [];

    public IReadOnlyDictionary<string, SuiteClass> Classes { get; init; } = new Dictionary<string, SuiteClass>();

    // The seconds each test project of the run took, by file name without extension: what the gate's
    // budget plans an integration project by.
    public IReadOnlyDictionary<string, double> Projects { get; init; } = new Dictionary<string, double>();
}

public sealed record SuiteClass
{
    public double Seconds { get; init; }

    // The projects whose pages the class opened, by file name without extension.
    public IReadOnlyList<string> Projects { get; init; } = [];
}

// A suite a gate runs part of: its record and the environment its release worker runs it in. Unable:
// why this machine cannot run it (an endpoint its worker needs does not answer), null when it can.
public sealed record GateSuite(SuiteRecord Record, IDictionary<string, string> Env, string? Unable = null);

// The suites a gate runs past its own tests (BuildOptions.GateIntegration, GateMinutes): the
// integration suite's record, for its reds and times, and the browser suites. Whole: a pin's gate, which runs
// every browser suite whole, whatever the change reaches and whatever GateMinutes says. Unrecorded: the
// fleet's browser suites no record names, which a change that affects one leaves to the cut.
// IntegrationUnable: why this machine cannot run the integration suite's projects.
public sealed record GateSuites(SuiteRecord? Integration, IReadOnlyList<GateSuite> Browser, bool Whole = false)
{
    public IReadOnlyList<string> Unrecorded { get; init; } = [];

    public string? IntegrationUnable { get; init; }

    // What the gate's selected run covered, as the builder fills it.
    public SelectedRun Selected { get; } = new();

    // How far the whole suites went, as the builder fills it.
    public EveryRun Every { get; } = new();
}

// How far a pin's gate took the browser suites (GateSuites.Whole), as the builder saw it run.
public sealed class EveryRun
{
    // The gate came to the suites: false when the build or a test before them ended it.
    public bool Reached { get; set; }

    // The suites that ran, green or red, by project name; one the tree no longer has is in neither list.
    public List<string> Ran { get; } = [];

    // The suites that did not run to their end, each with why.
    public List<string> Short { get; } = [];
}

// The classes of a browser suite a gate runs: as vstest filter terms, and the seconds the cut took for them.
public sealed record SuiteSelection(IReadOnlyList<string> Terms, double Seconds, string Why);

// The records on a machine's disk, one per repository and worker, under the work root: what a pin's gate
// on that machine runs by; and the map a suite run writes.
public static partial class SuiteRecords
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Folder(string workRoot, string repo)
    {
        return Path.Combine(workRoot, "suites", repo.Replace('/', '_'));
    }

    public static void Save(string workRoot, string repo, SuiteRecord record)
    {
        var folder = Folder(workRoot, repo);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, record.Worker + ".json");
        var temp = file + ".tmp";
        File.WriteAllText(temp, Write(record));
        File.Move(temp, file, overwrite: true);
    }

    public static IReadOnlyList<SuiteRecord> Load(string workRoot, string repo)
    {
        var folder = Folder(workRoot, repo);
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal).Select(f => Parse(File.ReadAllText(f))).OfType<SuiteRecord>().ToList();
    }

    public static string Write(SuiteRecord record)
    {
        return JsonSerializer.Serialize(record, Json);
    }

    // A record another version of the Harness wrote in another shape is no record: the next cut writes it again.
    public static SuiteRecord? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SuiteRecord>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Each worker's newest record of those given, by the time its run ended; of two that ended at once, the first given.
    public static IReadOnlyList<SuiteRecord> Newest(params IEnumerable<SuiteRecord>[] records)
    {
        return records.SelectMany(r => r).GroupBy(r => r.Worker, StringComparer.Ordinal)
            .Select(g => g.MaxBy(r => r.At)!).OrderBy(r => r.Worker, StringComparer.Ordinal).ToList();
    }

    // The classes a suite's own run wrote, as `{ "classes": { name: { "seconds", "projects" } } }`.
    public static IReadOnlyDictionary<string, SuiteClass> ReadMap(string file)
    {
        var map = JsonSerializer.Deserialize<WrittenMap>(File.ReadAllText(file), Json);
        return map?.Classes ?? new Dictionary<string, SuiteClass>();
    }

    // The red tests of a run's failure set ("Failed Name.Of.Test(args)"): their names, arguments left out.
    public static IReadOnlyList<string> Reds(IEnumerable<string> failures)
    {
        return failures.Where(f => f.StartsWith("Failed ", StringComparison.Ordinal))
            .Select(f => f["Failed ".Length..].Trim())
            .Select(f => f.IndexOf('(') is var at and > 0 ? f[..at] : f)
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    // The seconds each test project took, off the summary line `dotnet test` writes for it
    // ("Passed!  - Failed: 0, … Duration: 1 m 2 s - Name.dll (net11.0)").
    public static IReadOnlyDictionary<string, double> Durations(string output)
    {
        var took = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Summary().Matches(output))
        {
            var seconds = 0d;
            foreach (Match unit in Unit().Matches(m.Groups[1].Value))
            {
                var n = double.Parse(unit.Groups[1].Value, CultureInfo.InvariantCulture);
                seconds += unit.Groups[2].Value switch { "h" => n * 3600, "m" => n * 60, "s" => n, _ => n / 1000 };
            }
            took[m.Groups[2].Value] = took.GetValueOrDefault(m.Groups[2].Value) + seconds;
        }
        return took;
    }

    // A suite's classes a change can break: those that opened a page of a project it reaches (by the
    // project's file name without extension), and those whose own file it changed. A changed file of
    // the suite that declares no test class of its own (a fixture, a helper, the project) reaches
    // every class. Null: nothing selected.
    public static SuiteSelection? Select(SuiteRecord record, Func<string, bool> reached, IReadOnlyList<string> changed, Func<string, string?> read)
    {
        if (record.Suite is not { } suite || record.Classes.Count == 0) return null;
        var folder = (Path.GetDirectoryName(suite) ?? "").Replace('\\', '/') + "/";
        var chosen = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var why = new List<string>();
        var known = record.Classes.Where(c => c.Value.Projects.Any(reached)).ToList();
        foreach (var (name, entry) in known) chosen[name + "."] = entry.Seconds;
        if (known.Count > 0) why.Add($"{known.Count} opening a page of a project the change reaches");

        var average = record.Classes.Values.Average(c => c.Seconds);
        foreach (var file in changed.Where(f => f.Replace('\\', '/').StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var own = record.Classes.Where(c => c.Key.EndsWith("." + stem, StringComparison.Ordinal)).ToList();
            if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
            if (own.Count > 0 && read(file) is null) continue;
            if (own.Count > 0)
            {
                foreach (var (name, entry) in own) chosen[name + "."] = entry.Seconds;
                why.Add($"{stem} changed");
            }
            else if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && DeclaresTests(read(file), stem))
            {
                chosen["." + stem + "."] = average;
                why.Add($"{stem} new");
            }
            else if (read(file) is not null || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return new SuiteSelection(record.Classes.Keys.Order(StringComparer.Ordinal).Select(c => c + ".").ToList(), record.Classes.Values.Sum(c => c.Seconds), $"{Path.GetFileName(file)} changed, which every class may use");
            }
        }

        return chosen.Count == 0 ? null : new SuiteSelection(chosen.Keys.ToList(), chosen.Values.Sum(), string.Join("; ", why));
    }

    // The vstest filter over a selection's terms, the release's reds left out.
    public static string Filter(IReadOnlyList<string> terms, IReadOnlyList<string> red, string? narrowed = null)
    {
        var any = terms.Count == 0 ? null : "(" + string.Join('|', terms.Select(t => "FullyQualifiedName~" + t)) + ")";
        var parts = new[] { narrowed is null ? null : $"({narrowed})", any }.OfType<string>()
            .Concat(red.Where(Plain).Select(r => "FullyQualifiedName!=" + r));
        return string.Join('&', parts);
    }

    // A name vstest's filter reads as written: no operator or escape inside it.
    internal static bool Plain(string name)
    {
        return name.IndexOfAny(['(', ')', '&', '|', '=', '!', '~', '\\', ' ']) < 0;
    }

    static bool DeclaresTests(string? source, string stem)
    {
        return source is not null && source.Contains("class " + stem, StringComparison.Ordinal)
            && (source.Contains("[Fact", StringComparison.Ordinal) || source.Contains("[Theory", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^\s*(?:Passed|Failed)!\s+-.*Duration:\s*([^-\r\n]+?)\s+-\s+(\S+?)\.dll\b", RegexOptions.Multiline)]
    private static partial Regex Summary();

    [GeneratedRegex(@"([\d.]+)\s*(ms|h|m|s)\b")]
    private static partial Regex Unit();

    sealed class WrittenMap
    {
        [JsonPropertyName("classes")]
        public Dictionary<string, SuiteClass>? Classes { get; set; }
    }
}
