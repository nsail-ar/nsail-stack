// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSail.Messaging;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Sending;

namespace NSail.Data.Tests;

/// <summary>A real deadlock (<c>40P01</c>) inside a handler that already called another system:
/// the losing operation rolls back and the failure reaches its caller, so the system it called
/// hears from it once.</summary>
public sealed class DeadlockTests : IAsyncLifetime
{
    static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    readonly string _database = "nsail5642_" + Guid.NewGuid().ToString("N")[..12];

    ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        await Execute("postgres", $"CREATE DATABASE \"{_database}\"");
        await Execute(_database, "CREATE TABLE accounts (id int PRIMARY KEY, balance int NOT NULL); INSERT INTO accounts VALUES (1, 0), (2, 0)");

        var services = new ServiceCollection();

        services.AddDbContext<AccountsDbContext>(options => options
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database}")));
        services.AddScoped<DbContext>(provider => provider.GetRequiredService<AccountsDbContext>());
        services.AddUnitOfWork();
        services.AddMessaging();
        services.AddSingleton<Vendor>();
        services.AddSingleton<Crossing>();
        services.AddScoped<ISender<Transfer>, InProcessSender<Transfer>>();
        services.AddScoped<IHandler<Transfer>, TransferHandler>();

        _provider = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();

        NpgsqlConnection.ClearAllPools();

        await Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task A_handler_that_deadlocks_after_calling_a_vendor_fails_to_its_caller_and_calls_it_once()
    {
        var first = Task.Run(() => Send(new Transfer { From = 1, To = 2 }));
        var second = Task.Run(() => Send(new Transfer { From = 2, To = 1 }));

        var failures = new[]
        {
            await Record.ExceptionAsync(() => first.WaitAsync(Bound)),
            await Record.ExceptionAsync(() => second.WaitAsync(Bound)),
        };

        var deadlock = Assert.IsType<PostgresException>(Assert.Single(failures, failure => failure is not null));

        Assert.Equal(PostgresErrorCodes.DeadlockDetected, deadlock.SqlState);
        Assert.Equal(1, _provider.GetRequiredService<Vendor>().Calls[1]);
        Assert.Equal(1, _provider.GetRequiredService<Vendor>().Calls[2]);

        // The winner's two writes stand and the loser's one was undone.
        Assert.Equal(2, await Balance());
    }

    async Task Send(Transfer transfer)
    {
        await using var scope = _provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<Mediator>().Send(transfer);
    }

    async Task<int> Balance()
    {
        await using var connection = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database};Pooling=false"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand("SELECT sum(balance)::int FROM accounts", connection);

        return (int)(await command.ExecuteScalarAsync())!;
    }

    static async Task Execute(string database, string statement)
    {
        await using var connection = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={database};Pooling=false"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(statement, connection);

        await command.ExecuteNonQueryAsync();
    }

    sealed record Transfer : IMessage
    {
        public int From { get; init; }

        public int To { get; init; }
    }

    // Another system each transfer calls before it writes: nothing a rollback reaches.
    sealed class Vendor
    {
        public ConcurrentDictionary<int, int> Calls { get; } = new();
    }

    // Each transfer locks its own row, then waits until the other holds its own: the second
    // writes then cross, and Postgres ends one of them with 40P01.
    sealed class Crossing
    {
        readonly ConcurrentDictionary<int, TaskCompletionSource> _locked = new();

        public async Task Meet(int mine, int theirs, CancellationToken cancellationToken)
        {
            Side(mine).TrySetResult();

            await Side(theirs).Task.WaitAsync(Bound, cancellationToken);
        }

        TaskCompletionSource Side(int account)
        {
            return _locked.GetOrAdd(account, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
    }

    sealed class TransferHandler : IHandler<Transfer>
    {
        readonly DbContext _db;
        readonly Vendor _vendor;
        readonly Crossing _crossing;

        public TransferHandler(DbContext db, Vendor vendor, Crossing crossing)
        {
            _db = db;
            _vendor = vendor;
            _crossing = crossing;
        }

        public async Task Handle(Transfer message, CancellationToken cancellationToken = default)
        {
            _vendor.Calls.AddOrUpdate(message.From, 1, (_, calls) => calls + 1);

            await _db.Database.ExecuteSqlAsync($"UPDATE accounts SET balance = balance + 1 WHERE id = {message.From}", cancellationToken);

            await _crossing.Meet(message.From, message.To, cancellationToken);

            await _db.Database.ExecuteSqlAsync($"UPDATE accounts SET balance = balance + 1 WHERE id = {message.To}", cancellationToken);
        }
    }

    sealed class AccountsDbContext : DbContext
    {
        public AccountsDbContext(DbContextOptions<AccountsDbContext> options)
            : base(options)
        {
        }
    }
}
