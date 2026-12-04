// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// What became of an answer, reported once in the next report: Posted, Stale or Failed, and why.
public sealed record AnswerOutcome(string Id, string Result, string? Reason = null)
{
    public const string Posted = "posted";
    public const string Stale = "stale";
    public const string Failed = "failed";
}
