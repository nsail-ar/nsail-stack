// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using Npgsql;

namespace NSail.Data;

/// <summary>Session-level Postgres advisory locks that share one connection per connection string
/// while any of them is held, so holding many costs one pooled connection and not one each. The
/// keys are <see cref="AdvisoryLock"/>'s, so the two fence each other across processes. A session
/// holds its locks reentrantly, so an instance fences nothing within itself: ask one instance for
/// a key it already holds and it answers the lock again.</summary>
public sealed class AdvisoryLocks
{
    readonly Dictionary<string, Session> _sessions = [];
    readonly ILogger? _logger;

    public AdvisoryLocks(ILogger? logger = null)
    {
        _logger = logger;
    }

    /// <summary>Takes the lock on <paramref name="key"/>, or answers null where another session
    /// holds it. Disposing the answer frees the lock, and the last one held frees the
    /// connection.</summary>
    public async Task<IAsyncDisposable?> TryTake(string connectionString, string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var lockKey = AdvisoryLock.KeyOf(key);
        var session = Join(connectionString);

        try
        {
            await session.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (await session.TryLock(connectionString, lockKey, key, again: true, cancellationToken).ConfigureAwait(false) is { } connection)
                {
                    return new Held(this, session, connection, lockKey, key);
                }
            }
            finally
            {
                session.Gate.Release();
            }
        }
        catch
        {
            await Leave(session).ConfigureAwait(false);

            throw;
        }

        await Leave(session).ConfigureAwait(false);

        return null;
    }

    // Counted before the connection is asked for, so a session another holder is about to leave
    // is not closed under this one.
    Session Join(string connectionString)
    {
        lock (_sessions)
        {
            if (!_sessions.TryGetValue(connectionString, out var session))
            {
                session = new Session(connectionString, _logger);
                _sessions.Add(connectionString, session);
            }

            session.Holders++;

            return session;
        }
    }

    async ValueTask Leave(Session session)
    {
        lock (_sessions)
        {
            if (--session.Holders > 0)
            {
                return;
            }

            _sessions.Remove(session.ConnectionString);
        }

        await session.Close().ConfigureAwait(false);
    }

    sealed class Session
    {
        readonly ILogger? _logger;

        // The keys the current connection carries, by name: what its loss would release.
        readonly List<string> _held = [];

        NpgsqlConnection? _connection;

        public Session(string connectionString, ILogger? logger)
        {
            ConnectionString = connectionString;
            _logger = logger;
        }

        public string ConnectionString { get; }

        // One command at a time: a connection is not safe to share between concurrent commands.
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public int Holders { get; set; }

        // Answers the connection the lock was taken on, or null where another session holds it.
        // A session the server ended (a restart, a terminate) is opened again and asked once
        // more, as AdvisoryLock does; any other failure is the caller's to report.
        public async Task<NpgsqlConnection?> TryLock(string connectionString, long key, string name, bool again, CancellationToken cancellationToken)
        {
            var connection = await Open(connectionString, cancellationToken).ConfigureAwait(false);

            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);

                command.Parameters.AddWithValue("key", key);

                if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                {
                    return null;
                }

                _held.Add(name);

                return connection;
            }
            catch (Exception exception) when (again && AdvisoryLock.Ended(exception))
            {
                await Drop(connection).ConfigureAwait(false);

                return await TryLock(connectionString, key, name, again: false, cancellationToken).ConfigureAwait(false);
            }
        }

        // Freed on the connection it was taken on. One the session lost with its connection is
        // already free: a session's end is what frees its locks.
        public async ValueTask Unlock(NpgsqlConnection connection, long key, string name)
        {
            await Gate.WaitAsync().ConfigureAwait(false);

            try
            {
                if (!ReferenceEquals(connection, _connection))
                {
                    return;
                }

                _held.Remove(name);

                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);

                command.Parameters.AddWithValue("key", key);

                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                await Drop(connection).ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        }

        public async ValueTask Close()
        {
            if (_connection is { } connection)
            {
                await Drop(connection).ConfigureAwait(false);
            }
        }

        async Task<NpgsqlConnection> Open(string connectionString, CancellationToken cancellationToken)
        {
            if (_connection is { State: System.Data.ConnectionState.Open } open)
            {
                return open;
            }

            if (_connection is { } broken)
            {
                await Drop(broken).ConfigureAwait(false);
            }

            var connection = new NpgsqlConnection(connectionString);

            try
            {
                await Transient.Open(connection, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);

                throw;
            }

            _connection = connection;

            return connection;
        }

        async ValueTask Drop(NpgsqlConnection connection)
        {
            if (ReferenceEquals(connection, _connection))
            {
                _connection = null;

                if (_held.Count > 0)
                {
                    _logger?.LogWarning(
                        "An advisory-lock connection was dropped while carrying {Count} lock(s) that the server released with it, so their passes no longer hold them: {Holders}.",
                        _held.Count,
                        string.Join(", ", _held));

                    _held.Clear();
                }
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    sealed class Held : IAsyncDisposable
    {
        readonly AdvisoryLocks _owner;
        readonly Session _session;
        readonly NpgsqlConnection _connection;
        readonly long _key;
        readonly string _name;

        int _released;

        public Held(AdvisoryLocks owner, Session session, NpgsqlConnection connection, long key, string name)
        {
            _name = name;
            _owner = owner;
            _session = session;
            _connection = connection;
            _key = key;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 1)
            {
                return;
            }

            try
            {
                await _session.Unlock(_connection, _key, _name).ConfigureAwait(false);
            }
            finally
            {
                await _owner.Leave(_session).ConfigureAwait(false);
            }
        }
    }
}
