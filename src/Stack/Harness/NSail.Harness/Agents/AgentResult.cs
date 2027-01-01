// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Agents;

// QuotaUntil is set when the run died on the account's usage wall: nothing more starts
// before that instant, and the death is no story's fault. ApiFailure is set when the run ended on
// its agent's API failing it or never answering: no story's fault either.
public sealed record AgentResult(int ExitCode, bool TimedOut, DateTimeOffset? QuotaUntil, bool QuotaRefused, string? Result, AgentApiFailure? ApiFailure = null)
{
    // The session the run was, where its driver can go on from one (AgentRun.Continues).
    public string? Session { get; init; }

    // The turns the run took, where its driver counts them.
    public int? Turns { get; init; }

    // Whether the run ended because it had used every turn it was given (AgentRun.MaxTurns).
    public bool TurnsSpent { get; init; }
}

// The agent's API ended the run: a 5xx (its Status), or a call nothing answered (a time-out, a lost
// connection, a name that did not resolve), which has none. Exit is set when the agent's own process ended
// with no result at all (killed, crashed): nothing answered there either.
public sealed record AgentApiFailure(int? Status, int? Exit = null)
{
    // What the API did, for the run's outcome and the story's thread: `answered 529`, `did not answer`,
    // `gave no result: the agent's process ended first (exit 137)`.
    public string Said => Exit is { } e ? $"gave no result: the agent's process ended first (exit {e})" : Status is { } s ? $"answered {s}" : "did not answer";
}
