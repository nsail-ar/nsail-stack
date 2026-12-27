// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Lanes;

public sealed record ShellResult(int ExitCode, string Output, bool TimedOut, string Error = "")
{
    // Why the run's output could not be written to its log, when it could not; Output is what it is without the fault.
    public string? LogFault { get; init; }

    // Why the run failed, with the last lines it printed that `keep` accepts, on one line; null when it succeeded.
    public string? Failure(int lines = 5, Func<string, bool>? keep = null)
    {
        if (!TimedOut && ExitCode == 0) return null;
        var why = TimedOut ? "timed out" : $"exit {ExitCode}";
        var said = Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && (keep is null || keep(l))).TakeLast(lines).ToList();
        return said.Count == 0 ? why : $"{why}: {string.Join(" | ", said)}";
    }
}
