// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// What Ops answers a report with: the rulings it answered, for this Harness to post.
public sealed class HarnessReply
{
    public IReadOnlyList<RulingAnswer>? Answers { get; init; }
}
