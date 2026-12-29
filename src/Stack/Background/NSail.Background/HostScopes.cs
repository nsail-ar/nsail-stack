// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;

namespace NSail.Background;

// A host disposed without a completed stop (a failed start, a timed-out shutdown) marks its root
// provider disposed before it cancels a runner's token, so the runner can still ask for a scope.
// That refusal is the host's end, not a failure of the work the scope was for: it ends the
// runner's loop as the stop would, and nothing after it runs, is logged or is counted.
static class HostScopes
{
    internal static AsyncServiceScope Create(IServiceScopeFactory scopes)
    {
        try
        {
            return scopes.CreateAsyncScope();
        }
        catch (ObjectDisposedException exception)
        {
            throw new HostDisposedException(exception);
        }
    }
}

sealed class HostDisposedException : OperationCanceledException
{
    public HostDisposedException(ObjectDisposedException disposed)
        : base("The host disposed its services; the runner stops.", disposed)
    {
    }
}
