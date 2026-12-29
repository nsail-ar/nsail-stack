// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Npgsql;

namespace NSail.Data.Testing;

// Bounds how many fixtures are alive on one Postgres at once, for every process that reaches it.
//
// A full solution run launches a dozen-plus WebApi.Tests assemblies as separate processes, each
// building one or more collection fixtures — every fixture its own ephemeral database, migrated
// and then queried against for as long as its collection's tests run. xunit parallelizes
// collections freely within an assembly, and dotnet test/MSBuild parallelizes projects freely
// across the solution, so ungated a full run puts well over a dozen fixtures live on the one
// shared local Postgres at the same moment. Measuring a live run found the server's connection
// ceiling (max_connections=100) was never the binding constraint — at most ~16 connections open,
// zero blocked locks — the actual failures were command/connect timeouts: that many fixtures
// migrating and querying at once starves Postgres (and the many competing dotnet test/testhost
// processes) of CPU past Npgsql's own timeout. A turn is held from before the migration until the
// fixture is disposed, since the timeouts kept happening well after the migration returned.
sealed class TestDatabaseGate
{
    internal const int DefaultFigure = 4;

    const string ConcurrencyVariable = "NSAIL_TESTDB_CONCURRENCY";

    // Where the default figure's permits start, past any figure a run declares: a raised run counts
    // its own from zero, so the two sets never share a permit whatever that figure is.
    internal const int DefaultPermits = 1 << 16;

    // "NSDB" read as an int, so a permit can never collide with an advisory lock taken for
    // anything else on the same server.
    internal const int ServerKeyspace = 0x4E53_4442;

    static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    internal static TestDatabaseGate Shared { get; } = new(ReadConcurrency(), ServerKeyspace, Path.Combine(Path.GetTempPath(), "nsail-testdb-gate"));

    readonly IReadOnlyList<int> _permits;

    readonly int _keyspace;

    readonly string _directory;

    // Four is what a solution run full of handler harnesses needs (above). A browser suite is
    // the other shape: its fixtures spend their minutes waiting on Chromium and on a host
    // process of their own — each querying through ONE app instead of hammering the server
    // from the harness — and its wall time is its longest collection, so this count is also
    // what bounds how long that suite takes. Such a run declares its own figure.
    //
    // The two shapes hold separate permits. A browser suite keeps all of its own for as long as
    // it runs, so out of one set it would leave every other run on the server without a turn
    // until it ended. The fixtures alive at once are at most the default's four and the largest
    // figure a live run declared above it. A run that declares less than the default takes its
    // share of the default's.
    internal TestDatabaseGate(int figure, int keyspace, string directory)
    {
        _permits = Enumerable.Range(figure > DefaultFigure ? 0 : DefaultPermits, figure).ToList();
        _keyspace = keyspace;
        _directory = directory;
    }

    // Anything unparseable or under one is the default, so a mistyped variable costs a run
    // nothing but its speed.
    static int ReadConcurrency()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable(ConcurrencyVariable), out var declared)
            && declared >= 1)
        {
            return declared;
        }

        return DefaultFigure;
    }

    // The turn's permit is held on a session of its own over the connection string, until it is disposed.
    public async Task<Turn> Take(string connectionString)
    {
        // A blocking wait, off the thread pool (LongRunning) — the wait itself can
        // legitimately take as long as the fixtures ahead of this one stay alive.
        var slot = await Task.Factory.StartNew(AcquireSlot, TaskCreationOptions.LongRunning);

        try
        {
            return new Turn(slot, await AcquirePermit(connectionString));
        }
        catch
        {
            await slot.DisposeAsync();
            throw;
        }
    }

    // In front of the server's permits, one file per permit in the container's own temp
    // directory, held exclusively for as long as its fixture is alive. It bounds what waits:
    // without it every fixture a run starts at once would hold a connection polling for a
    // server permit, and a machine's worth of those is its own flood. A named Semaphore would
    // be the natural primitive for it, but it exists only on Windows — on Linux, where CI
    // runs, constructing one throws PlatformNotSupportedException — while an exclusive
    // FileStream is honoured across .NET processes on both platforms, and the OS drops the
    // lock with the process.
    //
    // The files are the server's permits by name: a container holding more fixtures than the
    // server has permits would only be holding connections for permits that cannot exist.
    FileStream AcquireSlot()
    {
        Directory.CreateDirectory(_directory);

        while (true)
        {
            foreach (var permit in _permits)
            {
                try
                {
                    return new FileStream(
                        Path.Combine(_directory, $"permit-{permit}.lock"),
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None);
                }
                catch (IOException)
                {
                    // This permit is held by another live fixture, possibly in another
                    // process — try the next one.
                }
            }

            Thread.Sleep(Poll);
        }
    }

    // A permit is a session-level advisory lock on the server the figure is a figure FOR. A
    // temp directory belongs to one container and the server to the machine every runner slot
    // on it shares, so a permit kept in a file bounds a container, which is not what the figure
    // counts. Postgres drops a session's advisory locks when its backend ends, so a crashed run
    // never wedges the gate — the same property an exclusive file handle has, at the scope of
    // the resource being protected.
    async Task<NpgsqlConnection> AcquirePermit(string connectionString)
    {
        var session = new NpgsqlConnection(connectionString);

        try
        {
            await session.OpenAsync();

            while (true)
            {
                foreach (var permit in _permits)
                {
                    // try, never the blocking pg_advisory_lock: a wait that is allowed to last
                    // as long as the fixtures ahead stay alive cannot be spent inside one
                    // statement, which Npgsql's command timeout would cut.
                    await using var take = new NpgsqlCommand("SELECT pg_try_advisory_lock(@keyspace, @permit)", session);

                    take.Parameters.AddWithValue("keyspace", _keyspace);
                    take.Parameters.AddWithValue("permit", permit);

                    if (await take.ExecuteScalarAsync() is true)
                    {
                        return session;
                    }
                }

                await Task.Delay(Poll);
            }
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    internal sealed class Turn(FileStream slot, NpgsqlConnection permit) : IAsyncDisposable
    {
        // The file is released in a finally: "a dead holder never wedges the gate" is the
        // property the whole design rests on, and a throw on the way out is the one path that
        // could contradict it. The server's permit goes first: it is the one every other slot on
        // the machine is waiting for, while the file only ever gates this container.
        public async ValueTask DisposeAsync()
        {
            try
            {
                await permit.DisposeAsync();
            }
            finally
            {
                await slot.DisposeAsync();
            }
        }
    }
}
