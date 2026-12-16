// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;
using NSail.Messaging;
using NSail.Messaging.Runtime.Sending;

namespace NSail.Background.Tests;

/// <summary>Where the restart cuts the work it finds in flight, and what each half waits on.</summary>
sealed class Restart
{
    public TaskCompletionSource SendReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource JobReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Begun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource JobDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int JobRuns;
}

// Holds a live session until the restart has begun, then writes on it: the first pass's write
// meets the ended session, and the pass that runs again writes on a fresh one.
sealed class RestartedJob : IBackgroundJob
{
    readonly DbContext _db;
    readonly Restart _restart;

    public RestartedJob(DbContext db, Restart restart)
    {
        _db = db;
        _restart = restart;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Install;

    public async Task Run(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _restart.JobRuns);

        await _db.Database.OpenConnectionAsync(cancellationToken);
        await _db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);

        _restart.JobReady.TrySetResult();

        await _restart.Begun.Task.WaitAsync(cancellationToken);

        await _db.Database.ExecuteSqlRawAsync("INSERT INTO notes (text) VALUES ('job')", cancellationToken);

        _restart.JobDone.TrySetResult();
    }
}

/// <summary>A Postgres restart under a running host: a send the restart cut inside its handler
/// fails to its caller with its writes undone, a send started while the server comes back
/// succeeds once it is back, a background pass that was on the database runs again whole, and
/// nothing is logged as an error.</summary>
public sealed class PostgresRestartTests : IAsyncLifetime
{
    static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    readonly string _database = "nsail5184_" + Guid.NewGuid().ToString("N")[..12];

    RestartingPostgres _postgres = null!;

    public async Task InitializeAsync()
    {
        await Harness.Execute("postgres", $"CREATE DATABASE \"{_database}\"");
        await Harness.Execute(_database, "CREATE TABLE notes (text text NOT NULL)");

        _postgres = new RestartingPostgres(_database);
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();

        NpgsqlConnection.ClearAllPools();

        await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task A_send_cut_inside_its_handler_fails_and_a_send_and_a_job_started_around_the_restart_succeed_once_the_server_is_back()
    {
        var logs = new LogRecorder();
        var restart = new Restart();

        await using var provider = Harness.Build(
            services =>
            {
                services.AddDataAccess<StateDbContext>(_postgres.ConnectionString);
                services.AddSingleton(restart);
                services.AddBackgroundJob<RestartedJob>();
            },
            logs);

        var sender = new InProcessSender<Noted>(provider, provider.GetRequiredService<IServiceScopeFactory>());

        // The pool holds sessions from before the restart, as a running host's does.
        await sender.Run(
            async (services, cancellationToken) =>
            {
                await services.GetRequiredService<DbContext>().Database.ExecuteSqlRawAsync("INSERT INTO notes (text) VALUES ('before')", cancellationToken);
            },
            CancellationToken.None);

        var runner = Harness.Runner(provider);
        var cutRuns = 0;
        Exception? cutFailure = null;

        await runner.StartAsync(CancellationToken.None);

        try
        {
            var cut = sender.Run(
                async (services, cancellationToken) =>
                {
                    Interlocked.Increment(ref cutRuns);

                    var db = services.GetRequiredService<DbContext>();

                    await db.Database.ExecuteSqlRawAsync("INSERT INTO notes (text) VALUES ('cut')", cancellationToken);

                    restart.SendReady.TrySetResult();

                    await restart.Begun.Task.WaitAsync(cancellationToken);

                    await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
                },
                CancellationToken.None);

            await Task.WhenAll(restart.SendReady.Task, restart.JobReady.Task).WaitAsync(Bound);

            await _postgres.Down();

            restart.Begun.TrySetResult();

            await Task.Delay(TimeSpan.FromSeconds(1));

            cutFailure = await Record.ExceptionAsync(() => cut.WaitAsync(Bound));

            _postgres.StartingUp();

            var send = sender.Run(
                async (services, cancellationToken) =>
                {
                    await services.GetRequiredService<DbContext>().Database.ExecuteSqlRawAsync("INSERT INTO notes (text) VALUES ('sent')", cancellationToken);
                },
                CancellationToken.None);

            await Task.Delay(TimeSpan.FromSeconds(1.5));

            _postgres.Up();

            await send.WaitAsync(Bound);
            await restart.JobDone.Task.WaitAsync(Bound);
        }
        finally
        {
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.NotNull(cutFailure);
        Assert.True(Transient.Is(cutFailure), $"the cut send failed with {cutFailure}, not the restart.");
        Assert.Equal(1, cutRuns);
        Assert.True(restart.JobRuns >= 2, $"the pass ran {restart.JobRuns} time(s); the restart did not cut it.");
        Assert.True(_postgres.RefusedStartingUp > 0, "nothing met the server starting up.");

        Assert.Equal(["before", "job", "sent"], await Notes());
        Assert.Empty(logs.Entries.Where(entry => entry.Level >= LogLevel.Error).Select(entry => $"{entry.Category}: {entry.Message}"));
    }

    async Task<List<string>> Notes()
    {
        await using var connection = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database};Pooling=false"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand("SELECT text FROM notes ORDER BY text", connection);
        await using var reader = await command.ExecuteReaderAsync();

        var notes = new List<string>();

        while (await reader.ReadAsync())
        {
            notes.Add(reader.GetString(0));
        }

        return notes;
    }

    sealed record Noted : IMessage;
}
