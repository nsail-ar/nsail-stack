// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NSail.Background;

static class Abandonment
{
    // The scope is what the abandoned work still resolves from and holds a DbContext of, so it
    // is disposed when that work ends, not under it, and so is the lock that fences the pass; the
    // work's fault is observed there too. Work is abandoned when it outlives its budget or the
    // host's stop.
    internal static async ValueTask Release(AsyncServiceScope? scope, Task? abandoned, IAsyncDisposable? held, ILogger logger, string work, string? tenant)
    {
        if (scope is not { } owned)
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }

            return;
        }

        if (abandoned is null)
        {
            await Dispose(owned, held).ConfigureAwait(false);

            return;
        }

        _ = Observe(owned, abandoned, held, logger, work, tenant);
    }

    // Nobody awaits the abandoned work, so its fault and the release's are logged here or never.
    static async Task Observe(AsyncServiceScope scope, Task abandoned, IAsyncDisposable? held, ILogger logger, string work, string? tenant)
    {
        try
        {
            await abandoned.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Log(logger, exception, false, work, tenant);
        }

        try
        {
            await Dispose(scope, held).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Log(logger, exception, true, work, tenant);
        }
    }

    // A logger that throws must not skip the release below it or leave this task unobserved.
    static void Log(ILogger logger, Exception exception, bool release, string work, string? tenant)
    {
        try
        {
            if (release)
            {
                logger.LogError(exception, "{Work} for tenant {Tenant} could not release its scope or lock after it was abandoned.", work, tenant ?? "-");
            }
            else
            {
                logger.LogError(exception, "{Work} for tenant {Tenant} failed after it was abandoned.", work, tenant ?? "-");
            }
        }
        catch (Exception)
        {
        }
    }

    // The lock is freed even when the scope faults on dispose: it rides a connection apart from it.
    static async ValueTask Dispose(AsyncServiceScope scope, IAsyncDisposable? held)
    {
        try
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
