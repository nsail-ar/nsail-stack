// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// Lines of one telemetry stream in the last Hours, newest first. Filter is the condition a query adds
// (a SQL WHERE clause, no statement of its own). A production stream answers only its error lines, and
// of each only what the watch fingerprints.
[HarnessAccess(HarnessAccess.Read)]
[Http(Post, "api/harness/read/telemetry")]
public class ReadTelemetry : IMessage<TelemetryLines>
{
    [MaxLength(100)]
    public required string Stream { get; set; }

    [MaxLength(1000)]
    public string? Filter { get; set; }

    [Range(1, 24 * 14)]
    public int Hours { get; set; } = 24;

    [Range(1, 500)]
    public int Max { get; set; } = 100;
}

public sealed class TelemetryLines
{
    public required string Stream { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, string?>> Lines { get; init; }
}
