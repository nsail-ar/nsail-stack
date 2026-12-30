// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging.Runtime.UnitOfWork;

namespace NSail.Security;

sealed class VerdictCarrier : IAfterCommitCarrier
{
    public Func<Task> Carry(Func<Task> work)
    {
        return AmbientAuthorization.InForce is { } verdict
            ? () => AmbientAuthorization.Registered(verdict, work)
            : work;
    }
}
