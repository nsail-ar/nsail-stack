// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Background;

/// <summary>The <c>Background</c> section: whether the install runs its jobs, and the budgets of
/// the job runner and the deferred queue.</summary>
public class BackgroundOptions : IValidatableObject
{
    /// <summary>Runs none of the install's background jobs, the durable queue's drain included,
    /// for an install that is a copy of another. <see cref="DeferredWork"/> still runs. Read at
    /// startup.</summary>
    public bool JobsOff { get; set; }

    /// <summary>How long one pass of a job (one tenant's, for a per-tenant job) may run before
    /// the runner abandons it, unless <see cref="JobTimeouts"/> names the job. A slow pass holds
    /// one of the sweep's <see cref="SweepParallelism"/> seats for that long.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "1.00:00:00")]
    public TimeSpan JobTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Per-job override of <see cref="JobTimeout"/>, keyed by the job type's simple name,
    /// or by its <see cref="Type.ToString"/> (the full name, a generic's arguments included) where
    /// two registered jobs share the simple one.</summary>
    public Dictionary<string, TimeSpan> JobTimeouts { get; set; } = [];

    /// <summary>How many tenant passes of one job's sweep run at once; 1 sweeps them one after
    /// another. Each tick starts one tenant further along the roster than the last.</summary>
    [Range(1, 64)]
    public int SweepParallelism { get; set; } = 2;

    /// <summary>How long one deferred item may run before the queue stops waiting for it.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "1.00:00:00")]
    public TimeSpan DeferredTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (job, timeout) in JobTimeouts)
        {
            if (timeout < TimeSpan.FromMilliseconds(1) || timeout > TimeSpan.FromDays(1))
            {
                yield return new ValidationResult($"JobTimeouts:{job} must be between 1 ms and 1 day.", [nameof(JobTimeouts)]);
            }
        }
    }

    internal TimeSpan TimeoutOf(string job)
    {
        return JobTimeouts.TryGetValue(job, out var timeout) ? timeout : JobTimeout;
    }

    // The cooperative window: the token is cancelled at the budget and the work gets this much
    // longer to honour it before the runner stops waiting.
    internal static TimeSpan Grace(TimeSpan budget)
    {
        var half = budget / 2;
        var cap = TimeSpan.FromSeconds(5);

        return half < cap ? half : cap;
    }
}
