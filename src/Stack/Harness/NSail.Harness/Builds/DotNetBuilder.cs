// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// A .NET repository's gate and suites. What a change affects is the projects owning the changed
// files plus everything that references them, transitively: the solution's own ProjectReference
// graph, read from the solution and the project files — never the disk alone, since a project on
// disk the solution does not list cannot be built through a solution filter. Anything that cannot be
// proven narrower builds the whole solution, never less.
public sealed partial class DotNetBuilder(BuildOptions options, int buildNodes) : IBuilder
{
    const string DotnetCli = "dotnet";
    const string NpmCli = "npm";
    // One test longer than this is hung or starved: the slowest whole unit-test project on a loaded
    // machine runs about twelve minutes. A gate's clock shorter than its build plus this never sees the cut.
    internal const int HangMinutes = 20;

    public Task<IReadOnlyList<string>?> Affected(string dir, string? baseSha, CancellationToken ct = default)
    {
        return Affected(dir, baseSha, uncommitted: false, ct);
    }

    // Uncommitted: the working tree against base, and the files git does not track yet, instead of
    // HEAD against base. A checkout that changed nothing then builds nothing; a gate's empty diff
    // stays unprovable.
    async Task<IReadOnlyList<string>?> Affected(string dir, string? baseSha, bool uncommitted, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(baseSha)) return null;
        if ((await Shell.Run("git", ["cat-file", "-e", $"{baseSha}^{{commit}}"], dir, ct: ct)).ExitCode != 0) return null;
        if (await Changed(dir, uncommitted ? [baseSha] : [baseSha, "HEAD"], ct) is not { } changed) return null;
        if (uncommitted)
        {
            var untracked = await Shell.Run("git", ["ls-files", "--others", "--exclude-standard"], dir, ct: ct, stdoutOnly: true);
            if (untracked.ExitCode != 0) return null;
            changed.AddRange(Files(untracked.Output).Where(f => !Written.Contains(f, StringComparer.OrdinalIgnoreCase)));
            if (changed.Count == 0) return [];
        }
        if (changed.Count == 0) return null;
        return Closure(changed, Projects(dir), p => File.Exists(Path.Combine(dir, p)), p => References(dir, p), await Added(dir, baseSha, changed, ct));
    }

    // The files a diff names; null when git cannot say.
    static async Task<List<string>?> Changed(string dir, string[] range, CancellationToken ct)
    {
        var diff = await Shell.Run("git", ["diff", "--name-only", .. range], dir, ct: ct, stdoutOnly: true);
        return diff.ExitCode == 0 ? Files(diff.Output).ToList() : null;
    }

    // The projects a change to the solution only added since base; null when it did more, or did not change it.
    async Task<IReadOnlyList<string>?> Added(string dir, string baseSha, IReadOnlyList<string> changed, CancellationToken ct)
    {
        if (!changed.Any(IsSolution)) return null;
        var before = await Shell.Run("git", ["show", $"{baseSha}:{Normalize(options.Solution)}"], dir, ct: ct, stdoutOnly: true);
        return before.ExitCode == 0 ? AddedOnly(before.Output, await File.ReadAllTextAsync(Path.Combine(dir, options.Solution), ct), Path.GetDirectoryName(options.Solution) ?? "") : null;
    }

    // The head's own work is the diff since `to`, the default branch's is from..to, and both are read
    // on the merged tree's project graph. Two changes that only share a dependent do not meet.
    public async Task<bool?> Meets(string dir, string from, string to, CancellationToken ct = default)
    {
        if (await Changed(dir, [to, "HEAD"], ct) is not { } own || await Changed(dir, [from, to], ct) is not { } mains) return null;
        if (own.Count == 0 || mains.Count == 0) return false;
        var solution = Projects(dir);
        var ownSeeds = Seeds(own, solution, p => File.Exists(Path.Combine(dir, p)), await Added(dir, to, own, ct));
        var mainSeeds = Seeds(mains, solution, p => File.Exists(Path.Combine(dir, p)), await Added(dir, from, mains, ct));
        if (ownSeeds is { Count: 0 } || mainSeeds is { Count: 0 }) return false;
        if (ownSeeds is null || mainSeeds is null) return null;
        var dependents = Dependents(solution, p => References(dir, p));
        return Reach(ownSeeds, dependents).Overlaps(mainSeeds) || Reach(mainSeeds, dependents).Overlaps(ownSeeds);
    }

    static IEnumerable<string> Files(string output)
    {
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    const string BuildFilterName = "affected.slnf";
    const string TestFilterName = "affected-tests.slnf";
    const string IntegrationFilterName = "affected-integration.slnf";

    // The filters as the checkout holds them, repository-relative: written, never a change.
    IReadOnlyList<string> Written => [.. new[] { BuildFilterName, TestFilterName, IntegrationFilterName }.Select(n => Normalize(Path.Combine(Path.GetDirectoryName(options.Solution) ?? "", n)))];

    bool IsSolution(string file)
    {
        return string.Equals(Normalize(file), Normalize(options.Solution), StringComparison.OrdinalIgnoreCase);
    }

    // The pure walk over a change: Everything builds all (null); Unbuilt seeds nothing; under an Owners folder seeds its
    // project (null when the solution does not list it); outside Roots seeds nothing when it is Markdown, else is unprovable (null); a file
    // with no owning project is prose when it is Markdown, else unprovable (null); an owner the
    // solution does not list is unprovable too. The solution itself, when its change only adds projects
    // (`added`), seeds those projects: a new kit builds itself and what references it, not the whole solution.
    internal IReadOnlyList<string>? Closure(IReadOnlyList<string> changed, IReadOnlyList<string> solution, Func<string, bool> exists, Func<string, IEnumerable<string>> references, IReadOnlyList<string>? added = null)
    {
        if (Seeds(changed, solution, exists, added) is not { } seeds) return null;
        if (seeds.Count == 0) return [];
        return Reach(seeds, Dependents(solution, references)).Order(StringComparer.Ordinal).ToList();
    }

    // The projects a change touches itself, before what builds on them; null when it cannot be
    // proven narrower than everything.
    HashSet<string>? Seeds(IReadOnlyList<string> changed, IReadOnlyList<string> solution, Func<string, bool> exists, IReadOnlyList<string>? added)
    {
        var inSolution = solution.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seeds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in changed.Select(f => f.Replace('\\', '/')))
        {
            if (added is not null && IsSolution(file))
            {
                if (!added.All(inSolution.Contains)) return null;
                seeds.UnionWith(added);
                continue;
            }
            var name = Path.GetFileName(file);
            if (options.Everything.Any(e => Whole(file, name, e))) return null;
            if (options.Unbuilt.Any(u => InPath(file, u))) continue;
            if (OwnerFolder(file) is { } owned)
            {
                var project = Normalize(owned);
                if (!inSolution.Contains(project)) return null;
                seeds.Add(project);
                continue;
            }
            var documentation = file.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
            if (options.Roots.Count > 0 && !options.Roots.Any(r => file.StartsWith(r.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)))
            {
                if (documentation) continue;
                return null;
            }
            var owner = OwnerOf(file, exists);
            if (owner is null)
            {
                if (documentation) continue;
                return null;
            }
            if (!inSolution.Contains(owner)) return null;
            seeds.Add(owner);
        }
        return seeds;
    }

    // Each project's direct dependents in the solution.
    static Dictionary<string, List<string>> Dependents(IReadOnlyList<string> solution, Func<string, IEnumerable<string>> references)
    {
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in solution)
        {
            foreach (var reference in references(project))
            {
                if (!dependents.TryGetValue(reference, out var list)) dependents[reference] = list = [];
                list.Add(project);
            }
        }
        return dependents;
    }

    // The seeds and everything that builds on them.
    static HashSet<string> Reach(IEnumerable<string> seeds, Dictionary<string, List<string>> dependents)
    {
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(seeds);
        while (queue.TryDequeue(out var p))
        {
            if (!affected.Add(p)) continue;
            foreach (var d in dependents.GetValueOrDefault(p) ?? []) queue.Enqueue(d);
        }
        return affected;
    }

    // An Everything entry holds the file: a name or a pattern with no folder by the file's name, anywhere;
    // else as Unbuilt's do, a folder by what is below it and a glob by the whole path; or the very path.
    static bool Whole(string file, string name, string entry)
    {
        return !entry.Contains('/') && FileSystemName.MatchesSimpleExpression(entry, name)
            || file.Equals(entry, StringComparison.OrdinalIgnoreCase)
            || InPath(file, entry);
    }

    // The project of the longest Owners folder holding the file.
    string? OwnerFolder(string file)
    {
        return options.Owners.Where(o => InPath(file, o.Key.Replace('\\', '/').TrimEnd('/')))
            .OrderByDescending(o => o.Key.Length).Select(o => o.Value).FirstOrDefault();
    }

    // A folder holds the file below it; a pattern with a wildcard matches the whole path.
    static bool InPath(string file, string path)
    {
        path = path.Replace('\\', '/');
        return path.Contains('*')
            ? FileSystemName.MatchesSimpleExpression(path, file, ignoreCase: true)
            : file.StartsWith(path.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
    }

    // The project file in the nearest folder above the changed file.
    static string? OwnerOf(string file, Func<string, bool> exists)
    {
        for (var d = Path.GetDirectoryName(file)?.Replace('\\', '/'); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)?.Replace('\\', '/'))
        {
            var candidate = $"{d}/{Path.GetFileName(d)}.csproj";
            if (exists(candidate)) return candidate;
        }
        return null;
    }

    // The solution's projects, repository-relative with forward slashes.
    internal IReadOnlyList<string> Projects(string dir)
    {
        return ProjectsIn(File.ReadAllText(Path.Combine(dir, options.Solution)), Path.GetDirectoryName(options.Solution) ?? "");
    }

    internal static IReadOnlyList<string> ProjectsIn(string solution, string folder)
    {
        var paths = solution.TrimStart().StartsWith('<')
            ? XDocument.Parse(solution).Descendants("Project").Select(p => (string?)p.Attribute("Path")).OfType<string>()
            : SlnProject().Matches(solution).Select(m => m.Groups[1].Value);
        return paths.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(p => Normalize(Path.Combine(folder, p.Replace('\\', '/'))))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
    }

    // The projects a solution's change only adds, repository-relative; null when it changes anything
    // else (a project removed or moved, a configuration of one already there, the solution's own
    // settings). In a .sln an added project is its Project block and every line naming its GUID (its
    // configurations, its nesting); a solution folder added with it counts the same. The header's
    // Visual Studio version lines are the editor's, not the build's. In a .slnx it is its Project
    // element, and a Folder added with nothing else in it.
    internal static IReadOnlyList<string>? AddedOnly(string before, string after, string folder)
    {
        before = before.TrimStart('﻿');
        after = after.TrimStart('﻿');
        if (before.TrimStart().StartsWith('<') != after.TrimStart().StartsWith('<')) return null;
        var added = before.TrimStart().StartsWith('<') ? AddedToSlnx(before, after) : AddedToSln(before, after);
        if (added is null) return null;
        return added.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(p => Normalize(Path.Combine(folder, p.Replace('\\', '/'))))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
    }

    static List<string>? AddedToSln(string before, string after)
    {
        var old = SlnEntry().Matches(before).Select(m => m.Groups[2].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = SlnEntry().Matches(after).Where(m => !old.Contains(m.Groups[2].Value)).ToList();
        if (fresh.Count == 0) return null;
        var guids = fresh.Select(m => m.Groups[2].Value).ToList();
        var kept = new List<string>();
        var inFresh = false;
        foreach (var line in Lines(after))
        {
            if (inFresh)
            {
                if (line.Trim() == "EndProject") inFresh = false;
                continue;
            }
            if (SlnEntry().Match(line) is { Success: true } m && guids.Contains(m.Groups[2].Value, StringComparer.OrdinalIgnoreCase))
            {
                inFresh = line.Trim() != "EndProject";
                continue;
            }
            if (guids.Any(g => line.Contains(g, StringComparison.OrdinalIgnoreCase))) continue;
            kept.Add(line);
        }
        return kept.SequenceEqual(Lines(before)) ? fresh.Select(m => m.Groups[1].Value).ToList() : null;
    }

    // A solution's lines as the build reads them: no blank line, no editor version.
    static IEnumerable<string> Lines(string text)
    {
        return text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0 && !EditorVersion().IsMatch(l));
    }

    static List<string>? AddedToSlnx(string before, string after)
    {
        var old = XDocument.Parse(before);
        var now = XDocument.Parse(after);
        var paths = old.Descendants("Project").Select(p => (string?)p.Attribute("Path")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = old.Descendants("Folder").Select(f => (string?)f.Attribute("Name")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = now.Descendants("Project").Where(p => (string?)p.Attribute("Path") is { } path && !paths.Contains(path)).ToList();
        if (fresh.Count == 0) return null;
        var added = fresh.Select(p => (string)p.Attribute("Path")!).ToList();
        fresh.ForEach(p => p.Remove());
        while (now.Descendants("Folder").FirstOrDefault(f => !f.HasElements && (string?)f.Attribute("Name") is { } name && !folders.Contains(name)) is { } empty)
        {
            empty.Remove();
        }
        return XNode.DeepEquals(old.Root, now.Root) ? added : null;
    }

    // A project's ProjectReferences, repository-relative.
    static IEnumerable<string> References(string dir, string project)
    {
        var full = Path.Combine(dir, project);
        if (!File.Exists(full)) return [];
        var folder = Path.GetDirectoryName(project) ?? "";
        return XDocument.Load(full).Descendants().Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => (string?)e.Attribute("Include")).OfType<string>()
            .Select(r => Normalize(Path.Combine(folder, r.Replace('\\', '/'))))
            .ToList();
    }

    // `a/b/../c` as `a/c`, forward slashes, no leading `./`.
    internal static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    public async Task<ShellResult> Gate(string dir, string? baseSha, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null, GateSuites? suites = null, Func<IReadOnlyList<SelectedPiece>, Task<bool>>? owed = null)
    {
        var run = new Run(dir, env, DateTimeOffset.UtcNow + timeout, log, ct, runAs);
        var affected = await Affected(dir, baseSha, ct);
        // A pin's suites run whatever the change reaches, so what they open is built.
        if (affected is { Count: 0 } && suites is { Whole: true }) affected = null;
        if (affected is { Count: 0 })
        {
            if (suites is not null) suites.Selected.Made = true;
            return run.Say("Nothing a project builds changed: green by construction.");
        }

        if (await NpmInstall(run) is { } npm) return npm;
        if (await run.Dotnet(["restore", options.Solution, .. options.RestoreArgs]) is { ExitCode: not 0 } restore) return restore;
        var solution = Projects(dir);
        var projects = affected ?? solution;
        run.Say($"Affected: {projects.Count} of {solution.Count} projects{(affected is null ? " (the whole solution)" : "")}:\n{string.Join('\n', projects)}");

        var build = Filter(dir, BuildFilterName, projects);
        if (await run.Dotnet(["build", build, "--configuration", options.Configuration, "--no-restore", Nodes]) is { ExitCode: not 0 } built) return built;
        // The scripts judge files the whole build writes (a generated client): after a partial build they would judge a stale or missing one.
        if (affected is null && await NpmScripts(run) is { } scripts) return scripts;

        var affectedTests = projects.Where(IsTest).ToList();
        var integration = IntegrationOf(affectedTests, p => Named(dir, p));
        var tests = affectedTests.Except(integration, StringComparer.OrdinalIgnoreCase).ToList();
        // Main's gate is handed no suites: what the cut found red is the cut's, and the cut is main's net.
        var runsIntegration = options.GateIntegration && suites is not null && integration.Count > 0;
        if (integration.Count > 0 && !runsIntegration) run.Say($"Built and not run here, {integration.Count} integration test project(s) (they reference {string.Join(", ", options.Integration)}): the integration suite runs them.");
        var result = run.Say(tests.Count == 0 ? "No unit test project is affected by this change." : $"Unit tests: {tests.Count} project(s).");
        if (tests.Count > 0)
        {
            result = await run.Dotnet(UnitTestArgs(Filter(dir, TestFilterName, tests)));
            if (result.ExitCode != 0) return result;
        }
        if (suites is null) return result;
        suites.Selected.Made = true;

        var changed = affected is null ? [] : await Changed(dir, [baseSha!, "HEAD"], ct) ?? [];
        var seeds = affected is null || options.Parts.Count == 0 ? null : Seeds(changed, solution, p => File.Exists(Path.Combine(dir, p)), await Added(dir, baseSha!, changed, ct));
        var reaches = Reaching(projects, seeds);
        var selected = suites.Selected;
        var budget = options.GateMinutes * 60d;
        var planned = new List<SelectedPiece>();
        var browser = new Dictionary<SelectedPiece, (GateSuite Suite, SuiteSelection Selection)>();

        if (runsIntegration)
        {
            var gated = integration.Where(reaches).ToList();
            if (gated.Count < integration.Count) run.Say($"Integration: {integration.Count - gated.Count} affected project(s) of parts this change does not touch: the integration suite runs them.");
            if (affected is null)
            {
                selected.Left.AddRange(gated.Select(p => (new SelectedPiece(p, 0), LeftWhy.Whole)));
                if (gated.Count > 0) run.Say($"Integration: {gated.Count} project(s) built and not run here, the whole solution is affected: the integration suite runs them.");
            }
            else if (suites.IntegrationUnable is { } unable)
            {
                foreach (var p in gated) selected.LeftByMachine(new SelectedPiece(p, 0), unable);
                if (gated.Count > 0) run.Say($"Integration: {gated.Count} project(s) built and not run here, this machine cannot run them ({unable}): the integration suite runs them.");
            }
            else if (budget <= 0)
            {
                planned.AddRange(gated.Select(p => new SelectedPiece(p, 0)));
            }
            else if (SelectedRun.Integration(gated, suites.Integration) is { } timed)
            {
                planned.AddRange(timed);
            }
            else
            {
                selected.Left.AddRange(gated.Select(p => (new SelectedPiece(p, 0), LeftWhy.NoRecord)));
                if (gated.Count > 0) run.Say($"Integration: {gated.Count} project(s) built and not run here, no record of their last run: the integration suite runs them.");
            }
        }

        if (budget > 0 && !suites.Whole)
        {
            var named = solution.ToLookup(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase);
            foreach (var suite in suites.Browser)
            {
                var record = suite.Record;
                var suitePath = Normalize(record.Suite!);
                if (!projects.Contains(suitePath, StringComparer.OrdinalIgnoreCase)) continue;
                if (affected is null)
                {
                    selected.Left.Add((new SelectedPiece(suitePath, record.Classes.Values.Sum(c => c.Seconds), record.Classes.Count), LeftWhy.Whole));
                    run.Say($"{record.Suite}: not run here, the whole solution is affected: the cut runs it.");
                    continue;
                }
                var selection = SuiteRecords.Select(record, name => named[name].Any(reaches), changed, file => File.Exists(Path.Combine(dir, file)) ? File.ReadAllText(Path.Combine(dir, file)) : null);
                if (selection is null)
                {
                    run.Say($"{record.Suite}: no class opens a page this change reaches.");
                    continue;
                }
                var piece = new SelectedPiece(suitePath, selection.Seconds, selection.Terms.Count);
                run.Say($"{record.Suite}: {selection.Terms.Count} class(es), {selection.Why}.");
                if (suite.Unable is { } unable)
                {
                    selected.LeftByMachine(piece, unable);
                    run.Say($"{record.Suite}: this machine cannot run it ({unable}): the cut runs it.");
                    continue;
                }
                browser[piece] = (suite, selection);
                planned.Add(piece);
            }
            foreach (var suitePath in suites.Unrecorded.Select(Normalize).Where(s => projects.Contains(s, StringComparer.OrdinalIgnoreCase)))
            {
                selected.Left.Add((new SelectedPiece(suitePath, 0), affected is null ? LeftWhy.Whole : LeftWhy.NoRecord));
                run.Say(affected is null ? $"{suitePath}: not run here, the whole solution is affected: the cut runs it." : $"{suitePath}: no record of its last cut to select by: the cut runs it.");
            }
        }

        // A browser suite is checked to launch once it fits the budget, and one that does not leaves its minutes to the next.
        var launched = new HashSet<SelectedPiece>();
        IReadOnlyList<SelectedPiece> fit, past;
        while (true)
        {
            (fit, past) = SelectedRun.Within(planned, budget);
            var dropped = false;
            foreach (var piece in fit.Where(p => browser.ContainsKey(p) && launched.Add(p)).ToList())
            {
                var suite = browser[piece].Suite.Record.Suite;
                switch (await Launches(run, piece.Name, browser[piece].Suite.Env))
                {
                    case null:
                        continue;
                    case { Why: LeftWhy.Clock }:
                        selected.Left.Add((piece, LeftWhy.Clock));
                        run.Say($"{suite}: past what is left on the gate's clock: the cut runs it.");
                        break;
                    case { Unable: var unable }:
                        selected.LeftByMachine(piece, unable);
                        run.Say($"{suite}: this machine cannot run it ({unable}): the cut runs it.");
                        break;
                }
                planned.Remove(piece);
                browser.Remove(piece);
                dropped = true;
            }
            if (!dropped) break;
        }
        selected.Left.AddRange(past.Select(p => (p, LeftWhy.Budget)));
        if (past.Count > 0) run.Say($"Past the PR's {options.GateMinutes} min: {string.Join(", ", past.Select(p => p.Name))}: the cut runs them.");
        // The build and unit tests are the gate's verdict; the selected run is said apart, beside the review.
        if (fit.Count > 0 && !suites.Whole && owed is not null && !await owed(fit)) return result;
        ShellResult? red = null;

        var postgres = fit.Where(p => !browser.ContainsKey(p)).ToList();
        if (postgres.Count > 0 && postgres.Sum(p => p.Seconds) > run.Left.TotalSeconds)
        {
            selected.Left.AddRange(postgres.Select(p => (p, LeftWhy.Clock)));
            run.Say($"Integration: {postgres.Count} project(s) past what is left on the gate's clock: the integration suite runs them.");
        }
        else if (postgres.Count > 0)
        {
            run.Say($"Integration: {postgres.Count} project(s){(suites.Integration is { Red.Count: > 0 } r ? $", leaving out the {r.Red.Count} test(s) red at the integration suite's {r.Sha[..Math.Min(8, r.Sha.Length)]}" : "")}.");
            var only = SuiteRecords.Filter([], suites.Integration?.Red ?? [], options.TestFilter);
            string[] narrowed = only.Length > 0 ? ["--filter", only] : [];
            var at = run.Mark;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ran = await run.Dotnet(["test", Filter(dir, IntegrationFilterName, postgres.Select(p => p.Name).ToList()), "--configuration", options.Configuration, "--no-build", "--verbosity", "minimal", .. narrowed]);
            var took = SuiteRecords.Durations(run.Since(at));
            selected.Ran.AddRange(postgres.Select(p => (p, took.TryGetValue(Path.GetFileNameWithoutExtension(p.Name), out var s) ? TimeSpan.FromSeconds(s) : clock.Elapsed / postgres.Count)));
            if (NoneMatched(ran, run.Since(at))) result = run.Say("Integration: no test left to run once the cut's reds are out.");
            else if (ran.ExitCode != 0) red ??= ran;
            else result = ran;
        }

        foreach (var piece in fit.Where(browser.ContainsKey))
        {
            var ((record, suiteEnv, _), selection) = browser[piece];
            if (piece.Seconds > run.Left.TotalSeconds)
            {
                selected.Left.Add((piece, LeftWhy.Clock));
                run.Say($"{record.Suite}: past what is left on the gate's clock: the cut runs it.");
                continue;
            }
            if (record.Red.Count > 0) run.Say($"{record.Suite}: leaving out the {record.Red.Count} test(s) red at the cut's {record.Sha[..Math.Min(8, record.Sha.Length)]}.");
            var from = run.Mark;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ran = await run.Dotnet(["test", record.Suite!, "--configuration", options.Configuration, "--no-build", "--verbosity", "minimal", "--filter", SuiteRecords.Filter(selection.Terms, record.Red)], suiteEnv);
            selected.Ran.Add((piece, clock.Elapsed));
            // The map is older than the tree: a class it names may be gone, or hold only the cut's reds.
            if (NoneMatched(ran, run.Since(from))) result = run.Say($"{record.Suite}: no test of those classes left to run (gone, or only the cut's reds).");
            else if (ran.ExitCode != 0) red ??= ran;
            else result = ran;
        }
        if (red is not null) return red with { Output = run.Output };

        if (suites.Whole) return await EverySuite(run, dir, projects, suites.Browser, suites.Every);
        return result;
    }

    // Why a browser suite built here cannot run here: Playwright's Chromium does not launch through the
    // library the suite built (the newest under its bin, with the suite's runtime files beside it), after its
    // installer brought the revision it wants, as the suite's tests would launch it (the gate's account and
    // environment) — LeftWhy.Machine and its words; or the gate's clock ran out on the check, LeftWhy.Clock.
    // Null when it launches, or the suite carries no Playwright.
    async Task<(LeftWhy Why, string Unable)?> Launches(Run run, string suite, IDictionary<string, string> env)
    {
        var bin = Path.Combine(run.Dir, Path.GetDirectoryName(suite) ?? "", "bin", options.Configuration);
        var playwright = Directory.Exists(bin)
            ? Directory.EnumerateFiles(bin, "Microsoft.Playwright.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (playwright is null) return null;
        var at = Path.GetDirectoryName(playwright)!;
        if (Lanes.BrowserCheck.SuiteAt(at) is not { } name) return (LeftWhy.Machine, Fill($"no runtime files of the suite beside {playwright}"));
        var browser = new Dictionary<string, string>(env) { ["PLAYWRIGHT_DRIVER_SEARCH_PATH"] = at };
        string[] exec = ["exec", "--runtimeconfig", Path.Combine(at, $"{name}.runtimeconfig.json"), "--depsfile", Path.Combine(at, $"{name}.deps.json"), playwright];
        if (await Failed([.. exec, "install", "chromium"]) is { } install) return install;
        // Playwright picks the image type from the extension: the capture is thrown away, the launch is the check.
        var capture = Path.Combine(Path.GetTempPath(), $"gate-browser-{Guid.NewGuid():N}.png");
        try
        {
            return await Failed([.. exec, "screenshot", "--browser", "chromium", "about:blank", capture]);
        }
        finally
        {
            try
            {
                File.Delete(capture);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        async Task<(LeftWhy, string)?> Failed(string[] args)
        {
            var from = run.Mark;
            var r = await run.Dotnet(args, browser);
            if (r.TimedOut) return (LeftWhy.Clock, "");
            return Lanes.BrowserCheck.ErrorOf(r with { Output = run.Since(from) }) is { } error ? (LeftWhy.Machine, Fill(error)) : null;
        }

        static string Fill(string error)
        {
            return $"the browser does not launch here: {error}";
        }
    }

    // Whether a project is one the change touches, for the suites past the unit tests. With Parts, a
    // project of a part is touched when the change's own projects sit in that part, and a project of no
    // part (an app's tests, which compose what they reference) when the change affects it; without
    // Parts, or with a change no narrower than everything, every project the change affects.
    internal Func<string, bool> Reaching(IReadOnlyList<string> affected, IReadOnlySet<string>? seeds)
    {
        var touched = seeds?.Select(PartOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return project =>
        {
            if (seeds is null || touched is null || PartOf(project) is not { } part) return affected.Contains(project, StringComparer.OrdinalIgnoreCase);
            return seeds.Contains(project) || touched.Contains(part);
        };
    }

    // A pin's gate (GateSuites.Whole): every browser suite whole, as its cut runs it and in its worker's
    // environment, the cut's last reds left out; each suite runs whatever the one before it said, and
    // the log ends naming each suite and its result. Red when any suite is. A record naming a project
    // the tree no longer has is older than the tree: its suite is gone, not red.
    async Task<ShellResult> EverySuite(Run run, string dir, IReadOnlyList<string> built, IReadOnlyList<GateSuite> browser, EveryRun every)
    {
        if (browser.Count == 0) return run.Say("Browser suites: none has a cut's record on this machine to run as the cut does.");
        every.Reached = true;
        var said = new List<string>();
        ShellResult? red = null;
        foreach (var (record, suiteEnv, _) in browser)
        {
            var suite = record.Suite!;
            var path = Normalize(suite);
            var name = Path.GetFileNameWithoutExtension(path);
            if (!File.Exists(Path.Combine(dir, path)))
            {
                said.Add($"{suite}: not in the tree, its cut's record is older than it");
                continue;
            }
            if (!built.Contains(path, StringComparer.OrdinalIgnoreCase)
                && await run.Dotnet(["build", suite, "--configuration", options.Configuration, "--no-restore", Nodes]) is { ExitCode: not 0 } unbuilt)
            {
                said.Add(unbuilt.TimedOut ? $"{suite}: red, out of the gate's time" : $"{suite}: red, it does not build");
                every.Short.Add(unbuilt.TimedOut ? $"{name}: out of the gate's time" : $"{name}: it does not build");
                red ??= unbuilt;
                continue;
            }
            run.Say($"{suite}: every class, as the cut runs it{(record.Red.Count > 0 ? $", leaving out the {record.Red.Count} test(s) red at the cut's {record.Sha[..Math.Min(8, record.Sha.Length)]}" : "")}.");
            var from = run.Mark;
            var only = SuiteRecords.Filter([], record.Red);
            string[] narrowed = only.Length > 0 ? ["--filter", only] : [];
            var ran = await run.Dotnet(["test", suite, "--configuration", options.Configuration, "--no-build", "--verbosity", "minimal", .. narrowed], suiteEnv);
            every.Ran.Add(name);
            var failed = run.Since(from).Split('\n').Count(l => l.TrimStart().StartsWith("Failed ", StringComparison.Ordinal));
            if (ran.ExitCode == 0 || NoneMatched(ran, run.Since(from)))
            {
                said.Add($"{suite}: green");
                continue;
            }
            said.Add(ran.TimedOut ? $"{suite}: red, out of the gate's time" : $"{suite}: red, {failed} test(s) failed");
            if (ran.TimedOut) every.Short.Add($"{name}: out of the gate's time");
            else if (failed == 0) every.Short.Add($"{name}: it ended with no failed test");
            else if (!Ended(run.Since(from))) every.Short.Add($"{name}: it broke before its end");
            red ??= ran;
        }
        var last = run.Say($"Browser suites:\n{string.Join('\n', said)}");
        return red is null ? last : last with { ExitCode = red.ExitCode == 0 ? 1 : red.ExitCode, TimedOut = red.TimedOut };
    }

    // A red suite that ran every test writes its summary; one whose host died says it was aborted.
    internal static bool Ended(string output)
    {
        return output.Split('\n').Any(l => l.TrimStart().StartsWith("Failed!  - ", StringComparison.Ordinal))
            && !Aborted.Any(a => output.Contains(a, StringComparison.OrdinalIgnoreCase));
    }

    static readonly string[] Aborted = ["test run was aborted", "Test Run Aborted", "Test host process crashed"];

    // One dotnet test over several projects runs each apart: a project its filter matched nothing in
    // passes only when no other failed, and a run cut by the clock never does.
    internal static bool NoneMatched(ShellResult result, string output)
    {
        return !result.TimedOut
            && output.Contains("No test matches the given testcase filter", StringComparison.Ordinal)
            && !output.Split('\n').Any(NSail.Harness.Jobs.GateJob.IsFailureLine);
    }

    // The part a project sits in (BuildOptions.Parts): the name of the folder a pattern matches above
    // it, segment for segment; none when no pattern does.
    internal string? PartOf(string project)
    {
        var folders = Normalize(project).Split('/');
        foreach (var pattern in options.Parts)
        {
            var depth = Normalize(pattern).Split('/').Length;
            if (depth < folders.Length && FileSystemName.MatchesSimpleExpression(Normalize(pattern), string.Join('/', folders[..depth]))) return folders[depth - 1];
        }
        return null;
    }

    public async Task<Api.AffectedWork> Work(string dir, string baseSha, CancellationToken ct = default)
    {
        var all = Projects(dir);
        var affected = await Affected(dir, baseSha, uncommitted: true, ct);
        if (affected is { Count: 0 }) return new Api.AffectedWork { Of = all.Count };
        await Hide(dir);
        var projects = affected ?? all;
        var affectedTests = projects.Where(IsTest).ToList();
        var integration = IntegrationOf(affectedTests, p => Named(dir, p));
        var tests = affectedTests.Except(integration, StringComparer.OrdinalIgnoreCase).ToList();
        return new Api.AffectedWork
        {
            Build = affected is null ? Normalize(options.Solution) : Filter(dir, BuildFilterName, projects),
            Test = tests.Count == 0 ? null : Filter(dir, TestFilterName, tests),
            IntegrationTest = integration.Count == 0 ? null : Filter(dir, IntegrationFilterName, integration),
            Projects = projects.Count,
            Of = all.Count,
            Integration = integration.Count,
        };
    }

    // The filters never ride a commit: the clone's own exclude list hides them, as it hides a voyage's dossier.
    async Task Hide(string dir)
    {
        var common = (await Shell.GitOut(dir, "rev-parse", "--git-common-dir")).Trim();
        var exclude = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(dir, common), "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var have = File.Exists(exclude) ? File.ReadAllLines(exclude) : [];
        var lines = Written.Select(w => "/" + w).Where(l => !have.Contains(l)).ToList();
        if (lines.Count > 0) await File.AppendAllLinesAsync(exclude, lines);
    }

    public async Task<ShellResult> Integration(string dir, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
    {
        var run = new Run(dir, env, DateTimeOffset.UtcNow + timeout, log, ct, runAs);
        var tests = IntegrationOf(Projects(dir).Where(IsTest).ToList(), p => Named(dir, p));
        if (tests.Count == 0) return run.Fail(options.Integration.Count == 0 ? "The repository's Build names no Integration reference: there is no integration suite." : $"No test project references {string.Join(", ", options.Integration)}.");
        run.Say($"Integration: {tests.Count} test projects:\n{string.Join('\n', tests)}");

        if (await run.Dotnet(["restore", options.Solution, .. options.RestoreArgs]) is { ExitCode: not 0 } restore) return restore;
        var suite = Filter(dir, "integration-tests.slnf", tests);
        if (await run.Dotnet(["build", suite, "--configuration", options.Configuration, "--no-restore", Nodes]) is { ExitCode: not 0 } built) return built;

        var narrowed = (options.TestFilter, filter) switch
        {
            (null, null) => null,
            ({ } own, null) => own,
            (null, { } asked) => asked,
            ({ } own, { } asked) => $"({own})&({asked})",
        };
        string[] only = narrowed is null ? [] : ["--filter", narrowed];
        return await run.Dotnet(["test", suite, "--configuration", options.Configuration, "--no-build", "--verbosity", "minimal", .. only]);
    }

    bool IsTest(string project)
    {
        return FileSystemName.MatchesSimpleExpression(options.Tests, Path.GetFileName(project));
    }

    // The integration ones among these test projects: those that reference, themselves or through a
    // project they reference, a package or a project BuildOptions.Integration names.
    internal IReadOnlyList<string> IntegrationOf(IReadOnlyList<string> tests, Func<string, (IReadOnlyList<string> Names, IReadOnlyList<string> Projects)> named)
    {
        if (options.Integration.Count == 0) return [];
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return tests.Where(Is).ToList();

        bool Is(string project)
        {
            if (known.TryGetValue(project, out var answer)) return answer;
            // A cycle of references answers no: MSBuild refuses it long before.
            known[project] = false;
            var (names, projects) = named(project);
            return known[project] = names.Any(n => options.Integration.Contains(n, StringComparer.OrdinalIgnoreCase)) || projects.Any(Is);
        }
    }

    // What a project references: the names (each package's id, each project's file name without its
    // extension) and the projects themselves, repository-relative.
    static (IReadOnlyList<string> Names, IReadOnlyList<string> Projects) Named(string dir, string project)
    {
        var full = Path.Combine(dir, project);
        if (!File.Exists(full)) return ([], []);
        var packages = XDocument.Load(full).Descendants().Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => (string?)e.Attribute("Include")).OfType<string>().ToList();
        var projects = References(dir, project).ToList();
        return ([.. packages, .. projects.Select(p => Path.GetFileNameWithoutExtension(p))], projects);
    }

    public async Task<ShellResult> Suite(string dir, string project, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
    {
        var run = new Run(dir, env, DateTimeOffset.UtcNow + timeout, log, ct, runAs);
        if (!File.Exists(Path.Combine(dir, project))) return run.Fail($"No suite at {project}.");
        // A build over another sha's outputs once served a mix of assemblies: the suite starts clean.
        var folder = Path.Combine(dir, Path.GetDirectoryName(project) ?? "");
        foreach (var output in new[] { "bin", "obj" }.Select(o => Path.Combine(folder, o)))
        {
            await Shell.Remove(output, runAs, ct);
        }

        if (await NpmInstall(run) is { } npm) return npm;
        if (await run.Dotnet(["restore", project, .. options.RestoreArgs]) is { ExitCode: not 0 } restore) return restore;
        if (await run.Dotnet(["build", project, "--configuration", options.Configuration, "--no-restore", Nodes]) is { ExitCode: not 0 } built) return built;
        if (await NpmScripts(run) is { } scripts) return scripts;

        // A Playwright suite brings its browser: the library's own installer, run from its bin.
        var bin = Path.Combine(folder, "bin", options.Configuration);
        var playwright = Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "Microsoft.Playwright.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (playwright is not null)
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var at = Path.GetDirectoryName(playwright)!;
            var browser = new Dictionary<string, string>(env) { ["PLAYWRIGHT_DRIVER_SEARCH_PATH"] = at };
            if (await run.Dotnet(["exec", "--runtimeconfig", Path.Combine(at, $"{name}.runtimeconfig.json"), "--depsfile", Path.Combine(at, $"{name}.deps.json"), playwright, "install", "chromium"], browser) is { ExitCode: not 0 } installed) return installed;
        }

        string[] narrowed = filter is null ? [] : ["--filter", filter];
        // Normal names each test as it passes: a suite cut by its timeout says where it stood.
        return await run.Dotnet(["test", project, "--configuration", options.Configuration, "--no-build", "--verbosity", "normal", .. narrowed]);
    }

    public async Task<ShellResult> Publish(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
    {
        var run = new Run(dir, env, DateTimeOffset.UtcNow + timeout, log, ct, runAs);
        if (!File.Exists(Path.Combine(dir, project))) return run.Fail($"No project at {project}.");
        if (await run.Dotnet(["restore", project, .. options.RestoreArgs]) is { ExitCode: not 0 } restore) return restore;
        return await run.Dotnet(PublishArgs(project, version, output));
    }

    public async Task<ShellResult> Pack(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
    {
        var run = new Run(dir, env, DateTimeOffset.UtcNow + timeout, log, ct, runAs);
        if (!File.Exists(Path.Combine(dir, project))) return run.Fail($"No project at {project}.");
        return await run.Dotnet(PackArgs(project, version, output));
    }

    // Packed from the build the suite ran, never built again: what ships is what was tested.
    internal string[] PackArgs(string project, string version, string output)
    {
        return ["pack", project, "--configuration", options.Configuration, "--no-build", "--output", output, $"-p:Version={version}", $"-p:InformationalVersion={version}"];
    }

    // The workspace's packages as its lock file names them; null when there is no npm to run.
    async Task<ShellResult?> NpmInstall(Run run)
    {
        if (options.Npm.Count == 0) return null;
        return await run.Npm(["ci"]) is { ExitCode: not 0 } failed ? failed : null;
    }

    // The root scripts, in order; the first that fails ends the run.
    async Task<ShellResult?> NpmScripts(Run run)
    {
        foreach (var script in options.Npm)
        {
            if (await run.Npm(["run", script]) is { ExitCode: not 0 } failed) return failed;
        }
        return null;
    }

    // Minimal still writes every failed test and each assembly's count; a line per passed test is
    // megabytes nobody reads. A test that runs past HangMinutes is cut and named (blame), so a hung or
    // starved test is a red that says which, not the gate's whole clock spent in silence.
    internal string[] UnitTestArgs(string testFilter)
    {
        string[] filter = options.TestFilter is { } f ? ["--filter", f] : [];
        return ["test", testFilter, "--configuration", options.Configuration, "--no-build", "--verbosity", "minimal", "--blame-hang-timeout", $"{HangMinutes}m", "--blame-hang-dump-type", "none", .. filter];
    }

    // The version is given as a property, which outranks whatever the project or its environment says.
    internal string[] PublishArgs(string project, string version, string output)
    {
        return ["publish", project, "--configuration", options.Configuration, "--output", output, "--no-restore", $"-p:Version={version}", $"-p:InformationalVersion={version}", Nodes];
    }

    string Nodes => $"-maxcpucount:{buildNodes.ToString(CultureInfo.InvariantCulture)}";

    // A solution filter over these projects, beside the solution: MSBuild resolves each one's own
    // references, and `dotnet test` takes exactly one project or solution.
    string Filter(string dir, string name, IReadOnlyList<string> projects)
    {
        var json = new StringBuilder("{\n  \"solution\": {\n    \"path\": \"").Append(Path.GetFileName(options.Solution)).Append("\",\n    \"projects\": [\n");
        json.Append(string.Join(",\n", projects.Select(p => $"      \"{Relative(p)}\""))).Append("\n    ]\n  }\n}\n");
        var at = Path.Combine(dir, Path.GetDirectoryName(options.Solution) ?? "", name);
        File.WriteAllText(at, json.ToString());
        return Path.Combine(Path.GetDirectoryName(options.Solution) ?? "", name).Replace('\\', '/');
    }

    // A project as the solution names it: relative to the solution's folder.
    string Relative(string project)
    {
        var folder = Path.GetDirectoryName(options.Solution)?.Replace('\\', '/') ?? "";
        return folder.Length > 0 && project.StartsWith(folder + "/", StringComparison.Ordinal) ? project[(folder.Length + 1)..] : project;
    }

    // The steps of one gate or suite, written to one log and answered as one result: each step's
    // output joins the whole, the first that fails ends it, and the time left is the run's.
    sealed class Run(string dir, IDictionary<string, string> env, DateTimeOffset until, TextWriter log, CancellationToken ct, string? runAs)
    {
        readonly StringBuilder _output = new();

        public string Dir => dir;

        // Where the output stands, and what came after a mark: one step's own output.
        public int Mark => _output.Length;

        public TimeSpan Left => until - DateTimeOffset.UtcNow;

        public string Output => _output.ToString();

        public string Since(int mark)
        {
            return _output.ToString(mark, _output.Length - mark);
        }

        public async Task<ShellResult> Dotnet(string[] args, IDictionary<string, string>? with = null)
        {
            var left = until - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero) return new ShellResult(124, _output.ToString(), TimedOut: true);
            await log.WriteLineAsync($"> dotnet {string.Join(' ', args)}");
            var r = await Shell.Run(DotnetCli, args, dir, with ?? env, left, log, ct: ct, lowPriority: true, runAs: runAs, keep: Jobs.GateJob.Keeper(Jobs.GateJob.IsKeptLine));
            _output.Append(r.Output);
            return r with { Output = _output.ToString() };
        }

        public async Task<ShellResult> Npm(string[] args)
        {
            var left = until - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero) return new ShellResult(124, _output.ToString(), TimedOut: true);
            await log.WriteLineAsync($"> npm {string.Join(' ', args)}");
            var r = await Shell.Run(NpmCli, args, dir, env, left, log, ct: ct, lowPriority: true, runAs: runAs, keep: Jobs.GateJob.Keeper(Jobs.GateJob.IsKeptLine));
            _output.Append(r.Output);
            return r with { Output = _output.ToString() };
        }

        public ShellResult Say(string text)
        {
            log.WriteLine(text);
            _output.AppendLine(text);
            return new ShellResult(0, _output.ToString(), TimedOut: false);
        }

        public ShellResult Fail(string text)
        {
            log.WriteLine(text);
            _output.AppendLine(text);
            return new ShellResult(2, _output.ToString(), TimedOut: false);
        }
    }

    [GeneratedRegex(@"^Project\(""\{[^}]+\}""\) = ""[^""]+"", ""([^""]+\.csproj)""", RegexOptions.Multiline)]
    private static partial Regex SlnProject();

    // Any .sln entry, a project or a solution folder: its path and its GUID.
    [GeneratedRegex(@"^Project\(""\{[^}]+\}""\) = ""[^""]+"", ""([^""]+)"", ""(\{[^}]+\})""", RegexOptions.Multiline)]
    private static partial Regex SlnEntry();

    [GeneratedRegex(@"^(# Visual Studio Version |VisualStudioVersion = |MinimumVisualStudioVersion = )")]
    private static partial Regex EditorVersion();
}
