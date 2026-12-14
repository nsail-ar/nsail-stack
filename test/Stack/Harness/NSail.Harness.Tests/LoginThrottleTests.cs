// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using NSail.Harness.Api;

namespace NSail.Harness.Tests;

public class LoginThrottleTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    static readonly IPAddress Caller = IPAddress.Parse("203.0.113.7");

    [Fact]
    public void An_address_past_its_failures_is_refused_until_the_minute_passes()
    {
        var clock = new Clock();
        var throttle = new LoginThrottle(clock);

        for (var failure = 0; failure < LoginThrottle.FailuresPerMinute; failure++)
        {
            Assert.False(throttle.Refuses(Caller));
            throttle.Failed(Caller);
        }

        Assert.True(throttle.Refuses(Caller));
        Assert.False(throttle.Refuses(IPAddress.Parse("203.0.113.8")));

        clock.Now += TimeSpan.FromSeconds(59);
        Assert.True(throttle.Refuses(Caller));

        clock.Now += TimeSpan.FromSeconds(1);
        Assert.False(throttle.Refuses(Caller));
    }

    [Fact]
    public void Failures_spread_past_the_minute_are_never_refused()
    {
        var clock = new Clock();
        var throttle = new LoginThrottle(clock);

        for (var failure = 0; failure < LoginThrottle.FailuresPerMinute * 3; failure++)
        {
            Assert.False(throttle.Refuses(Caller));
            throttle.Failed(Caller);
            clock.Now += TimeSpan.FromSeconds(15);
        }
    }
}
