// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using NSail.Problems;

namespace NSail.Data;

static class Concurrency
{
    // The tree's own spelling of the audit timestamp. It is looked up by name rather than by a
    // second interface because an entity opts into being versioned, not into being narrated:
    // the token is what refuses the save, and a row with nothing to say about when it changed
    // still refuses it. Nothing in the model records a "who" yet — when a column does, it joins
    // here and the refusal starts naming a person too.
    const string ModifiedAt = "UpdatedAt";

    public static async Task<Problem> Describe(
        DbUpdateConcurrencyException exception,
        CancellationToken cancellationToken)
    {
        var entry = exception.Entries.Count > 0 ? exception.Entries[0] : null;

        if (entry is null)
        {
            return BusinessProblem.Conflict("Common.Resource");
        }

        return BusinessProblem.Conflict(
            entry.Metadata.ClrType,
            await ReadModifiedAt(entry, cancellationToken).ConfigureAwait(false));
    }

    // The primary key is not a natural key: a row id that collides is a bug in whoever chose it,
    // and answering it AlreadyExists would let a caller that skips "already there" swallow it.
    public static bool IsNaturalKey(DbUpdateException exception)
    {
        var constraint = Read(exception.InnerException, "ConstraintName");
        var key = exception.Entries.Count > 0 ? exception.Entries[0].Metadata.FindPrimaryKey() : null;

        return key is null || constraint is null || key.GetName() != constraint;
    }

    // The entity is the failing entry's, else a generic resource. The value is what the user
    // typed: the failing index's or alternate key's scalar properties read off the entry, never
    // the tenant, organization or foreign-key columns, never the driver's text (it leads with
    // the tenant's id, and is absent unless the connection asks for error detail). The
    // provider's constraint name is read by reflection for the reason ConcurrentNumbering is:
    // the Stack stays provider-agnostic.
    public static Problem DescribeDuplicate(DbUpdateException exception)
    {
        var inner = exception.InnerException;
        var entry = exception.Entries.Count > 0 ? exception.Entries[0] : null;

        if (entry is null)
        {
            return BusinessProblem.AlreadyExists("Common.Resource", "?");
        }

        var constraint = Read(inner, "ConstraintName");
        var columns = entry.Metadata.GetIndexes()
            .Where(candidate => candidate.GetDatabaseName() == constraint)
            .Select(candidate => candidate.Properties)
            .Concat(entry.Metadata.GetKeys()
                .Where(candidate => candidate.GetName() == constraint)
                .Select(candidate => candidate.Properties))
            .FirstOrDefault();
        var typed = columns?.OfType<IProperty>()
            .Where(property => property.Name is not (TenantColumn.Name or OrgFilter.Column)
                && !property.GetContainingForeignKeys().Any())
            .Select(property => entry.Property(property.Name).CurrentValue)
            .Where(value => value is not null)
            .ToArray();
        var value = typed is { Length: > 0 } ? string.Join(", ", typed) : "?";

        return BusinessProblem.AlreadyExists(entry.Metadata.ClrType, value);
    }

    static string? Read(Exception? exception, string property)
    {
        return exception?.GetType().GetProperty(property)?.GetValue(exception) as string;
    }

    // Read inside the send's own transaction, which is still usable: a version mismatch is not
    // a database error — the UPDATE ran and matched no row — so the row the other writer
    // committed is there to be asked when it happened.
    static async Task<DateTime?> ReadModifiedAt(EntityEntry entry, CancellationToken cancellationToken)
    {
        var property = entry.Metadata.FindProperty(ModifiedAt);

        if (property is null || property.ClrType != typeof(DateTime))
        {
            return null;
        }

        var stored = await entry.GetDatabaseValuesAsync(cancellationToken).ConfigureAwait(false);

        return stored?[property] as DateTime?;
    }
}
