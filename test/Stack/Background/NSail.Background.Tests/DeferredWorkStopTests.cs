// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;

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
        await using var provider = Harness.Build(services => services.AddDeferredWork());

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        runner.Dispose();

        await Ended(runner.ExecuteTask!);

        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
    }

    static async Task Ended(Task task)
    {
        await Task.WhenAny(task, Task.Delay(_bound));

        Assert.True(task.IsCompleted, $"the runner did not end within {_bound.TotalSeconds} seconds.");
    }
}
