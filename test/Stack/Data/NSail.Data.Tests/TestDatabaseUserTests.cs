// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data.Testing;

namespace NSail.Data.Tests;

// A fixture names no user of its own, so a machine that runs the suites as a role that is not a
// superuser says so in PGUSER and PGPASSWORD, and the fixture's database and its permit session
// are that role's.
[Collection(nameof(ProcessEnvironment))]
public sealed class TestDatabaseUserTests
{
    [Fact]
    public async Task a_fixture_connects_as_the_role_PGUSER_names()
    {
        var role = $"suite_{Guid.NewGuid():N}";
        var password = Guid.NewGuid().ToString("N");

        await Admin($"CREATE ROLE \"{role}\" LOGIN CREATEDB PASSWORD '{password}'");

        try
        {
            var database = ConnectionStringsTests.Run(
                () => new TestDatabase("user", connection => new UserContext(connection)),
                ("PGUSER", role), ("PGPASSWORD", password));

            await using (database)
            {
                await database.Reserve();

                await using (var db = new UserContext(database.ConnectionString))
                {
                    await db.Database.EnsureCreatedAsync();
                }

                await using var connection = new NpgsqlConnection(database.ConnectionString);

                await connection.OpenAsync();

                await using var read = new NpgsqlCommand(
                    """
                    SELECT current_user,
                           pg_get_userbyid(d.datdba),
                           (SELECT usename FROM pg_stat_activity WHERE application_name = left(current_database(), 63) LIMIT 1)
                    FROM pg_database d
                    WHERE d.datname = current_database()
                    """,
                    connection);
                await using var reader = await read.ExecuteReaderAsync();

                Assert.True(await reader.ReadAsync());
                Assert.Equal(role, reader.GetString(0));
                Assert.Equal(role, reader.GetString(1));
                Assert.Equal(role, reader.GetString(2));
            }
        }
        finally
        {
            await Admin($"DROP ROLE IF EXISTS \"{role}\"");
        }
    }

    static async Task Admin(string sql)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(sql, admin);

        await command.ExecuteNonQueryAsync();
    }

    sealed class UserContext : DbContext
    {
        readonly string _connection;

        public UserContext(string connection)
        {
            _connection = connection;
        }

        protected override void OnConfiguring(DbContextOptionsBuilder options)
        {
            options.UseNpgsql(_connection);
        }
    }
}
