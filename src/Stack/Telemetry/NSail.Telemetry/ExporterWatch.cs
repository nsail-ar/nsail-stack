// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics.Tracing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NSail.Telemetry;

/// <summary>Carries the exporter's own failures — a rejected key, an unreachable collector —
/// from OpenTelemetry's internal EventSource, which nothing reads by default, to ILogger.
/// Logged at most once per <see cref="Interval"/>: a collector that is down fails every batch,
/// and a line per failure would be the flood the export is already.</summary>
public sealed class ExporterWatch : EventListener, IHostedService
{
    public static TimeSpan Interval { get; } = TimeSpan.FromMinutes(1);

    const string SourcePrefix = "OpenTelemetry-Exporter";

    readonly ILogger<ExporterWatch> _logger;
    readonly TimeProvider _clock;
    readonly object _gate = new();
    long _last;
    bool _armed;

    // The base constructor reports the sources that already exist before this one's fields are
    // set, so those are held here and enabled once it is built.
    List<EventSource>? _early;

    public ExporterWatch(ILogger<ExporterWatch> logger, TimeProvider clock)
    {
        _logger = logger;
        _clock = clock;

        lock (_gate)
        {
            _armed = true;

            foreach (var source in _early ?? [])
            {
                Enable(source);
            }

            _early = null;
        }
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (!eventSource.Name.StartsWith(SourcePrefix, StringComparison.Ordinal))
        {
            return;
        }

        lock (_gate)
        {
            if (!_armed)
            {
                (_early ??= []).Add(eventSource);

                return;
            }
        }

        Enable(eventSource);
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (eventData.Level > EventLevel.Warning || !_armed)
        {
            return;
        }

        var now = _clock.GetTimestamp();

        lock (_gate)
        {
            if (_last != 0 && _clock.GetElapsedTime(_last, now) < Interval)
            {
                return;
            }

            _last = now;
        }

        var detail = eventData.Message is { } format && eventData.Payload is { } payload
            ? string.Format(format, payload.ToArray())
            : eventData.EventName;

        _logger.LogWarning("The telemetry exporter failed ({Source}): {Detail}", eventData.EventSource.Name, detail);
    }

    void Enable(EventSource source)
    {
        EnableEvents(source, EventLevel.Warning);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
