// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;

namespace NSail.Telemetry;

/// <summary>How many browser errors one page load may report in a minute, and which categories a
/// browser may mint. The address-level ceiling on the message stops a flood from one place; this
/// one stops a page stuck in an error loop from filling the store, whatever number of addresses a
/// proxy shows it as, and caps the distinct logger categories the host will ever create.</summary>
public sealed class BrowserErrorBudget
{
    public const int PerMinute = 60;

    // A page load mints its own id, so the table is bounded by what is live in a minute; the
    // cap guards a caller minting ids to grow it.
    const int MaxSessions = 10_000;

    // A logger category lives as long as the host's LoggerFactory, which never evicts one; the
    // browser names its own, so the distinct names it may mint are capped.
    const int MaxCategories = 256;

    public const string OtherCategory = "Other";

    readonly ConcurrentDictionary<Guid, Window> _windows = new();

    readonly ConcurrentDictionary<string, bool> _categories = new();

    readonly TimeProvider _time;

    public BrowserErrorBudget(TimeProvider time)
    {
        _time = time;
    }

    public string Category(string category)
    {
        if (_categories.ContainsKey(category))
        {
            return category;
        }

        lock (_categories)
        {
            if (_categories.Count >= MaxCategories)
            {
                return OtherCategory;
            }

            _categories[category] = true;

            return category;
        }
    }

    public bool TrySpend(Guid session, int count)
    {
        var now = _time.GetUtcNow();

        if (_windows.Count >= MaxSessions)
        {
            Sweep(now);
        }

        if (_windows.Count >= MaxSessions && !_windows.ContainsKey(session))
        {
            return false;
        }

        var window = _windows.GetOrAdd(session, _ => new Window(now));

        lock (window)
        {
            if (now - window.Start >= TimeSpan.FromMinutes(1))
            {
                window.Start = now;
                window.Spent = 0;
            }

            if (window.Spent + count > PerMinute)
            {
                return false;
            }

            window.Spent += count;

            return true;
        }
    }

    void Sweep(DateTimeOffset now)
    {
        foreach (var (session, window) in _windows)
        {
            if (now - window.Start >= TimeSpan.FromMinutes(1))
            {
                _windows.TryRemove(session, out _);
            }
        }
    }

    sealed class Window
    {
        public Window(DateTimeOffset start)
        {
            Start = start;
        }

        public DateTimeOffset Start { get; set; }

        public int Spent { get; set; }
    }
}
