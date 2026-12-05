// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NSail.Data;

// Every connection EF opens rides a server that refuses it for a moment (a restart's 57P03, a
// refused socket): the open is made here, through Transient, and EF's own is suppressed. EF still
// raises the opened hook after a suppressed open, so TenantSession writes the tenant on it.
sealed class TransientOpen : DbConnectionInterceptor
{
    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        if (result.IsSuppressed)
        {
            return result;
        }

        Transient.Open(connection);

        return InterceptionResult.Suppress();
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (result.IsSuppressed)
        {
            return result;
        }

        await Transient.Open(connection, cancellationToken).ConfigureAwait(false);

        return InterceptionResult.Suppress();
    }
}
