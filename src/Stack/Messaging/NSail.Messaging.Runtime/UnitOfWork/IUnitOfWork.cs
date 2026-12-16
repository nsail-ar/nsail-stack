// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Messaging.Runtime.UnitOfWork;

/// <summary>A store that can carry one in-process send — the outermost one and every send
/// nested inside it — as a single transaction. The runtime resolves every registered
/// implementation from the send's own scope, opens them before the handler runs, commits them
/// when the outermost handler returns and rolls them back when anything escapes it. A host
/// with no store registered (a client, a Wasm host) simply has nothing to enlist.</summary>
public interface IUnitOfWork
{
    Task Begin(CancellationToken cancellationToken);

    /// <summary>Takes no token: it runs once the handler has returned, and the operation commits
    /// whatever the caller's token says by then. Cancellation abandons only work not yet done,
    /// and a commit cancelled in flight would leave its outcome in doubt.</summary>
    Task Commit();

    /// <summary>Takes no token on purpose: undoing is what has to happen when the operation was
    /// already cancelled, so cancellation must not be able to skip it.</summary>
    Task Rollback();

    /// <summary>How long to wait before the operation runs again on a fresh scope and transaction
    /// after its attempt number <paramref name="attempt"/> (from 1) failed with
    /// <paramref name="failure"/> while the unit began, or null where it must not. A store answers
    /// for its own transient failures (a server restarting under it); a failure no store claims
    /// reaches the caller. Asked only before the handler starts: past that point the handler may
    /// have called another system no rollback undoes, so a failure there, and a failed commit,
    /// reach the caller.</summary>
    TimeSpan? RetryAfter(Exception failure, int attempt)
    {
        return null;
    }
}
