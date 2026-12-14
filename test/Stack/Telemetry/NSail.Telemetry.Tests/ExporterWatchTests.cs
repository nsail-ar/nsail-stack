// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics.Tracing;
using Microsoft.Extensions.Logging;

namespace NSail.Telemetry.Tests;

/// <summary>The exporter's own failures reach ILogger, at most once per interval.</summary>
public sealed class ExporterWatchTests
{
    [Fact]
    public void An_exporter_failure_is_logged_once_per_interval()
    {
        var logger = new Lines();
        var clock = new Clock();

        using var watch = new ExporterWatch(logger, clock);
        using var source = new FakeExporterSource();

        source.Failed("401 Unauthorized");
        source.Failed("401 Unauthorized");

        Assert.Single(logger.Entries);

        clock.Advance(ExporterWatch.Interval + TimeSpan.FromSeconds(1));
        source.Failed("connection refused");

        Assert.Equal(2, logger.Entries.Count);
        Assert.Contains("connection refused", logger.Entries[1]);
    }

    sealed class Clock : TimeProvider
    {
        long _ticks = 1;

        public override long TimestampFrequency
        {
            get { return TimeSpan.TicksPerSecond; }
        }

        public override long GetTimestamp()
        {
            return _ticks;
        }

        public void Advance(TimeSpan by)
        {
            _ticks += by.Ticks;
        }
    }

    [EventSource(Name = "OpenTelemetry-Exporter-OpenTelemetryProtocol-Test")]
    sealed class FakeExporterSource : EventSource
    {
        [Event(1, Level = EventLevel.Error, Message = "Export failed: {0}")]
        public void Failed(string reason)
        {
            WriteEvent(1, reason);
        }
    }

    sealed class Lines : ILogger<ExporterWatch>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Entries.Add(formatter(state, exception));
        }
    }
}
