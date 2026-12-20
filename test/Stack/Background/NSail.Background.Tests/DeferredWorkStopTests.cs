// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;

namespace NSail.Background.Tests;

// Started after the runner, and refuses: the host that composed it never starts, and its
// owner disposes it without a stop.
sealed class RefusingStart : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("this host does not start");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}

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

    [Fact]
    public async Task A_host_disposed_after_a_failed_start_logs_no_failure_for_the_runner()
    {
        var logs = new LogRecorder();

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddProvider(logs);
        builder.Services.AddDeferredWork();
        builder.Services.AddHostedService<RefusingStart>();

        var host = builder.Build();
        var runner = (BackgroundService)host.Services.GetServices<IHostedService>().Single(service => service.GetType().Name == "DeferredWorkRunner");

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        // The host logs a background service's end from its own continuation on the task, so
        // the wait is for a line, bounded, not for the task alone.
        var failed = logs.Awaits(entry => entry.Level >= LogLevel.Error && entry.Message.Contains("BackgroundService"));

        await ((IAsyncDisposable)host).DisposeAsync();
        await Ended(runner.ExecuteTask!);
        await Task.WhenAny(failed, Task.Delay(TimeSpan.FromSeconds(1)));

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error && entry.Message.Contains("BackgroundService"));
        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
    }

    static async Task Ended(Task task)
    {
        await Task.WhenAny(task, Task.Delay(_bound));

        Assert.True(task.IsCompleted, $"the runner did not end within {_bound.TotalSeconds} seconds.");
    }
}
