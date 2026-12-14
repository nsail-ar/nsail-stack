// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Messaging.Runtime.UnitOfWork;

/// <summary>Lets the outermost send's observer outlive the handler's return and learn how the
/// COMMIT ended, which the handler chain cannot see. Only the outermost send of a unit can
/// watch; a nested send joins that commit.</summary>
public static class CommitWatch
{
    /// <summary>True when the caller is the outermost in-process send and now owns
    /// <paramref name="settle"/>: it is called once, after the commit, with the commit's
    /// failure or null. It is never called when the handler itself failed — the caller
    /// settles that case on its own.</summary>
    public static bool TryWatch(Action<Exception?> settle)
    {
        ArgumentNullException.ThrowIfNull(settle);

        return AmbientUnitOfWork.TryWatchCommit(settle);
    }
}
