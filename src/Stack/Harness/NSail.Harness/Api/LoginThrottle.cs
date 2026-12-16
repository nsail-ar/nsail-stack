// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Net;

namespace NSail.Harness.Api;

// The /login form's ceiling: an address that fails FailuresPerMinute times is refused, right token or
// not, until its minute passes, so the control token cannot be guessed at the speed of the network.
public sealed class LoginThrottle(TimeProvider clock)
{
    public const int FailuresPerMinute = 5;

    static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    // Addresses that stopped failing are swept once this many are held, so a spray of addresses
    // costs a sweep, not memory.
    const int Sweep = 1024;

    readonly ConcurrentDictionary<string, (DateTimeOffset Since, int Failures)> _failures = new();

    public bool Refuses(IPAddress? address)
    {
        return _failures.TryGetValue(Key(address), out var held) && clock.GetUtcNow() - held.Since < Window && held.Failures >= FailuresPerMinute;
    }

    public void Failed(IPAddress? address)
    {
        var now = clock.GetUtcNow();
        if (_failures.Count >= Sweep)
        {
            foreach (var stale in _failures.Where(f => now - f.Value.Since >= Window)) _failures.TryRemove(stale);
        }
        _failures.AddOrUpdate(Key(address), _ => (now, 1), (_, held) => now - held.Since >= Window ? (now, 1) : (held.Since, held.Failures + 1));
    }

    static string Key(IPAddress? address)
    {
        return address?.ToString() ?? string.Empty;
    }
}
