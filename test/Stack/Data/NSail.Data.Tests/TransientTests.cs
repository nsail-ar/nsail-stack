// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace NSail.Data.Tests;

/// <summary>Which failures a restart produces, and how long the work they cut waits before it
/// runs again.</summary>
public sealed class TransientTests
{
    [Theory]
    [InlineData(PostgresErrorCodes.AdminShutdown)]
    [InlineData(PostgresErrorCodes.CrashShutdown)]
    [InlineData(PostgresErrorCodes.CannotConnectNow)]
    public void A_restart_s_sql_state_is_transient(string sqlState)
    {
        Assert.True(Transient.Is(Refused(sqlState)));
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.InvalidCatalogName)]
    [InlineData(PostgresErrorCodes.InvalidPassword)]
    [InlineData(PostgresErrorCodes.InvalidAuthorizationSpecification)]
    public void A_refusal_no_second_try_changes_is_not(string sqlState)
    {
        Assert.False(Transient.Is(Refused(sqlState)));
    }

    [Fact]
    public void A_refused_or_reset_socket_is_transient()
    {
        Assert.True(Transient.Is(new NpgsqlException("Failed to connect", new SocketException((int)SocketError.ConnectionRefused))));
        Assert.True(Transient.Is(new NpgsqlException("Exception while reading from stream", new EndOfStreamException())));
    }

    // EF and the runtime wrap what the server said; the cause is what answers.
    [Fact]
    public void A_wrapped_cause_answers()
    {
        Assert.True(Transient.Is(new DbUpdateException("save", Refused(PostgresErrorCodes.AdminShutdown))));
        Assert.True(Transient.Is(new InvalidOperationException("transient", Refused(PostgresErrorCodes.CannotConnectNow))));
    }

    [Fact]
    public void A_timeout_is_a_slow_server_and_not_transient()
    {
        Assert.False(Transient.Is(new NpgsqlException("Exception while reading from stream", new TimeoutException())));
    }

    [Fact]
    public void The_waits_are_bounded_seconds_and_then_none()
    {
        var failure = Refused(PostgresErrorCodes.CannotConnectNow);
        var waits = Enumerable.Range(1, 10).Select(attempt => Transient.RetryAfter(failure, attempt)).TakeWhile(wait => wait is not null).ToList();

        Assert.NotEmpty(waits);
        Assert.True(waits.Sum(wait => wait!.Value.TotalSeconds) < 10);
        Assert.Null(Transient.RetryAfter(Refused(PostgresErrorCodes.UniqueViolation), 1));
    }

    static PostgresException Refused(string sqlState)
    {
        return new PostgresException("refused", "FATAL", "FATAL", sqlState);
    }
}
