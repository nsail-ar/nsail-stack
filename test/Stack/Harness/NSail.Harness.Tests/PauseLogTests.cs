// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSail.Harness.Lanes;
using NSail.Harness.Watching;
using NSail.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace NSail.Harness.Tests;

// What the log store reads of a pause: its kind travels where its text does not.
public sealed class PauseLogTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("harness-pause-log").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    public void AHandsPauseAndItsResumeReachTheStoreWithTheirKindAndNotTheirText()
    {
        var records = new Recorder();
        using (var factory = LoggerFactory.Create(logging =>
        {
            logging.AddOpenTelemetry(telemetry =>
            {
                telemetry.AddProcessor(new LogScrubber());
                telemetry.AddProcessor(records);
            });
        }))
        {
            var loop = new HarnessLoop(null!, null!, null!, null!, new JobHistory(Path.Combine(_root, "history")), null!, null!, null!, null!,
                Options.Create(new HarnessOptions()), null!, new HarnessMetrics(), new WatchState(null),
                new HarnessState(_root), factory.CreateLogger<HarnessLoop>());

            loop.Pause("ns harness down");
            loop.Resume();
            loop.Resume();
        }

        Assert.Collection(records.Seen,
            paused =>
            {
                Assert.Equal("paused ({Kind}): {Why}", paused.Body);
                Assert.Equal(PauseKind.Hand, paused.Tag("Kind"));
            },
            resumed =>
            {
                Assert.Equal("resumed by a hand: the {Kind} pause lifted", resumed.Body);
                Assert.Equal(PauseKind.Hand, resumed.Tag("Kind"));
            });
        Assert.DoesNotContain(records.Seen, seen => seen.Flattened.Contains("ns harness down", StringComparison.Ordinal));
    }

    // LogRecord instances are pooled: what a test keeps is what it read on the way out.
    sealed record Seen(string? Body, IReadOnlyList<KeyValuePair<string, object?>> Attributes, string Flattened)
    {
        public object? Tag(string key)
        {
            return Attributes.FirstOrDefault(a => a.Key == key).Value;
        }
    }

    sealed class Recorder : BaseProcessor<LogRecord>
    {
        public List<Seen> Seen { get; } = [];

        public override void OnEnd(LogRecord data)
        {
            var attributes = (data.Attributes ?? []).ToList();
            var flattened = string.Join('|', attributes.Select(a => $"{a.Key}={a.Value}").Append(data.Body).Append(data.FormattedMessage));
            Seen.Add(new Seen(data.Body, attributes, flattened));
        }
    }
}
