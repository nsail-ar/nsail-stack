// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>What a vendor that answers no costs the operation that queued the send: nothing.
/// The request was answered long before the item ran, so the failure has nowhere to be reported
/// to except the metric and the log — and the item queued behind it still goes out, which is
/// the whole reason a notice nobody reads is on a queue at all (nsail#1988, the party
/// invitation).</summary>
public sealed class DeferredWorkFailureTests
{
    [Fact]
    public async Task An_item_that_throws_is_counted_failed_logged_and_the_queue_sends_the_next_one()
    {
        using var meters = new Meters();

        var logs = new LogRecorder();
        var signal = new Signal();

        await using var provider = Harness.Build(services => services.AddDeferredWork(), logs);

        var queue = provider.GetRequiredService<DeferredWork>();

        queue.Enqueue("Tests.Refused", Tenant.None, (_, _) => throw new InvalidOperationException("the vendor on the other end says no"));

        // Enqueued after the failing one, so reaching it at all is the assertion: a runner that
        // let the throw escape its loop would never record this.
        queue.Enqueue("Tests.Accepted", Tenant.None, (_, _) =>
        {
            signal.Record();

            return Task.CompletedTask;
        });

        await Harness.Run(provider, signal.Reached);

        meters.Poll();

        Assert.Equal(1, meters.Items("Tests.Refused", DeferredWorkMetrics.Failed));
        Assert.Equal(0, meters.Items("Tests.Refused", DeferredWorkMetrics.Succeeded));
        Assert.Equal(1, meters.Items("Tests.Accepted", DeferredWorkMetrics.Succeeded));

        Assert.Contains(
            logs.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is InvalidOperationException);
    }

    // The item in flight when the host goes ends on its own scope; the one queued behind it has
    // no host to run in, so it is neither run nor counted nor logged as a failure.
    [Fact]
    public async Task An_item_queued_behind_a_disposed_host_is_not_failed()
    {
        using var meters = new Meters();

        var logs = new LogRecorder();
        var signal = new Signal();
        var teardown = new Teardown();

        await using var provider = Harness.Build(
            services =>
            {
                services.AddSingleton(_ => teardown);
                services.AddDeferredWork();
            },
            logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        teardown.Runner = runner.ExecuteTask;

        provider.GetRequiredService<Teardown>();

        var queue = provider.GetRequiredService<DeferredWork>();

        queue.Enqueue("Tests.InFlight", Tenant.None, async (_, _) =>
        {
            signal.Record();

            await teardown.Disposing.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        });

        queue.Enqueue("Tests.Behind", Tenant.None, (_, _) => Task.CompletedTask);

        await signal.Reached.WaitAsync(TimeSpan.FromSeconds(10));

        await provider.DisposeAsync();

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.Equal(1, meters.Items("Tests.InFlight", DeferredWorkMetrics.Succeeded));
        Assert.Equal(0, meters.Items("Tests.Behind", DeferredWorkMetrics.Failed));
        Assert.True(runner.ExecuteTask!.IsCompletedSuccessfully);
    }
}
