// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// What an analyst may have the harness do on a stalled story, from a closed list written under
// `VERDICT: acted` in its verdict.txt, one per line: `regate` (the head's red at its gate taken back, so
// it is gated again), `rerun <gate|review|dev|qa>` (the story's job of that kind sent again), `unlock
// <lock>` (a named lock of this machine whose job is gone) and `cut <product>`. The harness runs them;
// the seat holds no token to do any of it. Anything else — code, infrastructure, a provider's write —
// is a story or a PR through the gate.
public sealed partial record Verb(string Name, string? Argument)
{
    public const string Regate = "regate";
    public const string Rerun = "rerun";
    public const string Unlock = "unlock";
    public const string Cut = "cut";

    // A cause takes a verb once in this window: the second time files a story instead (Markers.VerbFiled).
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);

    // The cause of a stall no wake named (dead voyages, a job broken twice, a builder's elsewhere).
    public const string Stalled = "stalled";

    // The jobs a rerun names, by the word the analyst writes.
    public static readonly IReadOnlyDictionary<string, WorkKind> Reruns = new Dictionary<string, WorkKind>
    {
        ["gate"] = WorkKind.Gate,
        ["review"] = WorkKind.Review,
        ["dev"] = WorkKind.Dev,
        ["qa"] = WorkKind.Qa,
    };

    // How the verb is counted and named in its marker.
    public string Key => Argument is null ? Name : $"{Name}-{Argument.ToLowerInvariant()}";

    public override string ToString()
    {
        return Argument is null ? Name : $"{Name} {Argument}";
    }

    // The verbs under the verdict line, and each line that is none of the list.
    public static (IReadOnlyList<Verb> Verbs, IReadOnlyList<string> Unknown) Read(string verdict)
    {
        var verbs = new List<Verb>();
        var unknown = new List<string>();
        foreach (var line in verdict.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var m = Line().Match(line);
            if (!m.Success || m.Groups[1].Value == Rerun && !Reruns.ContainsKey(m.Groups[2].Value) || m.Groups[1].Value == Regate && m.Groups[2].Success
                || m.Groups[1].Value != Regate && !m.Groups[2].Success)
            {
                unknown.Add(line);
                continue;
            }
            var verb = new Verb(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null);
            if (!verbs.Contains(verb)) verbs.Add(verb);
        }
        return (verbs, unknown);
    }

    [GeneratedRegex(@"^(regate|rerun|unlock|cut)(?:\s+([A-Za-z0-9][A-Za-z0-9-]*))?$")] private static partial Regex Line();
}

// What the loop runs of an analyst's verbs: each answers why not, or null when it is done or sent.
public interface IHarnessVerbs
{
    // The story's job sent again, started on a pass after the analysis lets go of the story.
    Task<string?> Rerun(WorkItem item, CancellationToken ct = default);

    // A named lock of this machine released, when no job of it runs. Refused: why it was not. Left: what the lock was the
    // record of and may be there still.
    Task<(string? Refused, string? Left)> Unlock(string name, CancellationToken ct = default);

    // The product's cut started on the next pass.
    Task<string?> Cut(string product, CancellationToken ct = default);
}
