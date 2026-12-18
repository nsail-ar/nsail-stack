// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Npgsql;

namespace NSail.Data.Tests;

[Collection(nameof(ProcessEnvironment))]
public sealed class ConnectionStringsTests
{
    [Fact]
    public void A_string_that_names_no_user_connects_as_PGUSER()
    {
        var completed = Complete("Host=localhost;Database=x", ("PGUSER", "nsail_suite"));

        Assert.Equal("nsail_suite", completed.Username);
    }

    [Fact]
    public void A_string_that_names_no_user_connects_as_postgres_when_PGUSER_is_unset()
    {
        var completed = Complete("Host=localhost;Database=x", ("PGUSER", null));

        Assert.Equal("postgres", completed.Username);
    }

    [Fact]
    public void A_string_that_names_its_own_user_keeps_it()
    {
        var completed = Complete("Host=localhost;Database=x;Username=sample_app", ("PGUSER", "nsail_suite"));

        Assert.Equal("sample_app", completed.Username);
    }

    [Fact]
    public void A_string_with_its_own_password_passes_through_untouched()
    {
        const string Install = "Host=db.nsail.ar;Database=x;Password=s3cret";

        Assert.Equal(Install, Run(() => ConnectionStrings.Complete(Install),
            ("PGUSER", "nsail_suite"), ("PGHOST", "elsewhere"), ("PGPORT", "6543"), ("PGPASSWORD", "ci")));
    }

    [Fact]
    public void PGHOST_PGPORT_and_PGPASSWORD_repoint_and_fill_the_string()
    {
        var completed = Complete("Host=localhost;Database=x;Username=postgres",
            ("PGHOST", "elsewhere"), ("PGPORT", "6543"), ("PGPASSWORD", "ci"));

        Assert.Equal("elsewhere", completed.Host);
        Assert.Equal(6543, completed.Port);
        Assert.Equal("ci", completed.Password);
    }

    [Fact]
    public void Unset_variables_leave_host_port_and_password_as_written()
    {
        var completed = Complete("Host=localhost;Port=5432;Database=x;Username=postgres",
            ("PGHOST", null), ("PGPORT", null), ("PGPASSWORD", null));

        Assert.Equal("localhost", completed.Host);
        Assert.Equal(5432, completed.Port);
        Assert.Null(completed.Password);
    }

    static NpgsqlConnectionStringBuilder Complete(string connectionString, params (string Name, string? Value)[] variables)
    {
        return new NpgsqlConnectionStringBuilder(Run(() => ConnectionStrings.Complete(connectionString), variables));
    }

    internal static T Run<T>(Func<T> complete, params (string Name, string? Value)[] variables)
    {
        var found = variables.Select(v => (v.Name, Value: Environment.GetEnvironmentVariable(v.Name))).ToList();

        try
        {
            foreach (var (name, value) in variables)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            return complete();
        }
        finally
        {
            foreach (var (name, value) in found)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}

// The variables are the process's, and every connection any other test opens goes through the
// same seam: a case that sets one runs alone, and puts back what it found.
[CollectionDefinition(nameof(ProcessEnvironment), DisableParallelization = true)]
public sealed class ProcessEnvironment
{
}
