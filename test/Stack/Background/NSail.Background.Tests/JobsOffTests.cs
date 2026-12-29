// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.Background.Tests;

// Job types of this class's own: the meter's name is a constant, so a reading is told from
// another test class's only by the job attribute on it.
sealed class CopiedInstallJob : IBackgroundJob
{
    readonly Signal _signal;

    public CopiedInstallJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(20);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class CopiedTenantJob : IBackgroundJob
{
    readonly Signal _signal;

    public CopiedTenantJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(20);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        return Task.CompletedTask;
    }
}

public sealed class JobsOffTests
{
    const string Setting = "Background:JobsOff";

    static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    // The runner's task ending while the host is up is what proves no later tick: nothing is
    // left to run one.
    [Fact]
    public async Task With_the_jobs_off_no_job_runs_and_the_host_says_so_once()
    {
        using var meters = new Meters();
        var signal = new Signal();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => Copy(services, signal, "true"), logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        var ended = await Task.WhenAny(runner.ExecuteTask!, Task.Delay(_bound)) == runner.ExecuteTask;

        // Read while the runner is up: its meter goes with it.
        meters.Poll();

        await runner.StopAsync(CancellationToken.None);

        Assert.Equal(0, signal.Count);
        Assert.True(ended, "the runner still holds a loop that could tick.");

        var warning = Assert.Single(logs.Entries, entry => entry.Level >= LogLevel.Warning);

        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(Setting, warning.Message, StringComparison.Ordinal);

        foreach (var job in new[] { nameof(CopiedInstallJob), nameof(CopiedTenantJob) })
        {
            Assert.Equal(0, meters.Passes(job, BackgroundJobMetrics.Succeeded));
            Assert.Equal(0, meters.Passes(job, BackgroundJobMetrics.Failed));
            Assert.Equal(0, meters.Passes(job, BackgroundJobMetrics.Skipped));
            Assert.Null(meters.Gauge(BackgroundJobMetrics.Roster, job));
            Assert.Null(meters.Gauge(BackgroundJobMetrics.Overdue, job));
        }
    }

    [Fact]
    public async Task With_the_jobs_off_deferred_work_still_runs()
    {
        var signal = new Signal();
        var sent = new Signal();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                Copy(services, signal, "true");
                services.AddDeferredWork();
            },
            logs);

        var runners = provider.GetServices<IHostedService>().OfType<BackgroundService>().ToList();

        Assert.Equal(2, runners.Count);

        foreach (var runner in runners)
        {
            await runner.StartAsync(CancellationToken.None);
        }

        provider.GetRequiredService<DeferredWork>().Enqueue("Tests.Copied", Tenant.None, (_, _) =>
        {
            sent.Record();

            return Task.CompletedTask;
        });

        await sent.Reached.WaitAsync(_bound);
        await logs.Awaits(entry => entry.Message.Contains(Setting, StringComparison.Ordinal)).WaitAsync(_bound);

        foreach (var runner in runners)
        {
            await runner.StopAsync(CancellationToken.None);
        }

        Assert.Equal(1, sent.Count);
        Assert.Equal(0, signal.Count);
    }

    [Fact]
    public async Task With_the_setting_false_the_jobs_run_and_nothing_is_said()
    {
        var signal = new Signal { Target = 4 };
        var logs = new LogRecorder();

        await using var provider = Harness.Build(services => Copy(services, signal, "false"), logs);

        await Harness.Run(provider, signal.Reached);

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task With_the_jobs_off_a_timeout_keyed_by_a_name_two_jobs_share_still_stops_the_host()
    {
        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(new Gate());
            services.AddSingleton(new Twins());
            Harness.Settings(services, (Setting, "true"), ("Background:JobTimeouts:PurgeJob", "00:00:01"));
            services.AddBackgroundJob<KitOne.PurgeJob>();
            services.AddBackgroundJob<KitTwo.PurgeJob>();
        });

        var refused = Assert.IsType<InvalidOperationException>(Record.Exception(() => Harness.Runner(provider)));

        Assert.Contains("JobTimeouts:PurgeJob", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_jobs_off_a_budget_out_of_range_still_stops_the_host()
    {
        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(new Signal());
            Harness.Settings(services, (Setting, "true"), ("Background:JobTimeout", "00:00:00"));
            services.AddBackgroundJob<CopiedInstallJob>();
        });

        var refused = Record.Exception(() => Harness.Runner(provider));

        Assert.NotNull(refused);
        Assert.Contains(nameof(BackgroundOptions.JobTimeout), refused.ToString(), StringComparison.Ordinal);
    }

    static void Copy(IServiceCollection services, Signal signal, string off)
    {
        var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

        services.AddSingleton(tenancy);
        services.AddSingleton(new TenantRoster(tenancy));
        services.AddScoped<ResolvedTenancyProvider>();
        services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
        services.AddSingleton(signal);
        Harness.Settings(services, (Setting, off));
        services.AddBackgroundJob<CopiedInstallJob>();
        services.AddBackgroundJob<CopiedTenantJob>();
    }
}
