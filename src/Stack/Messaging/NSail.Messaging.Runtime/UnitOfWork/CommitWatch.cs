// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Messaging.Runtime.UnitOfWork;

// Lets the outermost send's observer outlive the handler's return and learn how the COMMIT ended,
// which the handler chain cannot see. The first caller of a unit claims it — the outermost send's
// span opens before anything its handler publishes or sends — and a later one is refused. Internal:
// the span is the only consumer.
static class CommitWatch
{
    // True when the caller is the outermost in-process send and now owns settle: it is called once,
    // after the commit, with the commit's failure or null. It is never called when the handler
    // itself failed — the caller settles that case on its own.
    public static bool TryWatch(Action<Exception?> settle)
    {
        ArgumentNullException.ThrowIfNull(settle);

        return AmbientUnitOfWork.TryWatchCommit(settle);
    }
}
