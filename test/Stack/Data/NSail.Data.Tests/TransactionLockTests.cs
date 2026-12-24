// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace NSail.Data.Tests;

/// <summary>The row lock and the keyed lock meet a second transaction mid-flight on a real
/// Postgres: it waits while the first holds, and goes on when the first ends.</summary>
public sealed class TransactionLockTests : IAsyncLifetime
{
    static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    static readonly Guid Sale = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

    readonly string _database = "nsail6469_" + Guid.NewGuid().ToString("N")[..12];
    readonly List<IAsyncDisposable> _open = [];

    DbContextOptions<LocksDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        _options = new DbContextOptionsBuilder<LocksDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Database={_database}"))
            .Options;

        await using var db = new LocksDbContext(_options);

        await db.Database.EnsureCreatedAsync();

        db.Tills.AddRange(new Till { Id = A }, new Till { Id = B });
        db.Orders.Add(new Order { Id = Guid.NewGuid(), SaleId = Sale });

        await db.SaveChangesAsync();
    }

    // Dropped first: a failed test can leave a statement waiting on a lock, and only ending its
    // session frees the context that sent it.
    public async Task DisposeAsync()
    {
        await Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");

        foreach (var open in _open)
        {
            try
            {
                await open.DisposeAsync();
            }
            catch (Exception)
            {
                // Its session ended with the database.
            }
        }

        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_second_lock_on_a_row_waits_for_the_first_to_commit_and_then_reads_the_committed_row()
    {
        var (first, firstTx) = await Begin();
        var (second, secondTx) = await Begin();

        await first.LockRowAsync<Till>(A);
        await first.Database.ExecuteSqlAsync($"UPDATE money.tills SET balance = 5 WHERE id = {A}");

        var waiting = second.LockRowAsync<Till>(A);

        await Blocked(waiting);

        await firstTx.CommitAsync();
        await waiting.WaitAsync(Bound);

        Assert.Equal(5, await second.Tills.Where(till => till.Id == A).Select(till => till.Balance).SingleAsync());

        await secondTx.CommitAsync();
    }

    [Fact]
    public async Task Many_rows_lock_in_one_order_so_crossed_sets_never_deadlock()
    {
        var (first, firstTx) = await Begin();
        var (second, secondTx) = await Begin();

        await first.LockRowsAsync<Till>([B, A]);

        var waiting = second.LockRowsAsync<Till>([A, B]);

        await Blocked(waiting);

        await firstTx.CommitAsync();
        await waiting.WaitAsync(Bound);
        await secondTx.CommitAsync();

        async Task Cross(Guid[] ids)
        {
            await using var db = new LocksDbContext(_options);
            await using var transaction = await db.Database.BeginTransactionAsync();

            await db.LockRowsAsync<Till>(ids);

            foreach (var id in ids)
            {
                await db.Database.ExecuteSqlAsync($"UPDATE money.tills SET balance = balance + 1 WHERE id = {id}");
                await Task.Yield();
            }

            await transaction.CommitAsync();
        }

        for (var round = 0; round < 20; round++)
        {
            await Task.WhenAll(Task.Run(() => Cross([B, A])), Task.Run(() => Cross([A, B]))).WaitAsync(Bound);
        }

        await using var check = new LocksDbContext(_options);

        Assert.Equal(80, await check.Tills.SumAsync(till => till.Balance));
    }

    [Fact]
    public async Task Shared_holders_proceed_together_and_an_exclusive_one_waits_for_them_and_they_for_it()
    {
        var (one, oneTx) = await Begin();
        var (two, twoTx) = await Begin();
        var (writer, writerTx) = await Begin();

        await one.LockRowAsync<Till>(A, RowLockMode.Shared);
        await two.LockRowAsync<Till>(A, RowLockMode.Shared).WaitAsync(Bound);

        var exclusive = writer.LockRowAsync<Till>(A);

        await Blocked(exclusive);
        await oneTx.CommitAsync();
        await Blocked(exclusive);
        await twoTx.CommitAsync();
        await exclusive.WaitAsync(Bound);

        var (reader, readerTx) = await Begin();
        var shared = reader.LockRowAsync<Till>(A, RowLockMode.Shared);

        await Blocked(shared);
        await writerTx.RollbackAsync();
        await shared.WaitAsync(Bound);
        await readerTx.CommitAsync();
    }

    [Fact]
    public async Task Rows_held_by_a_property_other_than_the_key_lock_by_the_column_the_model_maps()
    {
        var (first, firstTx) = await Begin();
        var (second, secondTx) = await Begin();

        await first.LockRowsAsync<Order, Guid>(order => order.SaleId, [Sale]);

        var waiting = second.LockRowsAsync<Order, Guid>(order => order.SaleId, [Sale]);

        await Blocked(waiting);

        await firstTx.RollbackAsync();
        await waiting.WaitAsync(Bound);
        await secondTx.CommitAsync();
    }

    [Fact]
    public async Task Overlapping_key_sets_serialize_without_deadlock_and_free_at_commit_and_at_rollback()
    {
        var (first, firstTx) = await Begin();
        var (second, secondTx) = await Begin();

        await first.LockKeysAsync(["nsail:a", "nsail:b"]);

        var waiting = second.LockKeysAsync(["nsail:c", "nsail:b"]);

        await Blocked(waiting);

        await firstTx.CommitAsync();
        await waiting.WaitAsync(Bound);
        await secondTx.RollbackAsync();

        var (third, thirdTx) = await Begin();

        await third.LockKeysAsync(["nsail:a", "nsail:b", "nsail:c"]).WaitAsync(Bound);
        await thirdTx.CommitAsync();

        async Task Cross(string[] keys)
        {
            await using var db = new LocksDbContext(_options);
            await using var transaction = await db.Database.BeginTransactionAsync();

            await db.LockKeysAsync(keys);
            await Task.Yield();
            await transaction.CommitAsync();
        }

        for (var round = 0; round < 20; round++)
        {
            await Task.WhenAll(
                Task.Run(() => Cross(["nsail:a", "nsail:b", "nsail:c"])),
                Task.Run(() => Cross(["nsail:c", "nsail:b", "nsail:a"]))).WaitAsync(Bound);
        }
    }

    [Fact]
    public async Task A_key_held_by_the_helper_is_the_lock_a_raw_hashtextextended_statement_takes()
    {
        const string Key = "nsail:ops:address:optical/lumina";

        var (helper, helperTx) = await Begin();

        await helper.LockKeyAsync(Key);

        await using var raw = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Database={_database};Pooling=false"));

        await raw.OpenAsync();

        await using var rawTx = await raw.BeginTransactionAsync();
        await using var statement = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", raw, rawTx);

        statement.Parameters.AddWithValue("key", Key);

        var waiting = statement.ExecuteNonQueryAsync();

        await Blocked(waiting);

        await helperTx.CommitAsync();
        await waiting.WaitAsync(Bound);

        var (late, lateTx) = await Begin();
        var helperWaiting = late.LockKeyAsync(Key);

        await Blocked(helperWaiting);
        await rawTx.CommitAsync();
        await helperWaiting.WaitAsync(Bound);
        await lateTx.CommitAsync();
    }

    [Fact]
    public async Task A_lock_outside_a_transaction_is_refused_since_it_would_free_as_it_is_taken()
    {
        await using var db = new LocksDbContext(_options);

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.LockRowAsync<Till>(A));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.LockKeyAsync("nsail:a"));
    }

    async Task<(LocksDbContext Db, IDbContextTransaction Transaction)> Begin()
    {
        var db = new LocksDbContext(_options);

        _open.Add(db);

        var transaction = await db.Database.BeginTransactionAsync();

        _open.Insert(0, transaction);

        return (db, transaction);
    }

    // The server says the session waits on a lock, so the task's still being pending is the
    // lock's doing and not a slow start.
    async Task Blocked(Task waiting)
    {
        await using var connection = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Database={_database};Pooling=false"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            connection);

        var deadline = DateTime.UtcNow + Bound;

        while ((long)(await command.ExecuteScalarAsync())! == 0)
        {
            Assert.False(waiting.IsCompleted, "The lock was granted while another transaction held it.");
            Assert.True(DateTime.UtcNow < deadline, "No session ever waited on the lock.");

            await Task.Delay(20);
        }

        Assert.False(waiting.IsCompleted);
    }

    static async Task Execute(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(
            ConnectionStrings.Complete($"Host=localhost;Database={database};Pooling=false"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);

        await command.ExecuteNonQueryAsync();
    }

    sealed class Till
    {
        public Guid Id { get; set; }

        public int Balance { get; set; }
    }

    sealed class Order
    {
        public Guid Id { get; set; }

        public Guid SaleId { get; set; }
    }

    sealed class LocksDbContext : DbContext
    {
        public LocksDbContext(DbContextOptions<LocksDbContext> options)
            : base(options)
        {
        }

        public DbSet<Till> Tills => Set<Till>();

        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Till>(till =>
            {
                till.ToTable("tills", "money");
                till.Property(x => x.Id).HasColumnName("id");
                till.Property(x => x.Balance).HasColumnName("balance");
            });

            modelBuilder.Entity<Order>(order =>
            {
                order.ToTable("StorefrontOrders", "shop");
                order.Property(x => x.SaleId).HasColumnName("sale_ref");
            });
        }
    }
}
