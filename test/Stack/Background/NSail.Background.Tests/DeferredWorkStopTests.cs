// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>The queue's own stop is its end, not its failure: an execute task that ended
/// cancelled is reported by the generic host as a crashed service whenever the cancellation did
/// not come through the host's own <c>StopAsync</c> — a provider disposed with no stop, the
/// fault nsail#6204 traced.</summary>
public sealed class DeferredWorkStopTests
{
    static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task An_idle_queue_that_is_stopped_ends_completed_and_logs_nothing()
    {
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => services.AddDeferredWork(), logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);
        await runner.StopAsync(CancellationToken.None);

        await Ended(runner);

        Assert.True(runner.ExecuteTask!.IsCompletedSuccessfully, $"the queue ended {runner.ExecuteTask.Status}.");
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task An_idle_queue_disposed_with_no_stop_ends_completed_and_logs_nothing()
    {
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => services.AddDeferredWork(), logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        runner.Dispose();

        await Ended(runner);

        Assert.True(runner.ExecuteTask!.IsCompletedSuccessfully, $"the queue ended {runner.ExecuteTask.Status}.");
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task A_queue_disposed_with_no_stop_mid_item_ends_completed_and_the_item_keeps_its_scope()
    {
        var logs = new LogRecorder();
        var ledger = new Ledger();
        var started = new Signal();
        var gate = new Gate();

        await using var provider = Harness.Build(
            services =>
            {
                services.AddScoped<Witness>();
                services.AddSingleton(ledger);
                services.AddDeferredWork();
            },
            logs);

        provider.GetRequiredService<DeferredWork>().Enqueue("Tests.Disposed", Tenant.None, async (scope, _) =>
        {
            var witness = scope.GetRequiredService<Witness>();

            witness.Busy = true;
            started.Record();

            await gate.Open.Task;

            witness.Busy = false;
            ledger.Add("ended");
        });

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);
        await started.Reached.WaitAsync(_bound);

        runner.Dispose();

        await Ended(runner);

        gate.Open.SetResult();

        await ledger.Released.WaitAsync(_bound);

        Assert.Equal(["ended", "released"], ledger.Events);
        Assert.True(runner.ExecuteTask!.IsCompletedSuccessfully, $"the queue ended {runner.ExecuteTask.Status}.");
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    // Swallowed here so the status is the assertion, not the exception the wait would rethrow.
    static async Task Ended(BackgroundService runner)
    {
        await ((Task)runner.ExecuteTask!).WaitAsync(_bound).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
