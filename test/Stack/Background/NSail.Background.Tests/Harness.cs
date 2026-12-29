// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>A counter the scoped jobs share, with a task that completes once it reaches its
/// target. Every wait in these tests is bounded by a signal and asserted on the count —
/// a sleep long enough to "probably" have ticked proves nothing about a cadence.</summary>
sealed class Signal
{
    readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

    int _count;

    public int Target { get; init; } = 1;

    public int Count => Volatile.Read(ref _count);

    public Task Reached => _reached.Task;

    public int Record()
    {
        var count = Interlocked.Increment(ref _count);

        if (count >= Target)
        {
            _reached.TrySetResult();
        }

        return count;
    }
}

/// <summary>The scoped instances a job saw, one per run — what proves a tick gets its own
/// scope rather than a singleton carried across ticks.</summary>
sealed class Seen
{
    readonly List<Guid> _ids = [];

    public IReadOnlyList<Guid> Ids
    {
        get
        {
            lock (_ids)
            {
                return _ids.ToList();
            }
        }
    }

    public void Add(Guid id)
    {
        lock (_ids)
        {
            _ids.Add(id);
        }
    }
}

sealed class Scoped
{
    public Guid Id { get; } = Guid.NewGuid();
}

sealed record LogEntry(LogLevel Level, string Category, string Message, Exception? Exception);

/// <summary>Captures what the runner logged. A provider rather than a fake ILogger&lt;T&gt;:
/// the runner's logger is typed on an internal class, so naming it from here would need the
/// assembly to open itself up for a test.</summary>
sealed class LogRecorder : ILoggerProvider
{
    readonly List<LogEntry> _entries = [];
    readonly List<(Func<LogEntry, bool> Matches, TaskCompletionSource<LogEntry> Reached)> _awaited = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }

    /// <summary>A signal for the tests whose subject is what was logged rather than what ran —
    /// a job that correctly runs for nobody records no count to wait on, and a delay long
    /// enough to "probably" have logged proves as little here as it does about a cadence.</summary>
    public Task<LogEntry> Awaits(Func<LogEntry, bool> matches)
    {
        lock (_entries)
        {
            if (_entries.FirstOrDefault(matches) is { } already)
            {
                return Task.FromResult(already);
            }

            var reached = new TaskCompletionSource<LogEntry>(TaskCreationOptions.RunContinuationsAsynchronously);

            _awaited.Add((matches, reached));

            return reached.Task;
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new Recorder(this, categoryName);
    }

    public void Dispose()
    {
    }

    void Add(LogEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);

            foreach (var awaited in _awaited.Where(candidate => candidate.Matches(entry)))
            {
                awaited.Reached.TrySetResult(entry);
            }
        }
    }

    sealed class Recorder : ILogger
    {
        readonly LogRecorder _recorder;
        readonly string _category;

        public Recorder(LogRecorder recorder, string category)
        {
            _recorder = recorder;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _recorder.Add(new LogEntry(logLevel, _category, formatter(state, exception), exception));
        }
    }
}

// What a host does when it is disposed with a sweep in flight: the root provider is marked
// disposed first and its singletons go after it, this one before the runner it was resolved
// after. While it is held the runner's token is not yet cancelled, so a pass that ends then is
// followed by whatever the runner does next with the provider gone.
sealed class Teardown : IAsyncDisposable
{
    readonly TaskCompletionSource _disposing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task? Runner { get; set; }

    public Task Disposing => _disposing.Task;

    public async ValueTask DisposeAsync()
    {
        _disposing.TrySetResult();

        await Task.WhenAny(Runner ?? Task.CompletedTask, Task.Delay(TimeSpan.FromSeconds(10)));
    }
}

static class Harness
{
    static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    public static ServiceProvider Build(Action<IServiceCollection> configure, LogRecorder? logs = null)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);

            if (logs is not null)
            {
                builder.AddProvider(logs);
            }
        });

        configure(services);

        return services.BuildServiceProvider();
    }

    /// <summary>The host's configuration, holding only the settings given.</summary>
    public static void Settings(IServiceCollection services, params (string Key, string Value)[] settings)
    {
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)))
            .Build());
    }

    public static IHostedService Runner(ServiceProvider provider)
    {
        return provider.GetServices<IHostedService>().Single(h => h.GetType().Name != "SecurityProviderCheck");
    }

    public static async Task Execute(string database, string statement)
    {
        await using var admin = new NpgsqlConnection(
            ConnectionStrings.Complete($"Host=localhost;Database={database}"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(statement, admin);

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Ends every session the server holds on the database, as a restart or an
    /// administrator's terminate does, and returns once the server lists none: the pool still
    /// holds them, so the next rent hands out an ended session.</summary>
    public static async Task Terminate(string database)
    {
        await using var admin = new NpgsqlConnection(
            ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using (var terminate = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{database}'", admin))
        {
            await terminate.ExecuteNonQueryAsync();
        }

        // pg_terminate_backend signals and returns: a session still listed would make the
        // caller's next rent a live one, and its recovery would go unexercised.
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM pg_stat_activity WHERE datname = '{database}'", admin);

        var deadline = Stopwatch.StartNew();

        while ((long)(await count.ExecuteScalarAsync())! > 0)
        {
            Assert.True(deadline.Elapsed < _bound, $"the server still lists sessions on {database} after {_bound.TotalSeconds} seconds.");

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Starts the runner, waits for the signal or the bound, and stops it. Stopping
    /// is awaited rather than fired: BackgroundService.StopAsync joins the loops, so the
    /// assertions that follow read a counter nothing is still writing to.</summary>
    public static async Task Run(ServiceProvider provider, Task signal)
    {
        var runner = Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        var finished = await Task.WhenAny(signal, Task.Delay(_bound));

        await runner.StopAsync(CancellationToken.None);

        Assert.True(ReferenceEquals(finished, signal), $"the job did not signal within {_bound.TotalSeconds} seconds.");
    }

    /// <summary>The same bounded start-and-stop for what an observable instrument says. A gauge
    /// records nothing on its own — it is asked — so the wait is bounded by re-reading it rather
    /// than by a signal the job files, and a sleep long enough for the number to "probably" have
    /// moved proves as little here as it does about a cadence.</summary>
    public static async Task Run(ServiceProvider provider, Func<bool> reached)
    {
        var met = await Until(provider, reached);

        Assert.True(met, $"the instruments did not reach the expected reading within {_bound.TotalSeconds} seconds.");
    }

    /// <summary>The same bounded start-and-stop without its verdict: whether the reading was
    /// reached before the stop. For a test whose own assertions say more about a miss than the
    /// bound can — a starved pool's logged error, a count short of its target.</summary>
    public static async Task<bool> Until(ServiceProvider provider, Func<bool> reached)
    {
        var runner = Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        var elapsed = Stopwatch.StartNew();

        while (!reached() && elapsed.Elapsed < _bound)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        var met = reached();

        await runner.StopAsync(CancellationToken.None);

        return met;
    }

    /// <summary>The same bounded start-and-stop, until the job's passes are counted. A job files
    /// its signal inside its pass, before the pass has ended: a stop on the signal races that end,
    /// and a pass the stop catches still running is abandoned and counted nowhere — the runner's
    /// contract, not the subject of a test that asserts what was counted. Such a test waits for
    /// the count.</summary>
    public static async Task Run(ServiceProvider provider, Meters meters, string job, int passes)
    {
        var met = await Until(provider, meters, job, passes);

        Assert.True(met, $"{Counted(meters, job)} of {passes} passes of {job} were counted within {_bound.TotalSeconds} seconds.");
    }

    /// <summary>The counted-passes wait without its verdict, as <see cref="Until(ServiceProvider, Func{bool})"/>.</summary>
    public static Task<bool> Until(ServiceProvider provider, Meters meters, string job, int passes)
    {
        return Until(provider, () => Counted(meters, job) >= passes);
    }

    static int Counted(Meters meters, string job)
    {
        return meters.Passes(job, BackgroundJobMetrics.Succeeded) + meters.Passes(job, BackgroundJobMetrics.Failed);
    }
}
