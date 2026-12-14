// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NSail.Data.Testing;
using NSail.Security;
using NSail.Serialization;

namespace NSail.Messaging.Queue.Tests;

/// <summary>A delivery is minutes and a thread away from the request that queued it, so the
/// row carries the sender's W3C trace context and the delivery span continues it: a dead
/// letter is followed back to its request by trace id.</summary>
public sealed class QueueTraceTests
{
    [Fact]
    public async Task The_delivery_span_is_a_child_of_the_span_that_queued_the_row()
    {
        var delivered = new List<Activity>();

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "NSail.Queue.Tests" or QueueMetrics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == QueueMetrics.SourceName)
                {
                    delivered.Add(activity);
                }
            },
        };

        ActivitySource.AddActivityListener(listener);

        using var requests = new ActivitySource("NSail.Queue.Tests");

        await using var host = await HandlerHost.Start("queue_trace", QueueHarness.Context, services => QueueHarness.Compose(services));

        ActivityTraceId trace;
        ActivitySpanId request;

        using (var activity = requests.StartActivity("request"))
        {
            Assert.NotNull(activity);

            trace = activity.TraceId;
            request = activity.SpanId;

            await host.Send(new WriteLetter { Text = "traced" }, new Session { IsAuthenticated = true, UserId = Guid.NewGuid(), Roles = [QueueHarness.Clerk] });
        }

        var row = Assert.Single(await host.Read(db => db.Set<QueuedMessage>().ToListAsync()));
        var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Headers!, JsonOptions.Wire)!;

        Assert.StartsWith($"00-{trace}-", headers[QueueMetrics.TraceParent]);

        await host.Use<QueueDrain, int>(drain => drain.Run(CancellationToken.None));

        var delivery = Assert.Single(delivered);

        Assert.Equal(trace, delivery.TraceId);
        Assert.Equal(ActivityKind.Consumer, delivery.Kind);
        Assert.Equal(request, delivery.ParentSpanId);
    }
}
