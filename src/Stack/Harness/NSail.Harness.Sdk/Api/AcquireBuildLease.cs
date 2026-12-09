// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// A lane's build waits here for a turn, served by rank (lower first); the answer is the lease to
// give back when the build ends. Rank spans every tier the planner ranks, the release andon's -2
// first.
[HarnessAccess(HarnessAccess.Lease)]
[Http(Post, "api/harness/leases")]
public class AcquireBuildLease : IMessage<Guid>
{
    [MaxLength(100)]
    public required string Holder { get; set; }
    [Range(-2, 20)]
    public int Rank { get; set; } = 9;
    // The asking process, on the harness's own machine: its turn goes back to the line once it is gone.
    [Range(1, int.MaxValue)]
    public int? Pid { get; set; }
}
