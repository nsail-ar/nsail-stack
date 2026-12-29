// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace NSail.Data;

/// <summary>How <see cref="TransactionLocks"/> holds a row: <c>FOR UPDATE</c> or
/// <c>FOR SHARE</c>.</summary>
public enum RowLockMode
{
    /// <summary>One holder at a time; it waits for shared holders, and they for it.</summary>
    Exclusive,

    /// <summary>Shared holders proceed together and an exclusive one waits for them all.</summary>
    Shared,
}

/// <summary>Pessimistic locks taken inside the context's current transaction and held until it
/// commits or rolls back, never released by hand. Distinct from <see cref="AdvisoryLock"/> and
/// <see cref="AdvisoryLocks"/>, which belong to a session and outlive a transaction.</summary>
public static class TransactionLocks
{
    /// <summary>Locks the <typeparamref name="TEntity"/> row with primary key <paramref name="id"/>.</summary>
    public static Task LockRowAsync<TEntity>(this DbContext db, Guid id, RowLockMode mode = RowLockMode.Exclusive, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        return db.LockRowsAsync<TEntity>([id], mode, cancellationToken);
    }

    /// <summary>Locks the <typeparamref name="TEntity"/> rows with these primary keys, in one
    /// statement and in key order, so overlapping sets never deadlock.</summary>
    public static Task LockRowsAsync<TEntity>(this DbContext db, IEnumerable<Guid> ids, RowLockMode mode = RowLockMode.Exclusive, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(db);

        var entity = EntityOf<TEntity>(db);
        var key = entity.FindPrimaryKey();

        if (key is not { Properties: [{ } property] } || property.ClrType != typeof(Guid))
        {
            throw new InvalidOperationException($"{typeof(TEntity).Name} has no single Guid primary key; lock it by a property instead.");
        }

        return Lock(db, entity, property, ids.Cast<object>(), mode, cancellationToken);
    }

    /// <summary>Locks the <typeparamref name="TEntity"/> rows whose <paramref name="key"/> is one of
    /// <paramref name="values"/>, in one statement and in that column's order.</summary>
    public static Task LockRowsAsync<TEntity, TKey>(this DbContext db, Expression<Func<TEntity, TKey>> key, IEnumerable<TKey> values, RowLockMode mode = RowLockMode.Exclusive, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(key);

        var entity = EntityOf<TEntity>(db);

        if (key.Body is not MemberExpression { Expression: ParameterExpression } member
            || entity.FindProperty(member.Member.Name) is not { } property)
        {
            throw new ArgumentException($"{key} is not a mapped property of {typeof(TEntity).Name}.", nameof(key));
        }

        return Lock(db, entity, property, values.Cast<object>(), mode, cancellationToken);
    }

    /// <summary>Takes the transaction's advisory lock on <paramref name="key"/>: the lock
    /// <c>pg_advisory_xact_lock(hashtextextended(key, 0))</c> takes.</summary>
    public static Task LockKeyAsync(this DbContext db, string key, CancellationToken cancellationToken = default)
    {
        return db.LockKeysAsync([key], cancellationToken);
    }

    /// <summary>Takes the transaction's advisory locks on <paramref name="keys"/>, in one statement
    /// and in hash order, so overlapping sets never deadlock.</summary>
    public static async Task LockKeysAsync(this DbContext db, IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);

        var texts = keys.ToArray();

        foreach (var text in texts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text, nameof(keys));
        }

        RequireTransaction(db);

        if (texts.Length == 0)
        {
            return;
        }

        // A volatile function in the select list runs after the ORDER BY, so the locks are taken
        // in hash order.
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(k) FROM (SELECT DISTINCT hashtextextended(t, 0) AS k FROM unnest(@keys) AS t) AS held ORDER BY k",
            [new NpgsqlParameter("keys", texts)],
            cancellationToken).ConfigureAwait(false);
    }

    static IEntityType EntityOf<TEntity>(DbContext db)
    {
        return db.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not an entity of {db.GetType().Name}.");
    }

    static async Task Lock(DbContext db, IEntityType entity, IProperty property, IEnumerable<object> values, RowLockMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);

        RequireTransaction(db);

        var table = entity.GetTableName()
            ?? throw new InvalidOperationException($"{entity.ClrType.Name} is not mapped to a table.");
        var schema = entity.GetSchema();
        var column = property.GetColumnName(StoreObjectIdentifier.Table(table, schema))
            ?? throw new InvalidOperationException($"{entity.ClrType.Name}.{property.Name} has no column in {table}.");

        var converter = property.GetTypeMapping().Converter;
        var provided = values.Select(value => converter is null ? value : converter.ConvertToProvider(value)).Distinct().ToList();

        if (provided.Count == 0)
        {
            return;
        }

        var array = Array.CreateInstance(converter?.ProviderClrType ?? property.ClrType, provided.Count);

        for (var i = 0; i < provided.Count; i++)
        {
            array.SetValue(provided[i], i);
        }

        var sql = db.GetService<ISqlGenerationHelper>();
        var quoted = sql.DelimitIdentifier(column);
        var clause = mode == RowLockMode.Shared ? "FOR SHARE" : "FOR UPDATE";

        // Identifiers from the model, values as a parameter. ORDER BY makes the rows lock in one
        // order whatever order the caller named them in.
        var statement = $"SELECT 1 FROM {sql.DelimitIdentifier(table, schema)} WHERE {quoted} = ANY(@values) ORDER BY {quoted} {clause}";

        await db.Database.ExecuteSqlRawAsync(
            statement,
            [new NpgsqlParameter("values", array)],
            cancellationToken).ConfigureAwait(false);
    }

    // Outside a transaction the statement's own commit would free the lock as it is taken.
    static void RequireTransaction(DbContext db)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A transaction lock is taken inside a transaction: the send's unit of work, or one the caller opened.");
        }
    }
}
