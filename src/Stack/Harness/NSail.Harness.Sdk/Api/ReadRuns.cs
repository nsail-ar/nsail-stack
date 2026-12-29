// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// The code host's word on a story's PRs, open and merged, in every repository: each head's CI and, when
// red, what failed and the tail of its log.
[HarnessAccess(HarnessAccess.Read)]
[Http(Post, "api/harness/read/runs")]
public class ReadRuns : IMessage<StoryRuns>
{
    [Range(1, 1_000_000)]
    public int Story { get; set; }
}

public sealed class StoryRuns
{
    public required IReadOnlyList<PrRuns> Prs { get; init; }
}

public sealed class PrRuns
{
    public required string Repository { get; init; }
    public int Number { get; init; }
    public required string Title { get; init; }
    public bool Open { get; init; }
    public required string Head { get; init; }
    public required string Ci { get; init; }
    public IReadOnlyList<string> Failed { get; init; } = [];
    public string? Tail { get; init; }
}
