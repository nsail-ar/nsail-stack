// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Security;

/// <summary>What code alone decides, built once per process: the factory map, the hydrated
/// built-in handlers and the snapshot with nothing stored. None of it can differ between the
/// scoped managers that read it.</summary>
public sealed class BuiltInHandlers
{
    readonly object _gate = new();
    Baseline? _baseline;

    internal Baseline Get(Func<Baseline> build)
    {
        lock (_gate)
        {
            return _baseline ??= build();
        }
    }

    internal sealed record Baseline(
        Dictionary<Type, PolicyHandlerFactory> Factories,
        IReadOnlyList<PolicyHandler> BuiltIn,
        PolicySnapshot Snapshot);
}
