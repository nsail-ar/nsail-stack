// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Npgsql;
using NSail.Data;
using Xunit;

namespace NSail.Testing;

// A fact whose case only a superuser can stage, reported skipped when the suites connect as a role
// that is not one (testing.md): a shared machine names such a role in PGUSER. A server that cannot
// be asked is not a reason to skip, so the case runs and fails on its own connect.
public sealed class SuperuserFactAttribute : FactAttribute
{
    static readonly Lazy<string?> Reason = new(Probe);

    public SuperuserFactAttribute()
    {
        Skip = Reason.Value;
    }

    static string? Probe()
    {
        try
        {
            using var connection = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

            connection.Open();

            using var command = new NpgsqlCommand("SELECT rolsuper FROM pg_roles WHERE rolname = current_user", connection);

            return command.ExecuteScalar() is true ? null : $"needs a superuser to stage, and {connection.UserName} is not one";
        }
        catch (NpgsqlException)
        {
            return null;
        }
    }
}
