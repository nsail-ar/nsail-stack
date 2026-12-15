// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging.Runtime.Sending;
using NSail.Telemetry.Browser;

namespace NSail.BaseServices.Wasm.Telemetry;

/// <summary>The errors this page has met and not yet reported. They leave in batches, so a
/// render loop that throws on every frame is one request and not a request per throw; what the
/// server will not take (its own ceiling, no network) is dropped after one retry, because a
/// queue that grows while the server is away is a second fault.</summary>
public sealed class BrowserErrorQueue : IDisposable
{
    public const int BatchSize = 10;

    const int Capacity = 50;

    static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    readonly IServiceScopeFactory _scopes;

    readonly Guid _session = Guid.NewGuid();

    readonly object _gate = new();

    readonly List<BrowserErrorModel> _pending = [];

    Timer? _timer;

    string _page = string.Empty;

    bool _retried;

    public BrowserErrorQueue(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
    }

    public void Add(BrowserErrorModel error)
    {
        ArgumentNullException.ThrowIfNull(error);

        lock (_gate)
        {
            if (_pending.Count >= Capacity)
            {
                _pending.RemoveAt(0);
            }

            _pending.Add(error);
            _timer ??= new Timer(_ => _ = Flush(), null, Delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Sends what is waiting, one batch at a time. A failed batch goes back to the head
    /// of the queue once.</summary>
    public async Task Flush()
    {
        List<BrowserErrorModel> batch;

        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            batch = _pending.Take(BatchSize).ToList();
            _pending.RemoveRange(0, batch.Count);
        }

        if (batch.Count == 0)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();

            var page = scope.ServiceProvider.GetService<NavigationManager>()?.Uri ?? _page;
            var sender = scope.ServiceProvider.GetRequiredService<ISender<ReportBrowserErrors>>();

            await sender.Send(new ReportBrowserErrors { Session = _session, Page = Clip(page), Errors = batch }, CancellationToken.None);

            _retried = false;
        }
        catch (Exception)
        {
            lock (_gate)
            {
                if (!_retried)
                {
                    _retried = true;
                    _pending.InsertRange(0, batch);
                    _timer ??= new Timer(_ => _ = Flush(), null, Retry, Timeout.InfiniteTimeSpan);

                    return;
                }

                _retried = false;
            }
        }

        lock (_gate)
        {
            if (_pending.Count > 0)
            {
                _timer ??= new Timer(_ => _ = Flush(), null, Delay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    // The page is cut to its path before it leaves: the message bounds it at 200 and the server
    // shapes it into a route, so the query is never worth the bytes.
    static string Clip(string page)
    {
        var cut = page.IndexOfAny(['?', '#']);
        var path = cut >= 0 ? page[..cut] : page;

        return path.Length > 200 ? path[..200] : path;
    }
}
