// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Npgsql;

namespace NSail.Data.Tests;

/// <summary>Locks that share a session, on a real Postgres: many held cost one connection, they
/// fence an <see cref="AdvisoryLock"/> of the same key, and a session the server ended costs
/// neither the next lock nor the release of the ones it held.</summary>
[Collection(nameof(AdvisoryLocksTests))]
public sealed class AdvisoryLocksTests : IAsyncLifetime
{
    readonly string _database = "nsail4562_" + Guid.NewGuid().ToString("N")[..12];

    string _open = null!;

    // A pool of one: a second connection would time out.
    string _capped = null!;

    public async Task InitializeAsync()
    {
        await Admin($"CREATE DATABASE \"{_database}\"");

        _open = ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database}");
        _capped = ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database};Maximum Pool Size=1;Timeout=2");
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearPool(new NpgsqlConnection(_open));
        NpgsqlConnection.ClearPool(new NpgsqlConnection(_capped));

        await Admin($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task Many_locks_held_together_ride_one_connection_and_fence_another_session()
    {
        var locks = new AdvisoryLocks();
        var held = new List<IAsyncDisposable>();

        foreach (var key in Enumerable.Range(0, 10).Select(index => "job" + index))
        {
            held.Add(Assert.IsAssignableFrom<IAsyncDisposable>(await locks.TryTake(_capped, key)));
        }

        Assert.Null(await AdvisoryLock.TryTake(_open, "job3"));
        Assert.Null(await new AdvisoryLocks().TryTake(_open, "job3"));

        foreach (var lease in held)
        {
            await lease.DisposeAsync();
        }

        await using var freed = await AdvisoryLock.TryTake(_open, "job3");

        Assert.NotNull(freed);
    }

    [Fact]
    public async Task A_session_the_server_ended_while_holding_costs_neither_the_next_lock_nor_a_release()
    {
        var locks = new AdvisoryLocks();
        var first = Assert.IsAssignableFrom<IAsyncDisposable>(await locks.TryTake(_capped, "first"));

        await Terminate();

        await using (var second = await locks.TryTake(_capped, "second"))
        {
            Assert.NotNull(second);
        }

        await first.DisposeAsync();

        await using var again = await AdvisoryLock.TryTake(_open, "first");

        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_connection_dropped_while_two_locks_are_held_is_logged_naming_both_holders()
    {
        var log = new LockLog();
        var locks = new AdvisoryLocks(log);
        var first = Assert.IsAssignableFrom<IAsyncDisposable>(await locks.TryTake(_capped, "alpha"));
        var second = Assert.IsAssignableFrom<IAsyncDisposable>(await locks.TryTake(_capped, "beta"));

        await Terminate();

        await using (var third = await locks.TryTake(_capped, "gamma"))
        {
            Assert.NotNull(third);
        }

        await first.DisposeAsync();
        await second.DisposeAsync();

        var warning = Assert.Single(log.Warnings);

        Assert.Contains("alpha", warning);
        Assert.Contains("beta", warning);
        Assert.DoesNotContain("gamma", warning);
    }

    sealed class LockLog : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    async Task Terminate()
    {
        await Admin($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_database}'");

        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM pg_stat_activity WHERE datname = '{_database}'", admin);

        while ((long)(await count.ExecuteScalarAsync())! > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    static async Task Admin(string statement)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(statement, admin);

        await command.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition(nameof(AdvisoryLocksTests), DisableParallelization = true)]
public sealed class AdvisoryLocksCollection
{
}
