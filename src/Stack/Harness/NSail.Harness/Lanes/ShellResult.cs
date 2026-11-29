// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Lanes;

public sealed record ShellResult(int ExitCode, string Output, bool TimedOut, string Error = "")
{
    // Why the run failed, with the last lines it printed, on one line; null when it succeeded.
    public string? Failure(int lines = 5)
    {
        if (!TimedOut && ExitCode == 0) return null;
        var why = TimedOut ? "timed out" : $"exit {ExitCode}";
        var said = Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(lines).ToList();
        return said.Count == 0 ? why : $"{why}: {string.Join(" | ", said)}";
    }
}
