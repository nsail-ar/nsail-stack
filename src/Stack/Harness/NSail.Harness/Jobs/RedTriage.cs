// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Board;

namespace NSail.Harness.Jobs;

// The analyst's sort of a release red, one failed test at a time (its triage.txt): `obvious` — the
// test is stale, a sentence of the change that broke it states the new value and the fix touches only
// test files; `complex` — the test holds a rule the change never dropped, and the commit of the cut that
// broke it (the culprit) is reverted; `none` — no culprit is named, and the cut's commits are halved
// until one turns the test red. The red is obvious only when every failed test is; one complex test
// makes it complex.
public static partial class RedTriage
{
    public const string Obvious = "obvious";
    public const string Complex = "complex";
    public const string None = "none";

    const string Opens = "<!-- harness:triage";

    // The triage as read from triage.txt, or why it is no verdict. Each line is `<test> obvious <the
    // quoted sentence>`, `<test> complex <sha>` or `<test> none`; every failed test is named once, and
    // no test the red did not fail is.
    public static (Triage? Triage, string? Refused) Read(string text, IReadOnlyCollection<string> failed)
    {
        var tests = new List<TriagedTest>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !TestName().IsMatch(parts[0])) return (null, $"`{line}` names no test and no sort");
            var (test, kind, rest) = (parts[0], parts[1], parts.Length > 2 ? parts[2].Trim() : "");
            if (!failed.Contains(test, StringComparer.Ordinal)) return (null, $"`{test}` is no failed test of the red");
            if (tests.Any(t => t.Test == test)) return (null, $"`{test}` is sorted twice");
            switch (kind)
            {
                case Obvious when rest.Length > 0:
                    tests.Add(new TriagedTest(test, Obvious, Said: rest));
                    break;
                case Obvious:
                    return (null, $"`{test}` is obvious and quotes no sentence");
                case Complex when Sha().IsMatch(rest):
                    tests.Add(new TriagedTest(test, Complex, Culprit: rest));
                    break;
                case Complex:
                    return (null, $"`{test}` is complex and names no culprit's sha");
                case None:
                    tests.Add(new TriagedTest(test, None));
                    break;
                default:
                    return (null, $"`{test}` is sorted `{kind}`, not obvious, complex or none");
            }
        }
        if (failed.FirstOrDefault(f => tests.All(t => t.Test != f)) is { } missing) return (null, $"`{missing}` is not sorted");
        return (new Triage(tests), null);
    }

    // The triage as a marker on the red story's thread: culprits written whole, and each quoted sentence
    // escaped (no `|`, `>` or space survives it), so the merge that skips the read can still quote it.
    public static string Marker(Triage triage)
    {
        return $"{Opens} {string.Join('|', triage.Tests.Select(Entry))} -->";
    }

    static string Entry(TriagedTest t)
    {
        return t switch
        {
            { Culprit: { } sha } => $"{t.Test}={t.Kind}:{sha}",
            { Said: { } said } => $"{t.Test}={t.Kind}:{Uri.EscapeDataString(said)}",
            _ => $"{t.Test}={t.Kind}",
        };
    }

    // The triage the newest marker written by the harness (or the fleet) names; null with none.
    public static Triage? Of(IEnumerable<StoryComment> comments, Func<StoryComment, bool> trusted)
    {
        foreach (var c in comments.OrderByDescending(c => c.At))
        {
            if (!trusted(c) || MarkerLine().Match(c.Body) is not { Success: true } m) continue;
            var tests = m.Groups[1].Value.Split('|').Select(e => EntryLine().Match(e)).ToList();
            if (tests.Any(t => !t.Success)) continue;
            return new Triage(tests.Select(t => t.Groups["sha"].Success
                ? new TriagedTest(t.Groups["test"].Value, Complex, Culprit: t.Groups["sha"].Value)
                : t.Groups["said"].Success
                    ? new TriagedTest(t.Groups["test"].Value, Obvious, Said: Uri.UnescapeDataString(t.Groups["said"].Value))
                    : new TriagedTest(t.Groups["test"].Value, t.Groups["kind"].Value)).ToList(), c.At);
        }
        return null;
    }

    // Whether a diff touches nothing but test projects: every path under a `test/` or `tests/` root, or
    // inside a project folder whose name ends `.Tests` or `.E2E`. An obvious fix that touches anything
    // else is no obvious fix.
    public static bool TestOnly(IReadOnlyCollection<string> files)
    {
        return files.Count > 0 && files.All(f =>
        {
            var segments = f.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length > 1 && (segments[0] is "test" or "tests"
                || segments[..^1].Any(s => s.EndsWith(".Tests", StringComparison.Ordinal) || s.EndsWith(".E2E", StringComparison.Ordinal)));
        });
    }

    [GeneratedRegex(@"^[\w.]+$")] private static partial Regex TestName();
    [GeneratedRegex("^[0-9a-f]{7,40}$")] private static partial Regex Sha();
    [GeneratedRegex(@"^<!-- harness:triage ([^>]+) -->[ \t]*\r?$", RegexOptions.Multiline)] private static partial Regex MarkerLine();
    [GeneratedRegex(@"^(?<test>[\w.]+)=(?:obvious:(?<said>[^|>\s]+)|(?<kind>obvious|none)|complex:(?<sha>[0-9a-f]{40}))$")] private static partial Regex EntryLine();
}

// One failed test's sort: the sentence an obvious one quotes, the culprit a complex one names.
public sealed record TriagedTest(string Test, string Kind, string? Said = null, string? Culprit = null);

// The red's sort, dated by the comment that said it (null as read from triage.txt).
public sealed record Triage(IReadOnlyList<TriagedTest> Tests, DateTimeOffset? At = null)
{
    public string Kind => Tests.Any(t => t.Kind == RedTriage.Complex) ? RedTriage.Complex
        : Tests.Count > 0 && Tests.All(t => t.Kind == RedTriage.Obvious) ? RedTriage.Obvious
        : RedTriage.None;

    // The commits to revert, in the order the tests named them.
    public IReadOnlyList<string> Culprits => Tests.Select(t => t.Culprit).OfType<string>().Distinct().ToList();
}
