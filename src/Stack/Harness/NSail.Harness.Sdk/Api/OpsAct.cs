// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// A pause (with its why) or a resume made in Ops. The Harness applies an act once, the first time it
// sees its Id; an act at the machine after it holds until Ops sends one with a new Id.
public sealed record OpsAct(string Id, string Kind, string? Why = null, string? By = null)
{
    public const string Pause = "pause";
    public const string Resume = "resume";
}
