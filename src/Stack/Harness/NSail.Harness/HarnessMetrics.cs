// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics.Metrics;

namespace NSail.Harness;

// What an alert reads, as instruments and not log lines (a telemetry pipeline may cut a log's
// strings; a metric keeps its tags): every job that ends, by kind, outcome (ok, broke,
// provider, stopped, machine, shared) and the repository its PR is in, every pass, by outcome (ok, failed) and a failed one's provider status, and how long
// the harness has stood paused.
public sealed class HarnessMetrics : IDisposable
{
    public const string MeterName = "NSail.Harness";

    readonly Meter _meter = new(MeterName);
    readonly Counter<long> _jobs;
    readonly Counter<long> _passes;
    Func<double> _paused = () => 0;

    public HarnessMetrics()
    {
        _jobs = _meter.CreateCounter<long>("harness.jobs", description: "Jobs that ended, by kind, repository (the one its PR is in, else the default) and outcome (ok, broke, provider: the provider's limit, its server's failure or a call it did not answer, stopped: the host's stop, machine: the machine's own workspace could not be prepared or a gate ran out its clock while the machine was saturated, shared: the mirror's fetch failed and the harness paused).");
        _passes = _meter.CreateCounter<long>("harness.passes", description: "Passes over the board, by outcome (ok, failed) and, when the provider answered a failed one, its status.");
        _meter.CreateObservableGauge("harness.paused", () => _paused(), unit: "s", description: "How long the harness has stood paused; 0 when it is not.");
    }

    // Whether an instrument is this one's: a process with several holds as many of each name.
    internal bool Holds(Instrument instrument)
    {
        return instrument.Meter == _meter;
    }

    public void JobEnded(string kind, string outcome, string repository)
    {
        _jobs.Add(1, new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("outcome", outcome), new KeyValuePair<string, object?>("repository", repository));
    }

    // `status`: the provider's code when a failed pass got one; a pass without it carries no such tag.
    public void Passed(bool failed, int? status = null)
    {
        var outcome = new KeyValuePair<string, object?>("outcome", failed ? "failed" : "ok");
        if (status is { } code)
        {
            _passes.Add(1, outcome, new KeyValuePair<string, object?>("status", code));
        }
        else
        {
            _passes.Add(1, outcome);
        }
    }

    public void PausedFor(Func<double> seconds)
    {
        _paused = seconds;
    }

    public void Dispose()
    {
        _meter.Dispose();
    }
}
