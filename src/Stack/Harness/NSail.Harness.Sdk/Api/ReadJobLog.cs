// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// One page of a job log on this machine: the job by its id or its log's file name, or a story's newest when only
// the story is named. Pages count from the log's end, 0 the newest.
[HarnessAccess(HarnessAccess.Read)]
[Http(Post, "api/harness/read/log")]
public class ReadJobLog : IMessage<JobLogPage>
{
    [Range(1, 1_000_000)]
    public int? Story { get; set; }

    [MaxLength(50)]
    public string? Job { get; set; }

    [Range(0, 10000)]
    public int Page { get; set; }
}

public sealed class JobLogPage
{
    public required string Job { get; init; }
    public required string Work { get; init; }
    public int Page { get; init; }
    public int Pages { get; init; }

    // A line over 1,000 characters is its first 1,000 and `… [N characters cut]`.
    public required IReadOnlyList<string> Lines { get; init; }

    // Every job of the story this machine remembers, newest first: the ids another page can name.
    public required IReadOnlyList<JobRecord> Jobs { get; init; }
}
