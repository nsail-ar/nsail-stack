// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data.Testing;

namespace NSail.Data.Tests;

// The gate bounds how many fixtures may be alive on one Postgres at once, and what makes that
// bound true is WHERE a permit is held: in the server itself, so every process that reaches it
// — any test host, in any container, on any runner slot of the machine — counts against one
// figure. A permit kept anywhere a single container owns bounds that container alone.
public sealed class TestDatabaseGateTests
{
    // The gate's own keyspace as a two-int advisory lock reports it: its first key in classid,
    // the permit's index in objid.
    const long GateKeyspace = 0x4E53_4442;

    [Fact]
    public async Task a_reserved_database_holds_its_permit_on_the_server_every_slot_shares()
    {
        await using var database = new TestDatabase("gate", connection => new GateContext(connection));

        await database.Reserve();

        Assert.Equal(1, await PermitsHeldFor(database.Name));
    }

    [Fact]
    public async Task a_disposed_database_hands_its_permit_back_to_the_server()
    {
        var database = new TestDatabase("gate", connection => new GateContext(connection));

        await database.Reserve();

        Assert.Equal(1, await PermitsHeldFor(database.Name));

        await database.DisposeAsync();

        Assert.True(
            await PermitGoneWithin(database.Name, TimeSpan.FromSeconds(10)),
            "a disposed fixture's permit is still held on the server");
    }

    // One folder: runs that share a machine's temp folder meet at the files in front of the
    // server's permits. A folder each: they meet at the server alone, as two containers do.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task a_run_on_the_default_figure_gets_a_turn_while_a_browser_suite_holds_all_of_its_own(bool oneFolder)
    {
        await using var gates = new IsolatedGates(oneFolder);

        for (var held = 0; held < 8; held++)
        {
            Assert.True(await gates.Reserves(figure: 8), $"a run that declares eight stopped at {held}, alone");
        }

        Assert.True(await gates.Waits(figure: 8), "a run that declares eight holds a ninth");
        Assert.True(await gates.Reserves(TestDatabaseGate.DefaultFigure), "a browser suite leaves the default figure without a turn");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task runs_on_the_default_figure_hold_four_among_them_all_and_the_fifth_waits_for_one(bool oneFolder)
    {
        await using var gates = new IsolatedGates(oneFolder);

        for (var held = 0; held < 4; held++)
        {
            Assert.True(await gates.Reserves(TestDatabaseGate.DefaultFigure), $"the default figure stopped at {held}");
        }

        Assert.True(await gates.Waits(TestDatabaseGate.DefaultFigure), "a fifth fixture is alive on the default figure");
        Assert.True(await gates.Waits(figure: 2), "a figure under the default took a turn past the default's four");

        await gates.DisposeFirst();

        Assert.True(await gates.OneWaitingGetsIn(), "a turn handed back reached no fixture that waited");
    }

    // The handback is the server's own act — it drops a session's advisory locks when that
    // session's backend ends, which is what keeps a crashed run from wedging the gate — and a
    // backend ends shortly after its client closes the socket, not inside the close. So the
    // drop is waited for and never read once: a single read right after DisposeAsync catches a
    // dying backend still holding its permit, which a loaded machine reaches.
    static async Task<bool> PermitGoneWithin(string database, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;

        while (DateTime.UtcNow < deadline)
        {
            if (await PermitsHeldFor(database) == 0)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return await PermitsHeldFor(database) == 0;
    }

    // Read from a connection of its own, which is the whole claim — the permit is the server's
    // to report, not this process's to remember — and counted by the session that holds it,
    // which the fixture names after its own database. Every other fixture alive on this server,
    // in this process or in any other, holds a permit of its own, so a count over the keyspace
    // alone would be satisfied by a sibling's.
    static async Task<long> PermitsHeldFor(string database)
    {
        await using var probe = new NpgsqlConnection(
            ConnectionStrings.Complete("Host=localhost;Database=postgres"));

        await probe.OpenAsync();

        await using var held = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_locks permit
            JOIN pg_stat_activity holder ON holder.pid = permit.pid
            WHERE permit.locktype = 'advisory'
              AND permit.classid::bigint = @keyspace
              AND permit.granted
              AND holder.application_name = left(@database, 63)
            """,
            probe);

        held.Parameters.AddWithValue("keyspace", GateKeyspace);
        held.Parameters.AddWithValue("database", database);

        return (long)(await held.ExecuteScalarAsync())!;
    }

    // The gate over a keyspace and folders of its own, each fixture on a gate of its own as a
    // process has one: the shared one's turns are the machine's, held by whatever else runs on it,
    // and a test that took them all would starve those runs or wait for them.
    sealed class IsolatedGates(bool oneFolder) : IAsyncDisposable
    {
        static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        // Several of the gate's polls: long enough for a turn wrongly free to be taken.
        static readonly TimeSpan Refusal = TimeSpan.FromSeconds(3);

        readonly int _keyspace = Random.Shared.Next(1, int.MaxValue);

        readonly string _root = Directory.CreateTempSubdirectory("nsail-gate-tests-").FullName;

        readonly List<TestDatabase> _alive = [];

        readonly List<(TestDatabase Database, Task Turn)> _waiting = [];

        public async Task<bool> Reserves(int figure)
        {
            return await Within(figure, Patience);
        }

        public async Task<bool> Waits(int figure)
        {
            return !await Within(figure, Refusal);
        }

        async Task<bool> Within(int figure, TimeSpan patience)
        {
            var folder = oneFolder ? _root : Path.Combine(_root, Guid.NewGuid().ToString("N"));
            var database = new TestDatabase("gate", connection => new GateContext(connection), new TestDatabaseGate(figure, _keyspace, folder));
            var turn = database.Reserve();

            if (await Task.WhenAny(turn, Task.Delay(patience)) == turn)
            {
                await turn;
                _alive.Add(database);
                return true;
            }

            _waiting.Add((database, turn));
            return false;
        }

        public async Task DisposeFirst()
        {
            await _alive[0].DisposeAsync();
            _alive.RemoveAt(0);
        }

        public async Task<bool> OneWaitingGetsIn()
        {
            var first = await Task.WhenAny([Task.Delay(Patience), .. _waiting.Select(w => w.Turn)]);

            return _waiting.Any(w => w.Turn == first && first.IsCompletedSuccessfully);
        }

        // The ones still waiting get in as the ones alive hand their turns back, and are disposed then.
        public async ValueTask DisposeAsync()
        {
            foreach (var database in _alive)
            {
                await database.DisposeAsync();
            }

            foreach (var (database, turn) in _waiting)
            {
                await turn.WaitAsync(Patience);
                await database.DisposeAsync();
            }

            Directory.Delete(_root, recursive: true);
        }
    }

    // Reserve applies no migration and the drop on the way out needs no model, so the gate's
    // own context carries no entity: borrowing another test's would tie this proof to a model
    // that has nothing to do with it.
    sealed class GateContext : DbContext
    {
        readonly string _connection;

        public GateContext(string connection)
        {
            _connection = connection;
        }

        protected override void OnConfiguring(DbContextOptionsBuilder options)
        {
            options.UseNpgsql(_connection);
        }
    }
}
