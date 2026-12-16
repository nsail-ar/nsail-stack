// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Data.Common;
using System.Net.Sockets;
using Npgsql;

namespace NSail.Data;

/// <summary>The Postgres failures a restart, a failover or a cell move produce, and the bounded
/// wait before the work they cut runs again. What runs again is always a whole unit — an open,
/// an operation whose handler had not started, a job's pass — never the half of one a failure
/// left behind.</summary>
public static class Transient
{
    // Seconds in total, not minutes: a restart under the cell takes one to three, and a server
    // still gone past the last wait is down, which the caller is told.
    static readonly TimeSpan[] Waits =
    [
        TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
    ];

    /// <summary>Whether <paramref name="exception"/>, or a cause it wraps, says the server ended
    /// the session (<c>57P01</c>, <c>57P02</c>), is starting up (<c>57P03</c>), refused or reset
    /// the connection, or is what Npgsql calls transient. A timeout is none of them: it is a slow
    /// server, and running the work again multiplies the wait.</summary>
    public static bool Is(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is TimeoutException)
            {
                return false;
            }
        }

        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case PostgresException postgres when postgres.SqlState is PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown or PostgresErrorCodes.CannotConnectNow:
                    return true;
                case NpgsqlException { IsTransient: true }:
                    return true;
                case NpgsqlException { InnerException: IOException or SocketException }:
                    return true;
            }
        }

        return false;
    }

    /// <summary>How long to wait before running the unit again after its attempt number
    /// <paramref name="attempt"/> (from 1) ended in <paramref name="failure"/>, or null where it
    /// must not run again: the failure is not transient, or the waits are spent.</summary>
    public static TimeSpan? RetryAfter(Exception failure, int attempt)
    {
        ArgumentNullException.ThrowIfNull(failure);

        if (attempt < 1 || attempt > Waits.Length || !Is(failure))
        {
            return null;
        }

        return Waits[attempt - 1];
    }

    /// <summary>Opens <paramref name="connection"/>, waiting out a server that refuses it for a
    /// transient reason. Always safe: nothing of the caller's has run on a connection not open.</summary>
    public static async Task Open(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                return;
            }
            catch (Exception failure) when (RetryAfter(failure, attempt) is { } wait && !cancellationToken.IsCancellationRequested)
            {
                await connection.CloseAsync().ConfigureAwait(false);
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The synchronous twin of <see cref="Open(DbConnection, CancellationToken)"/>, for
    /// EF's synchronous paths.</summary>
    public static void Open(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                connection.Open();

                return;
            }
            catch (Exception failure) when (RetryAfter(failure, attempt) is { } wait)
            {
                connection.Close();
                Thread.Sleep(wait);
            }
        }
    }
}
