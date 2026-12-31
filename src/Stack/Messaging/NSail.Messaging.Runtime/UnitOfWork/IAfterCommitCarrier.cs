// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Messaging.Runtime.UnitOfWork;

/// <summary>Carries a fact of the flow that registers work on <see cref="AfterCommit"/> to the
/// drain, which runs outside every interceptor. Called while the work is being registered; the
/// work it returns is what the drain runs. The rest of the registering flow — the unit of work,
/// the publish — stays behind on purpose: with it, the work would join an operation that already
/// closed or pass the gate as a reaction.</summary>
public interface IAfterCommitCarrier
{
    Func<Task> Carry(Func<Task> work);
}
