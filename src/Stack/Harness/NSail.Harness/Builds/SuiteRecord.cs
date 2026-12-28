// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NSail.Harness.Builds;

// What a release worker's whole suite run leaves for the gates after it, on its machine's disk and on
// the fleet's (FleetRecords): the tests it found red, which are the release's and not a change's, and
// for a suite that writes one (HARNESS_SUITE_MAP) its map — each test class, the seconds it took, the
// projects whose pages it opened and how it runs.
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

    // Runs in every gate its suite's project is affected in, whatever pages the change reaches.
    public bool Always { get; init; }

    // "pages": the class walks one row per page, and walks only those of the projects HARNESS_SUITE_REACHED names.
    public string? Narrows { get; init; }

    // The pages it opened, each with its project.
    [JsonConverter(typeof(SuitePagesConverter))]
    public IReadOnlyList<SuitePage> Pages { get; init; } = [];

    [JsonIgnore]
    public bool NarrowsByPage => string.Equals(Narrows, "pages", StringComparison.OrdinalIgnoreCase);
}

public sealed record SuitePage(string Page, string Project);

// A suite writes its pages as a list of { "page", "project" } or as an object of page to project, or of
// page to an object with its project. An entry with no project is left out, never a map that does not read.
sealed class SuitePagesConverter : JsonConverter<IReadOnlyList<SuitePage>>
{
    static readonly string[] PageNames = ["page", "path", "route", "url"];

    public override IReadOnlyList<SuitePage> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var entries = root.ValueKind switch
        {
            JsonValueKind.Array => root.EnumerateArray().Select(e => (Page: Text(e, PageNames), Project: Text(e, "project"))),
            JsonValueKind.Object => root.EnumerateObject().Select(p => (Page: (string?)p.Name, Project: p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : Text(p.Value, "project"))),
            _ => [],
        };
        return entries.Where(e => !string.IsNullOrEmpty(e.Project)).Select(e => new SuitePage(e.Page ?? "", e.Project!)).ToList();
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<SuitePage> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var (page, project) in value)
        {
            writer.WriteStartObject();
            writer.WriteString("page", page);
            writer.WriteString("project", project);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    static string? Text(JsonElement entry, params string[] names)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;
        return entry.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Select(p => p.Value.GetString()).FirstOrDefault();
    }
}

// A suite a gate runs part of: its record and the environment its release worker runs it in. Unable:
// why this machine cannot run it (an endpoint its worker needs does not answer), null when it can.
public sealed record GateSuite(SuiteRecord Record, IDictionary<string, string> Env, string? Unable = null);

// The suites a gate runs past its own tests (BuildOptions.GateIntegration, GateMinutes): the
// integration suite's record, for its reds and times, and the browser suites. Whole: a pin's gate, which runs
// every browser suite whole, whatever the change reaches and whatever GateMinutes says. Unrecorded: the
// fleet's browser suites no record names, which a change that affects one leaves to the cut.
// IntegrationUnable: why this machine cannot run the integration suite's projects. Listed: the tests the
// analysis of the PR's story listed, which run whatever the change reaches; none for a PR of no story.
public sealed record GateSuites(SuiteRecord? Integration, IReadOnlyList<GateSuite> Browser, bool Whole = false)
{
    public IReadOnlyList<string> Unrecorded { get; init; } = [];

    public IReadOnlyList<StoryTest> Listed { get; init; } = [];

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

    // How many tests red at its cut each suite that ran left out, by project name; none for a suite that left out none.
    public Dictionary<string, int> LeftOut { get; } = [];
}

// The classes of a browser suite a gate runs, as pieces whose Class is the vstest filter's term
// (`Name.Space.Class.`), and why. Reached: the projects whose pages a class that narrows walks, as
// HARNESS_SUITE_REACHED takes them; null when it walks them all.
public sealed record SuiteSelection(IReadOnlyList<SelectedPiece> Classes, string Why, string? Reached = null)
{
    public IReadOnlyList<string> Terms => Classes.Select(c => c.Class!).ToList();

    public double Seconds => Classes.Sum(c => c.Seconds);
}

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

    // The classes a suite's own run wrote, as `{ "classes": { name: { "seconds", "projects", "always", "narrows", "pages" } } }`.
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

    // A suite's classes a change can break: those it always runs, those that opened a page of a project
    // it reaches (by the project's file name without extension), and those whose own file it changed. A
    // changed file of the suite (under its folder, or one it links) that declares no test class of its
    // own (a fixture, a helper, the project) reaches every class. Holding: the reached projects of the
    // suite that hold pages and how many, by their source, for a page the map is older than; composed:
    // those the change brought into the suite's product; listed: the tests the story's analysis listed,
    // whose classes of this suite are chosen whatever the change reaches: one it named (Listed) at that
    // rank, every one of a suite it listed whole (ListedWhole) as reached. Null: nothing selected.
    public static SuiteSelection? Select(SuiteRecord record, Func<string, bool> reached, IReadOnlyList<string> changed, Func<string, string?> read, Func<string, bool>? linked = null, IReadOnlyDictionary<string, int>? holding = null, Func<string, bool>? composed = null, IReadOnlyList<StoryTest>? listed = null)
    {
        if (record.Suite is not { } suite || record.Classes.Count == 0) return null;
        holding ??= new Dictionary<string, int>();
        var folder = (Path.GetDirectoryName(suite) ?? "").Replace('\\', '/') + "/";
        var chosen = new SortedDictionary<string, PieceRank>(StringComparer.Ordinal);
        var why = new List<string>();
        var always = record.Classes.Where(c => c.Value.Always).ToList();
        foreach (var (name, _) in always) Choose(name + ".", PieceRank.Always);
        if (always.Count > 0) why.Add($"{always.Count} it always runs");
        var asked = Listed(record, listed);
        foreach (var term in asked) Choose(term, PieceRank.Listed);
        if (asked.Count > 0) why.Add($"{asked.Count} the story's analysis listed");
        if (ListedWhole(record, listed))
        {
            foreach (var name in record.Classes.Keys) Choose(name + ".", PieceRank.Reached);
            why.Add("the suite the story's analysis listed whole");
        }
        var brings = composed is not null && holding.Keys.Any(composed);
        var known = record.Classes.Where(c => c.Value.Projects.Any(reached) || c.Value.NarrowsByPage && (brings || c.Value.Pages.Any(p => reached(p.Project)))).ToList();
        foreach (var (name, _) in known) Choose(name + ".", PieceRank.Reached);
        if (known.Count > 0) why.Add($"{known.Count} opening a page of a project the change reaches");

        string? every = null;
        foreach (var file in changed.Where(f => f.Replace('\\', '/').StartsWith(folder, StringComparison.OrdinalIgnoreCase) || linked?.Invoke(f) == true))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var own = record.Classes.Where(c => c.Key.EndsWith("." + stem, StringComparison.Ordinal)).ToList();
            if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
            if (own.Count > 0 && read(file) is null) continue;
            if (own.Count > 0)
            {
                foreach (var (name, _) in own) Choose(name + ".", PieceRank.Changed);
                why.Add($"{stem} changed");
            }
            else if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && DeclaresTests(read(file), stem))
            {
                Choose("." + stem + ".", PieceRank.Changed);
                why.Add($"{stem} new");
            }
            else if (read(file) is not null || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                every ??= Path.GetFileName(file);
            }
        }
        if (every is not null)
        {
            foreach (var name in record.Classes.Keys) Choose(name + ".", PieceRank.Reached);
            why.Add($"{every} changed, which every class may use");
        }
        if (chosen.Count == 0) return null;

        // One run has one HARNESS_SUITE_REACHED: a class that narrows and has no page in it would walk
        // nothing, so then every one of them walks whole.
        var walks = chosen.Keys.Select(Entry).OfType<SuiteClass>().Where(c => c.NarrowsByPage).ToList();
        string? narrowed = null;
        if (walks.Count > 0 && walks.All(c => brings || c.Projects.Any(reached) || c.Pages.Any(p => reached(p.Project))))
        {
            narrowed = string.Join(';', walks.SelectMany(c => c.Projects.Concat(c.Pages.Select(p => p.Project))).Where(reached).Concat(holding.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal));
        }
        var average = record.Classes.Values.Average(c => c.Seconds);
        return new SuiteSelection(chosen.Select(c => new SelectedPiece(suite, Cost(Entry(c.Key)), 1, c.Value, c.Key)).ToList(), string.Join("; ", why), narrowed);

        void Choose(string term, PieceRank rank)
        {
            if (!chosen.TryGetValue(term, out var had) || rank < had) chosen[term] = rank;
        }

        SuiteClass? Entry(string term)
        {
            return record.Classes.GetValueOrDefault(term.TrimEnd('.'));
        }

        // A walk's seconds by the share of its pages reached; a reached project it never opened adds its
        // pages by its source. One whose pages the map does not name costs all it took.
        double Cost(SuiteClass? entry)
        {
            if (entry is null) return average;
            if (narrowed is null || !entry.NarrowsByPage || entry.Pages.Count == 0) return entry.Seconds;
            var opened = entry.Pages.Select(p => p.Project).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pages = entry.Pages.Count(p => reached(p.Project)) + holding.Where(h => !opened.Contains(h.Key)).Sum(h => h.Value);
            return entry.Seconds * pages / entry.Pages.Count;
        }
    }

    // What a suite the change does not affect runs: the classes the story's analysis listed, every one
    // when it listed the suite whole, and no other.
    public static SuiteSelection? Asked(SuiteRecord record, IReadOnlyList<StoryTest> listed)
    {
        return Select(record with { Classes = record.Classes.ToDictionary(c => c.Key, c => c.Value with { Always = false }) }, _ => false, [], _ => null, listed: listed);
    }

    // What a suite runs of a change to the whole solution: the classes it always runs and those the
    // story's analysis named, one the record is older than at its average; and the ones left.
    public static (IReadOnlyList<SelectedPiece> Runs, IReadOnlyList<SelectedPiece> Others) Whole(SuiteRecord record, IReadOnlyList<StoryTest>? listed = null)
    {
        var asked = Listed(record, listed);
        var pieces = record.Classes.OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new SelectedPiece(record.Suite!, c.Value.Seconds, 1, c.Value.Always ? PieceRank.Always : asked.Contains(c.Key + ".") ? PieceRank.Listed : PieceRank.Reached, c.Key + ".")).ToList();
        pieces.AddRange(asked.Where(t => !record.Classes.ContainsKey(t.TrimEnd('.'))).Select(t => new SelectedPiece(record.Suite!, record.Classes.Values.Average(c => c.Seconds), 1, PieceRank.Listed, t)));
        return (pieces.Where(p => p.Rank != PieceRank.Reached).ToList(), pieces.Where(p => p.Rank == PieceRank.Reached).ToList());
    }

    // The terms of a suite's classes a story's analysis named (StoryTest): the suite by the folder its
    // project sits in, a class by its name, the record's or one the record is older than. None of a
    // record with no class.
    public static IReadOnlyList<string> Listed(SuiteRecord record, IReadOnlyList<StoryTest>? listed)
    {
        if (listed is null || record.Suite is not { } suite || record.Classes.Count == 0) return [];
        var folder = (Path.GetDirectoryName(suite) ?? "").Replace('\\', '/');
        var terms = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var test in listed.Where(t => t.Class is not null && string.Equals(t.Project, folder, StringComparison.OrdinalIgnoreCase)))
        {
            var known = record.Classes.Keys.Where(c => c == test.Class || c.EndsWith("." + test.Class, StringComparison.Ordinal)).ToList();
            terms.UnionWith(known.Select(c => c + "."));
            if (known.Count == 0) terms.Add("." + test.Class + ".");
        }
        return [.. terms];
    }

    // Whether a story's analysis listed the suite whole: its folder, with no class named. Never of a
    // record with no class.
    public static bool ListedWhole(SuiteRecord record, IReadOnlyList<StoryTest>? listed)
    {
        if (listed is null || record.Suite is not { } suite || record.Classes.Count == 0) return false;
        var folder = (Path.GetDirectoryName(suite) ?? "").Replace('\\', '/');
        return listed.Any(t => t.Class is null && string.Equals(t.Project, folder, StringComparison.OrdinalIgnoreCase));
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
