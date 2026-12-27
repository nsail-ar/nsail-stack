// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace NSail.Data.Testing;

public sealed class TestDatabase : IAsyncDisposable
{
    // The same local server every slot already runs, with no database named: nothing here
    // touches a slot's own database, and the model-wide nondeterministic collation means an
    // InMemory or Sqlite stand-in would answer differently about equality and LIKE than the
    // thing being replaced (data.md) — so there is no provider to substitute.
    //
    // Every TestDatabase mints its own database name, so every fixture keys its own Npgsql
    // pool — a fresh pool per collection, not one shared pool. Left at Npgsql's default
    // (Maximum Pool Size=100), one runaway or leaked fixture could alone approach the
    // server's own connection ceiling; capped here, it cannot, and
    // TestDatabaseGate is what keeps the sum across every concurrently-alive fixture well under it.
    const string Server = "Host=localhost;Maximum Pool Size=20";

    const string TimestampFormat = "yyyyMMddHHmmss";

    static readonly TimeSpan StaleAge = TimeSpan.FromDays(1);

    // pg_database carries no honest creation timestamp to judge a corpse's age by, so the
    // timestamp rides in the name instead — at the front, right after the fixed "test_"
    // literal, with the free-length prefix trailing at the end. Postgres silently truncates
    // an identifier over 63 bytes (confirmed against a hand-created corpse while proving this
    // sweep — a longer prefix would have clipped a trailing guid instead of the prefix), so
    // the parseable part must be the part truncation can never reach.
    static readonly Regex StaleNamePattern = new(@"^test_(\d{14})_[0-9a-f]{32}_.+$", RegexOptions.Compiled);

    // One sweep per process on success: every fixture in a run shares it, so two collection
    // fixtures starting concurrently in the same assembly still sweep exactly once between
    // them. A faulted sweep is not cached — RetryingLazy discards it, so a transient
    // Postgres hiccup here costs the fixture that hit it, not every fixture after it.
    static readonly RetryingLazy Sweep = new(SweepStale);

    readonly Func<string, DbContext> _context;

    readonly string _permitConnectionString;

    readonly TestDatabaseGate _gate;

    TestDatabaseGate.Turn? _turn;

    public TestDatabase(string prefix, Func<string, DbContext> context) : this(prefix, context, TestDatabaseGate.Shared)
    {
    }

    internal TestDatabase(string prefix, Func<string, DbContext> context, TestDatabaseGate gate)
    {
        _gate = gate;
        Name = $"test_{DateTime.UtcNow.ToString(TimestampFormat)}_{Guid.NewGuid():N}_{prefix}";
        ConnectionString = ConnectionStrings.Complete($"{Server};Database={Name};Options=-c {TenantPolicies.Setting}={Tenant.None.RowKey:D}");
        _permitConnectionString = PermitConnectionString(Name);
        _context = context;
    }

    public string Name { get; }

    // Every session starts in the install's own tenant, which is what a fixture stands in for
    // (HandlerHost): the row policies read the setting, a host's TenantSession writes it on each
    // open, and a fixture's context has no TenantSession. A superuser never meets the policies;
    // the role PGUSER names may.
    public string ConnectionString { get; }

    public async Task Migrate()
    {
        await Reserve();

        try
        {
            await using var db = _context(ConnectionString);

            await db.Database.MigrateAsync();
        }
        catch
        {
            // A fixture that never finished starting never reaches DisposeAsync (xunit does
            // not tear down a collection fixture whose InitializeAsync threw) — the release
            // has to happen here or the permit is gone for the rest of the run.
            await ReleaseTurn();
            throw;
        }
    }

    /// <summary>Holds one of the gate's permits for this database and runs the
    /// stale-corpse sweep, without applying any migration — for a fixture whose own migration
    /// pass would run twice against the same database otherwise (an E2E fixture that also
    /// boots a real host: the host's own startup migrates exactly as production does, so the
    /// fixture must not migrate first). The database is created by whichever side migrates;
    /// <see cref="ConnectionString"/> is valid to hand to that side immediately.</summary>
    public async Task Reserve()
    {
        _turn = await _gate.Take(_permitConnectionString);

        try
        {
            await Sweep.Value;
        }
        catch
        {
            await ReleaseTurn();
            throw;
        }
    }

    // Pooling=false because the permit rests on its session ending with the connection: a
    // pooled Dispose hands the connection back to the pool instead of ending the backend that
    // holds the lock. Application Name is the fixture's own database, so a run that is waiting
    // can be read — pg_locks joined to pg_stat_activity says which fixture holds each permit.
    // Postgres truncates that name at 63 bytes, which clips the free-length prefix off the end
    // and never the timestamp and guid that make it unique.
    static string PermitConnectionString(string database)
    {
        return ConnectionStrings.Complete($"{Server};Database=postgres;Pooling=false;Application Name={database}");
    }

    async ValueTask ReleaseTurn()
    {
        var turn = _turn;

        _turn = null;

        if (turn is not null)
        {
            await turn.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var db = _context(ConnectionString);

            await db.Database.EnsureDeletedAsync();
        }
        finally
        {
            await ReleaseTurn();
        }
    }

    // A crashed run leaves its database behind — nothing ever calls DisposeAsync for it — so
    // a fixture drops the previous corpses when it starts rather than trusting every prior run
    // to have finished clean. The age threshold is the only guard a concurrent run needs: a
    // database another slot just created is seconds old, never a day, so it is never swept.
    static async Task SweepStale()
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete($"{Server};Database=postgres"));

        await admin.OpenAsync();

        var stale = new List<string>();

        await using (var list = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'test\\_%'", admin))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                var match = StaleNamePattern.Match(name);

                if (!match.Success)
                {
                    continue;
                }

                var stamp = DateTime.ParseExact(
                    match.Groups[1].Value,
                    TimestampFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

                if (DateTime.UtcNow - stamp > StaleAge)
                {
                    stale.Add(name);
                }
            }
        }

        foreach (var name in stale)
        {
            try
            {
                // FORCE (PostgreSQL 13+) disconnects a corpse's own lingering client instead
                // of failing the drop — the crash that orphaned the database likely orphaned
                // a connection to it too.
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);

                await drop.ExecuteNonQueryAsync();
            }
            catch (PostgresException)
            {
                // Left for the next sweep rather than failing this fixture's startup over a
                // corpse someone else's run has to answer for.
            }
        }
    }
}
