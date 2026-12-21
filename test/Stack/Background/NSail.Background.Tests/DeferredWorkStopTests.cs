// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>The deferred queue's stop is not a failure, whichever route cancels its token: the
/// host forgives a cancelled background service only after its own StopAsync, so the runner
/// ends its execute task completed, not cancelled.</summary>
public sealed class DeferredWorkStopTests
{
    static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task The_runner_stopped_outside_a_host_ends_its_task_completed()
    {
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => services.AddDeferredWork(), logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);
        await runner.StopAsync(CancellationToken.None);

        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task The_runner_disposed_without_a_stop_ends_its_task_completed()
    {
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => services.AddDeferredWork(), logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        runner.Dispose();

        await Ended(runner.ExecuteTask!);

        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task The_runner_disposed_without_a_stop_mid_item_ends_its_task_completed_and_the_item_keeps_its_scope()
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

        await Ended(runner.ExecuteTask!);

        gate.Open.SetResult();

        await ledger.Released.WaitAsync(_bound);

        Assert.Equal(["ended", "released"], ledger.Events);
        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    static async Task Ended(Task task)
    {
        await Task.WhenAny(task, Task.Delay(_bound));

        Assert.True(task.IsCompleted, $"the runner did not end within {_bound.TotalSeconds} seconds.");
    }
}
