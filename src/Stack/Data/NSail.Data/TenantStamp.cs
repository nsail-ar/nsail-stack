// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NSail.Data;

// The write half of the wall, and it sits where the unit of work already sits rather than in a
// handler: every save in the process passes here, and a rule a handler has to remember is a rule
// that is one new handler away from being forgotten.
//
// The tenant comes from the CONTEXT — the same answer the query filter reads, so a row is never
// written under one tenant and read under another. Nothing a caller sent is consulted, and there
// is nothing it could have sent: the column is a shadow property, so no message, no entity and
// no payload can name it. That is the difference between a wall and a suggestion.
sealed class TenantStamp : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);

        Stamp(eventData.Context);

        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);

        Stamp(eventData.Context);

        return ValueTask.FromResult(result);
    }

    static void Stamp(DbContext? context)
    {
        if (context is not ITenanted tenanted)
        {
            return;
        }

        var tenant = TenantColumn.Of(tenanted);

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)
                || entry.Metadata.FindProperty(TenantColumn.Name) is null)
            {
                continue;
            }

            // The install's own rows are nobody's and nothing stamps them (IInstallScoped) — asked
            // by the marker rather than by the column's absence, because one such entity names the
            // tenant it is ABOUT in a column of its own: TenantState, the row whoever operates the
            // fleet writes. Stamped from the scope, that row would be rewritten to whichever tenant
            // happened to be reading it.
            if (typeof(IInstallScoped).IsAssignableFrom(entry.Metadata.ClrType))
            {
                continue;
            }

            // The read half answers "nothing" by comparing against NULL; the write half cannot.
            // An insert has to carry some value and every value here would be somebody's:
            // stamping the install's key would hide the row from every tenant AND show it to
            // every unresolved scope. An UPDATE or DELETE carries no tenant filter, so with no
            // tenant to judge it by it would reach any tenant's row, with only row security —
            // which an install may run without — behind it. Every such save is refused, loudly,
            // at the seam.
            if (tenant is not { } own)
            {
                throw Unresolved(entry);
            }

            // A row's tenant never moves. An UPDATE carries no tenant filter, so a detached entity
            // handed to Update (its shadow column at the default) or a column set by hand would
            // rewrite the row under another tenant, or reach a known id in one. Judged by value: a
            // column marked modified at the resolved tenant's own value rewrites the same value, and
            // the queue's retry and the mapper's concurrency carrier both rely on marking it.
            if (entry.State == EntityState.Modified)
            {
                if (!Equals(entry.Property(TenantColumn.Name).CurrentValue, own))
                {
                    throw new InvalidOperationException(
                        $"Updating a {entry.Metadata.DisplayName()} would carry a tenant other than the resolved one. A row's tenant is fixed when it is added and the stamp owns it; load the row under its tenant and change its fields instead of handing a detached entity to Update.");
                }

                continue;
            }

            // A DELETE carries no tenant filter either, so a stub with a known id (its shadow
            // column at the install's key) or an entry set to Deleted by hand would remove another
            // tenant's row. Judged by value, as an update is: a row loaded under the resolved
            // tenant carries it.
            if (entry.State == EntityState.Deleted)
            {
                if (!Equals(entry.Property(TenantColumn.Name).CurrentValue, own))
                {
                    throw new InvalidOperationException(
                        $"Deleting a {entry.Metadata.DisplayName()} would carry a tenant other than the resolved one. Load the row under its tenant and remove it instead of removing an entity that was never loaded.");
                }

                continue;
            }

            entry.Property(TenantColumn.Name).CurrentValue = own;
        }
    }

    static InvalidOperationException Unresolved(EntityEntry entry)
    {
        var verb = entry.State switch
        {
            EntityState.Modified => "Updating a",
            EntityState.Deleted => "Deleting a",
            _ => "Saving a new",
        };

        return new InvalidOperationException(
            $"{verb} {entry.Metadata.DisplayName()} under a scope that resolved no tenant, in a mode whose rows belong to one. Work that runs outside a request says whose it is: a background job declares IBackgroundJob.Tenancy = Tenant and the runner gives it one pass per tenant on the roster, each with that tenant entered (ResolvedTenancyProvider.Enter). Work that is the install's own touches no tenant-scoped entity.");
    }
}
