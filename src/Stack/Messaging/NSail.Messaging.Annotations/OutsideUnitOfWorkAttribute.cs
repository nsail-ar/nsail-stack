// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Messaging.Annotations;

/// <summary>An in-process send of this message opens no transaction: its handler runs on a
/// scope of its own whose <c>DbContext</c> holds a pooled connection only while a command runs,
/// and every send it makes is an operation of its own, as <c>Mediator.SendApart</c> makes one —
/// its own scope and transaction, committed where it returns. The session, the tenant and the
/// gate reach it, and its interceptors, DataAnnotations and <c>IValidator</c>s still run before
/// the handler.
///
/// <para>For a handler that spends its time waiting on another system (a model's API answering
/// over several turns) between reads and writes of its own: a transaction held across that wait
/// pins a connection "idle in transaction" for as long as the other system takes. What it gives
/// up is atomicity: each save it makes, and each send, stands on its own, and a failure later in
/// the handler undoes none of them. Never for steps that must stand or fall together.</para>
///
/// <para>Sent from inside another operation, it joins that operation as any send does: its
/// caller already holds the transaction. Its <c>AfterCommit</c> registrations run when its
/// handler returns and not when it throws.</para></summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class OutsideUnitOfWorkAttribute : Attribute
{
}
