// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// One running job, cut as a host's stop cuts it: its record says who stopped it, when and why; its story, if
// it has one, takes `hand` and one comment saying so, and no harness takes it again until a hand lifts the
// label. Nothing is counted against the story, its lock is released and what it committed is pushed.
// Nothing else running is touched; an id that is not running is not found.
[Http(Post, "api/harness/runs/{id}/stop")]
public class StopJob : IMessage
{
    [AsRoute]
    [MaxLength(50)]
    public required string Id { get; set; }

    // Who stopped it; "a hand" when empty.
    [MaxLength(100)]
    public string? By { get; set; }

    [MaxLength(200)]
    public string? Why { get; set; }
}
