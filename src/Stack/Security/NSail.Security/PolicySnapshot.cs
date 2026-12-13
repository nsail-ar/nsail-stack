// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Security;

/// <summary>The handlers a <see cref="SecurityManager"/> answers from: the stored set, what it
/// dropped, the implied handlers and every source indexed by message key. Immutable once built,
/// so scopes of one process share it for as long as the policies it was hydrated from stand.</summary>
public sealed class PolicySnapshot
{
    static readonly IReadOnlyList<PolicyHandler> None = [];

    readonly Dictionary<string, PolicyHandler[]> _byKey;

    internal PolicySnapshot(
        IReadOnlyList<PolicyHandler> all,
        IReadOnlyList<PolicyDrop> drops)
    {
        All = all;
        Drops = drops;
        _byKey = Index(all);
    }

    /// <summary>The stored rows this snapshot put in force with something excused.</summary>
    public IReadOnlyList<PolicyDrop> Drops { get; }

    internal IReadOnlyList<PolicyHandler> All { get; }

    internal IReadOnlyList<PolicyHandler> For(string key)
    {
        return _byKey.TryGetValue(key, out var handlers) ? handlers : None;
    }

    internal static Dictionary<string, PolicyHandler[]> Index(IEnumerable<PolicyHandler> handlers)
    {
        return handlers
            .GroupBy(handler => handler.MessageKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
    }
}
