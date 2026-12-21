// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;

namespace NSail.Background.Tests;

// Starts after the runner and refuses to: the host's start throws with the runner already
// running, and nothing ever calls the host's StopAsync.
sealed class RefusedStart : IHostedService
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

/// <summary>Through a real <see cref="IHost"/>: "BackgroundService failed" is the host's line,
/// written when a runner's task ends faulted or canceled outside the host's own stop.</summary>
public sealed class DeferredWorkHostTests
{
    static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_host_that_goes_down_without_its_stop_while_the_queue_waits_logs_no_failure()
    {
        var logs = new LogRecorder();

        var host = new HostBuilder()
            .ConfigureLogging(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Trace);
                builder.AddProvider(logs);
            })
            .ConfigureServices(services =>
            {
                services.AddDeferredWork();
                services.AddHostedService<RefusedStart>();
            })
            .Build();

        var runner = host.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        // Disposing the host disposes the runner, which cancels its stopping token.
        host.Dispose();

        await Record.ExceptionAsync(() => runner.ExecuteTask!.WaitAsync(_bound));

        var refused = Assert.Single(logs.Entries.Where(entry => entry.Level >= LogLevel.Error));

        Assert.IsType<InvalidOperationException>(refused.Exception);
        Assert.Equal(TaskStatus.RanToCompletion, runner.ExecuteTask!.Status);
    }
}
