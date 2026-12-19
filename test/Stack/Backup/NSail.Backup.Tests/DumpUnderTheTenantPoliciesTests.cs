// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Npgsql;
using NSail.Data;

namespace NSail.Backup.Tests;

/// <summary>What the second wall costs the backup verb. `pg_dump` reads with
/// <c>row_security off</c>, which Postgres refuses to a role a policy applies to, and
/// <c>FORCE ROW LEVEL SECURITY</c> is exactly what subjects the owner of a walled table to its
/// own policy — so a cell that has repointed its app at a role that cannot bypass has to hand
/// the backup another credential. The verb says so instead of ending in pg_dump's exit
/// code.</summary>
public sealed class DumpUnderTheTenantPoliciesTests : IAsyncLifetime
{
    static readonly string Server =
        ConnectionStrings.Complete("Host=localhost;Database=postgres");

    readonly string _name = "nsail_dump_" + Guid.NewGuid().ToString("N")[..12];
    readonly string _dumpFilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dump");

    // The role is granted to its minter because CREATE DATABASE … OWNER needs it, and a minter
    // that is not a superuser holds only ADMIN on what it creates.
    public async Task InitializeAsync()
    {
        await AsSuiteRole($"CREATE ROLE \"{_name}\" LOGIN PASSWORD '{_name}' NOSUPERUSER NOBYPASSRLS NOCREATEDB; GRANT \"{_name}\" TO CURRENT_USER");
        await AsSuiteRole($"CREATE DATABASE \"{_name}\" OWNER \"{_name}\"");

        await using var connection = new NpgsqlConnection(Install);

        await connection.OpenAsync();

        await using var walled = new NpgsqlCommand(
            $"CREATE TABLE \"Notes\" (\"Id\" uuid PRIMARY KEY, \"TenantId\" uuid NOT NULL);{TenantPolicies.Create("Notes")}",
            connection);

        await walled.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await AsSuiteRole($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        await AsSuiteRole($"DROP ROLE IF EXISTS \"{_name}\"");
    }

    // The refusal, and it is not pg_dump's own: without it the verb reaches the process and comes
    // back with "exited with 1" and the name of one table, which tells an operator nothing about
    // the credential it needs.
    [Fact]
    public async Task TheDumpRefusesARoleTheTenantPoliciesApplyTo()
    {
        var refusal = await Assert.ThrowsAsync<BackupFailure>(() => Postgres.Dump(Install, _dumpFilePath));

        Assert.Contains("BYPASSRLS", refusal.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_dumpFilePath));
    }

    [SuperuserFact]
    public async Task ASuperuserCredentialOnTheSameDatabaseDumpsAWalledInstall()
    {
        var superuser = new NpgsqlConnectionStringBuilder(Server) { Database = _name }.ConnectionString;

        var install = new InstallDescriptor
        {
            Product = "Probe",
            ConnectionString = Install,
            SchemaVersion = "",
            KeyRingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            DumpConnectionString = superuser
        };

        await using var archive = new MemoryStream();

        var manifest = await InstallArchive.Create(install, archive);

        Assert.Equal(_name, manifest.Database);
        Assert.True(archive.Length > 0);
    }

    [Fact]
    public async Task ACredentialOnAnotherDatabaseIsRefusedBeforeTheDump()
    {
        var install = new InstallDescriptor
        {
            Product = "Probe",
            ConnectionString = Install,
            SchemaVersion = "",
            KeyRingPath = Path.GetTempPath(),
            DumpConnectionString = Server
        };

        var refusal = await Assert.ThrowsAsync<BackupFailure>(() => InstallArchive.Create(install, new MemoryStream()));

        Assert.Contains("same database", refusal.Message, StringComparison.Ordinal);
    }

    string Install
    {
        get
        {
            var builder = new NpgsqlConnectionStringBuilder(Server)
            {
                Database = _name,
                Username = _name,
                Password = _name,
            };

            return builder.ConnectionString;
        }
    }

    static async Task AsSuiteRole(string statement)
    {
        await using var admin = new NpgsqlConnection(Server);

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(statement, admin);

        await command.ExecuteNonQueryAsync();
    }
}
