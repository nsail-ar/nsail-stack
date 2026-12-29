// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging;
using NSail.Harness.Locks;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A pass's lock sweep over a GitHub that fails one lock: a 5xx or a lost connection leaves that lock for
// the next pass's sweep and the pass plans on; a limit still fails the pass and holds the next ones.
[Collection(nameof(PassFailureTests))]
public class LockSweepTests
{
    static readonly TimeSpan Stale = Markers.ClaimLapse + TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task AStaleLockWhoseDeleteGitHubFailsStaysForTheNextPassAndThePassPlansOn(HttpStatusCode status)
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale, LockDeletes = new([status]) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(1, hub.Deletes);
        Assert.DoesNotContain(log.Seen, r => r.Level == LogLevel.Error);
        var left = Assert.Single(log.Seen, r => r.Level == LogLevel.Warning);
        Assert.Equal("#{Story}: lock left for the next pass — the provider answered {ProviderStatus}", left.Template);
        Assert.Equal(1, left.Value("Story"));
        Assert.Equal((int)status, left.Value("ProviderStatus"));
        Assert.DoesNotContain("Server Error", left.Flattened, StringComparison.Ordinal);
        Assert.DoesNotContain("docs.github.com", left.Flattened, StringComparison.Ordinal);

        harness.Loop.Wake();
        var next = await harness.NextPass(pass);

        Assert.Null(next.Error);
        Assert.Equal(2, hub.Deletes);
        Assert.Contains(log.Seen, r => r.Template == "#{Story}: lock released — {Why}" && Equals(r.Value("Story"), 1));
    }

    [Fact]
    public async Task AStaleLockWhoseDeleteLosesItsConnectionIsSentOnceAndThePassPlansOn()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale, LockDeletes = new([null]) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(1, hub.Deletes);
        var left = Assert.Single(log.Seen, r => r.Level == LogLevel.Warning);
        Assert.Equal("#{Story}: lock left for the next pass — the provider did not answer", left.Template);
        Assert.Equal(1, left.Value("Story"));
        Assert.DoesNotContain(left.Values, v => v.Key == "ProviderStatus");
    }

    // The first pass reads the ref for its orphans as well, outside the sweep: the read fails from the second on.
    [Fact]
    public async Task ALockWhoseRefReadStillFailsAfterItsResendsIsLeftAndNothingIsDeleted()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale, LockDeletes = new([HttpStatusCode.InternalServerError]) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);
        var first = await harness.Start();
        hub.LockReadAnswer = HttpStatusCode.InternalServerError;
        var sent = hub.Count;

        harness.Loop.Wake();
        var pass = await harness.NextPass(first);

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(1, hub.Deletes);
        Assert.Equal(3, hub.Calls.Skip(sent).Count(c => c.Call == $"GET /repos/{FakeGitHub.Repo}/git/ref/locks/app-1"));
        var left = log.Seen.Where(r => r.Level == LogLevel.Warning).Last();
        Assert.Equal(1, left.Value("Story"));
        Assert.Equal(500, left.Value("ProviderStatus"));
        Assert.DoesNotContain(log.Seen, r => r.Level == LogLevel.Error);
    }

    // The record of a release's ring lives as long as the ring: no job holds it, and no sweep releases it.
    [Fact]
    public async Task TheRecordOfAReleasesRingIsNoStaleLockHoweverOldItIs()
    {
        var hub = new FakeGitHub { Cuts = ["ring-acme-7", "release-acme"], LockAge = Stale };
        using var harness = new FakeGitHub.Harness(hub, new HarnessOptions
        {
            Machine = "box", Mode = HarnessMode.Live, Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }],
            Products = { ["acme"] = new ProductOptions { Name = "Acme", Labels = ["area:acme"], Ring = new RingOptions { Domain = "acme.test" } } },
        });

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(1, hub.Deletes);
        Assert.Contains("is no job's", (await harness.Loop.Unlock("ring-acme-7")).Refused);
        Assert.Equal(1, hub.Deletes);
    }

    // With no product's releases walked on a ring any more nothing reads the record: it stays until a hand asks for it to go.
    [Fact]
    public async Task TheRecordOfARingIsLetGoByAHandOnceNoProductHasRings()
    {
        var hub = new FakeGitHub { Cuts = ["ring-acme-7"], LockAge = Stale };
        using var harness = new FakeGitHub.Harness(hub, new HarnessOptions { Machine = "another", Mode = HarnessMode.Live, Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }] });

        await harness.Start();
        Assert.Equal(0, hub.Deletes);

        var (refused, left) = await harness.Loop.Unlock("ring-acme-7");

        Assert.Null(refused);
        Assert.Contains("the ring of acme's release #7, which may still be living in Ops", left);
        Assert.Equal(1, hub.Deletes);
    }

    [Fact]
    public async Task ACutLockWhoseDeleteGitHubFailsStaysForTheNextPassAndThePassPlansOn()
    {
        var hub = new FakeGitHub { Cuts = ["release-acme"], LockAge = Stale, LockDeletes = new([HttpStatusCode.InternalServerError]) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(1, hub.Deletes);
        var left = Assert.Single(log.Seen, r => r.Level == LogLevel.Warning);
        Assert.Equal("{Lock}: lock left for the next pass — the provider answered {ProviderStatus}", left.Template);
        Assert.Equal("release-acme", left.Value("Lock"));
        Assert.Equal(500, left.Value("ProviderStatus"));
        Assert.DoesNotContain("Server Error", left.Flattened, StringComparison.Ordinal);

        harness.Loop.Wake();
        await harness.NextPass(pass);

        Assert.Equal(2, hub.Deletes);
        Assert.Contains(log.Seen, r => r.Template == "{Lock}: lock released — {Why}" && Equals(r.Value("Lock"), "release-acme"));
    }

    // The pass's read of the board lists the locks first; the sweeps' own listings fail after it.
    [Fact]
    public async Task ALockListingThatStillFailsAfterItsResendsSkipsTheSweepsAndThePassPlansOn()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale, LockListFailsFrom = 2 };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(0, hub.Deletes);
        Assert.DoesNotContain(log.Seen, r => r.Level == LogLevel.Error);
        var warnings = log.Seen.Where(r => r.Level == LogLevel.Warning).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Equal("lock sweep left for the next pass — the provider answered {ProviderStatus}", warnings[0].Template);
        Assert.Equal("cut lock sweep left for the next pass — the provider answered {ProviderStatus}", warnings[1].Template);
        Assert.All(warnings, w => Assert.Equal(500, w.Value("ProviderStatus")));
        Assert.All(warnings, w => Assert.DoesNotContain("Server Error", w.Flattened, StringComparison.Ordinal));
    }

    // Only the cuts' sweep reads a cut's holder: the read of the board skips every lock that is no story's.
    [Fact]
    public async Task ACutHolderReadThatStillFailsSkipsTheCutSweepAndThePassPlansOn()
    {
        var hub = new FakeGitHub { Cuts = ["release-acme"], LockAge = Stale, TagReadAnswer = HttpStatusCode.ServiceUnavailable };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.NotNull(pass.Plan);
        Assert.Equal(0, hub.Deletes);
        Assert.DoesNotContain(log.Seen, r => r.Level == LogLevel.Error);
        var skipped = Assert.Single(log.Seen, r => r.Level == LogLevel.Warning);
        Assert.Equal("cut lock sweep left for the next pass — the provider answered {ProviderStatus}", skipped.Template);
        Assert.Equal(503, skipped.Value("ProviderStatus"));
        Assert.DoesNotContain("Server Error", skipped.Flattened, StringComparison.Ordinal);
    }

    // The lock the fleet's turn is taken under is held for one step and renewed by no beat: one a job died
    // holding is released by the cuts' sweep, and the turn is the next release's to take.
    [Fact]
    public async Task TheTurnsLockADeadJobLeftIsSweptAsACutsIs()
    {
        var hub = new FakeGitHub { Cuts = [ReleaseJob.TurnLock], LockAge = Markers.ClaimLapse + TimeSpan.FromMinutes(1) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(1, hub.Deletes);
        Assert.Contains(log.Seen, r => r.Template == "{Lock}: lock released — {Why}" && Equals(r.Value("Lock"), ReleaseJob.TurnLock));
    }

    // A pin's gate's lock (HarnessLoop.CutOf) is the cuts' sweep's: one a dead harness left unrenewed is released.
    [Fact]
    public async Task APinsLockItsHolderLeftUnrenewedIsSweptAsACutsIs()
    {
        var hub = new FakeGitHub { Cuts = ["pin-6552"], LockAge = Markers.ClaimLapse + TimeSpan.FromMinutes(1) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(1, hub.Deletes);
        Assert.Contains(log.Seen, r => r.Template == "{Lock}: lock released — {Why}" && Equals(r.Value("Lock"), "pin-6552"));
    }

    [Fact]
    public async Task AStaleLockWhoseDeleteSucceedsIsReleased()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(1, hub.Deletes);
        var released = Assert.Single(log.Seen, r => r.Level == LogLevel.Warning);
        Assert.Equal("#{Story}: lock released — {Why}", released.Template);
        Assert.Equal("not renewed by other for over 30 minutes", released.Value("Why"));
    }

    // Three beats unrenewed: another machine's sweep releases it, and the next pass's read finds the story
    // held by nothing, so its claim comes off and it is in the queue again
    // (PlannerTests.AStaleClaimComesOffAndTheStoryIsTakenAgain). Two beats are a harness still alive.
    [Fact]
    public async Task ALockUnrenewedForThreeBeatsIsReleasedByAnotherMachinesSweepAndTheStoryIsPlannedAgain()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Markers.ClaimLapse + TimeSpan.FromMinutes(1) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.DoesNotContain(pass.Plan!.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 1 });
        Assert.Equal(1, hub.Deletes);
        Assert.Contains(log.Seen, r => r.Template == "#{Story}: lock released — {Why}" && Equals(r.Value("Story"), 1));

        harness.Loop.Wake();
        var next = await harness.NextPass(pass);

        Assert.Contains(next.Plan!.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 1, Value: Labels.Claimed });
        Assert.Null(HarnessLoop.Lapsed(new LockHolder("other", "job", "Dev", DateTimeOffset.UtcNow - Markers.ClaimBeat * 2), DateTimeOffset.UtcNow));
    }

    // Its job started six hours ago and its harness renewed the lock a beat ago: the job lives on
    // another machine, so nothing is deleted, nothing logged, and the story stays claimed.
    [Fact]
    public async Task AnotherMachinesLockItsHarnessRenewedStaysHoweverLongItsJobRuns()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Markers.ClaimBeat };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(0, hub.Deletes);
        Assert.DoesNotContain(log.Seen, r => r.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task ARateLimitOnASweepDeleteStillFailsThePassAndHoldsTheNextOnes()
    {
        var hub = new FakeGitHub { Locked = [1], LockAge = Stale, LockDeleteLimitedFor = TimeSpan.FromMinutes(12) };
        var log = new Records();
        using var harness = new FakeGitHub.Harness(hub, log: log);
        var before = DateTimeOffset.UtcNow;

        var pass = await harness.Start();

        Assert.NotNull(pass.Error);
        Assert.Empty(pass.Started);
        Assert.Equal(1, hub.Deletes);
        var failed = Assert.Single(log.Seen, r => r.Level == LogLevel.Error);
        Assert.Equal(HarnessLoop.FailedAnswered, failed.Template);
        Assert.Equal(PassCall.Locks, failed.Value("ProviderCall"));
        Assert.Equal(403, failed.Value("ProviderStatus"));
        Assert.InRange(HarnessLoop.HeldFor(harness.Loop.LimitedUntil, before)!.Value, HarnessLoop.MaxLimitBackoff - TimeSpan.FromSeconds(5), HarnessLoop.MaxLimitBackoff + TimeSpan.FromSeconds(5));
    }

    sealed record Record(LogLevel Level, string? Template, IReadOnlyList<KeyValuePair<string, object?>> Values, string Flattened)
    {
        public object? Value(string key)
        {
            return Values.FirstOrDefault(v => v.Key == key).Value;
        }
    }

    sealed class Records : ILogger<HarnessLoop>
    {
        readonly List<Record> _seen = [];

        public IReadOnlyList<Record> Seen
        {
            get { lock (_seen) return _seen.ToList(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? (state as IEnumerable<KeyValuePair<string, object?>>)?.ToList() ?? [];
            var template = values.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string;
            var flattened = string.Join('|', values.Select(v => $"{v.Key}={v.Value}").Append(formatter(state, exception)).Append(exception?.ToString()));
            lock (_seen) _seen.Add(new Record(logLevel, template, values, flattened));
        }
    }
}
