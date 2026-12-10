// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;
using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// A job sent by hand, past the plan's order and the machine's limits, never past the story's lock, Debug mode, a pause,
// the quota wall or, for a Dev, the slots' browser check (a failed free slot is checked again first):
// a Release takes a product; a Review and a Gate a story and a PR, and the PR's repository when it is
// not the default one (a Gated one); a Dev and an Analyze a story.
// Answers the started job's id.
[Http(Post, "api/harness/runs")]
public class RunJob : IMessage<string>
{
    public required WorkKind Kind { get; set; }
    [Range(1, 1_000_000)]
    public int? Story { get; set; }
    [Range(1, 1_000_000)]
    public int? Pr { get; set; }
    [MaxLength(50)]
    public string? Product { get; set; }

    // A Review's or a Gate's PR's repository, by its name (`owner/name`); none is the default one.
    [MaxLength(200)]
    public string? Repository { get; set; }
}
