// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// A pause or a resume made in Ops. The reply carries the last one made; its Id is what the Harness
// applies once, whatever happened at the machine before it.
public sealed record HarnessAct(string Id, string Kind, string? Why = null)
{
    public const string Pause = "pause";
    public const string Resume = "resume";
}
