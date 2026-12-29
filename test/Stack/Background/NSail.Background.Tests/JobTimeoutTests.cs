// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Data;

namespace NSail.Background.Tests;

// Hangs for the tenant it is told to and never looks at its token: only the runner's own
// WaitAsync can free the sweep.
sealed class HangingJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Swept _swept;
    readonly Signal _signal;

    public HangingJob(TenancyProvider tenancy, Swept swept, Signal signal)
    {
        _tenancy = tenancy;
        _swept = swept;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        var slug = _tenancy.Current.Slug;

        if (slug == "alfa")
        {
            return new TaskCompletionSource().Task;
        }

        _swept.Add(slug);
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class LateFaultJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly TaskCompletionSource _hung;
    readonly Signal _signal;

    public LateFaultJob(TenancyProvider tenancy, TaskCompletionSource hung, Signal signal)
    {
        _tenancy = tenancy;
        _hung = hung;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        if (_tenancy.Current.Slug == "alfa")
        {
            return _hung.Task;
        }

        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class TickingHangingJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Swept _swept;

    public TickingHangingJob(TenancyProvider tenancy, Swept swept)
    {
        _tenancy = tenancy;
        _swept = swept;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(50);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        var slug = _tenancy.Current.Slug;

        _swept.Add(slug);

        return slug == "alfa" ? new TaskCompletionSource().Task : Task.CompletedTask;
    }
}

public sealed class JobTimeoutTests
{
    [Fact]
    public async Task A_tenant_whose_abandoned_pass_still_runs_is_skipped_and_the_others_keep_running()
    {
        var swept = new Swept();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa,beta" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(p => p.GetRequiredService<ResolvedTenancyProvider>());
                services.AddSingleton(swept);
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Background:JobTimeouts:TickingHangingJob"] = "00:00:00.100" })
                    .Build());
                services.AddBackgroundJob<TickingHangingJob>();
            },
            logs);

        var skipped = logs.Awaits(entry => entry.Level == LogLevel.Error && entry.Message.Contains("skipped tenant alfa"));

        await Harness.Run(provider, skipped);

        Assert.Equal(1, swept.Slugs.Count(slug => slug == "alfa"));
        Assert.True(swept.Slugs.Count(slug => slug == "beta") >= 2);
    }

    [Fact]
    public async Task A_pass_that_never_returns_is_abandoned_counted_failed_and_the_next_tenant_runs()
    {
        using var meters = new Meters();

        var swept = new Swept();
        var signal = new Signal();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa,beta" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(p => p.GetRequiredService<ResolvedTenancyProvider>());
                services.AddSingleton(swept);
                services.AddSingleton(signal);
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Background:JobTimeouts:HangingJob"] = "00:00:00.200", ["Background:SweepParallelism"] = "1" })
                    .Build());
                services.AddBackgroundJob<HangingJob>();
            },
            logs);

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(["beta"], swept.Slugs);

        meters.Poll();

        Assert.Equal(1, meters.Passes("HangingJob", BackgroundJobMetrics.Failed));

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);

        Assert.Contains("HangingJob", error.Message);
        Assert.Contains("alfa", error.Message);
    }

    [Fact]
    public async Task Deferred_work_that_ignores_its_token_is_abandoned_logged_and_the_queue_continues()
    {
        using var meters = new Meters();

        var logs = new LogRecorder();
        var signal = new Signal();

        await using var provider = Harness.Build(
            services =>
            {
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Background:DeferredTimeout"] = "00:00:00.200" })
                    .Build());
                services.AddDeferredWork();
            },
            logs);

        var queue = provider.GetRequiredService<DeferredWork>();

        queue.Enqueue("Tests.Hung", Tenant.None, (_, _) => new TaskCompletionSource().Task);
        queue.Enqueue("Tests.After", Tenant.None, (_, _) =>
        {
            signal.Record();

            return Task.CompletedTask;
        });

        await Harness.Run(provider, signal.Reached);

        meters.Poll();

        Assert.Equal(1, meters.Items("Tests.Hung", DeferredWorkMetrics.TimedOut));
        Assert.Equal(1, meters.Items("Tests.After", DeferredWorkMetrics.Succeeded));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("abandoned"));
    }

    [Fact]
    public async Task Abandoned_work_that_throws_later_is_logged_as_an_error_with_its_tenant()
    {
        var logs = new LogRecorder();
        var hung = new TaskCompletionSource();
        var signal = new Signal();

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(p => p.GetRequiredService<ResolvedTenancyProvider>());
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Background:DeferredTimeout"] = "00:00:00.200" })
                    .Build());
                services.AddDeferredWork();
            },
            logs);

        var queue = provider.GetRequiredService<DeferredWork>();

        queue.Enqueue("Tests.Hung", Tenant.For("alfa"), (_, _) => hung.Task);
        queue.Enqueue("Tests.After", Tenant.None, (_, _) =>
        {
            signal.Record();

            return Task.CompletedTask;
        });

        var logged = logs.Awaits(entry => entry.Level == LogLevel.Error && entry.Message.Contains("failed after it was abandoned"));

        _ = signal.Reached.ContinueWith(
            _ => hung.SetException(new InvalidOperationException("a real bug, just after the timeout")),
            TaskScheduler.Default);

        await Harness.Run(provider, logged);

        var entry = await logged;

        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("Deferred work", entry.Message);
        Assert.Contains("alfa", entry.Message);
    }

    [Fact]
    public async Task A_job_pass_that_throws_after_it_was_abandoned_is_logged_with_its_job_and_tenant()
    {
        var hung = new TaskCompletionSource();
        var signal = new Signal();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa,beta" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(p => p.GetRequiredService<ResolvedTenancyProvider>());
                services.AddSingleton(hung);
                services.AddSingleton(signal);
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Background:JobTimeouts:LateFaultJob"] = "00:00:00.200", ["Background:SweepParallelism"] = "1" })
                    .Build());
                services.AddBackgroundJob<LateFaultJob>();
            },
            logs);

        var logged = logs.Awaits(entry => entry.Level == LogLevel.Error && entry.Message.Contains("failed after it was abandoned"));

        _ = signal.Reached.ContinueWith(
            _ => hung.SetException(new InvalidOperationException("a real bug, just after the timeout")),
            TaskScheduler.Default);

        await Harness.Run(provider, logged);

        var entry = await logged;

        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Contains("LateFaultJob", entry.Message);
        Assert.Contains("alfa", entry.Message);
    }

    // A budget keyed by a simple name two jobs share would budget one of them by accident.
    [Fact]
    public async Task A_timeout_keyed_by_a_simple_name_two_jobs_share_stops_the_host()
    {
        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(new Gate());
            services.AddSingleton(new Twins());
            Harness.Settings(services, ("Background:JobTimeouts:PurgeJob", "00:00:01"));
            services.AddBackgroundJob<KitOne.PurgeJob>();
            services.AddBackgroundJob<KitTwo.PurgeJob>();
        });

        var refused = Assert.IsType<InvalidOperationException>(Record.Exception(() => Harness.Runner(provider)));

        Assert.Contains("JobTimeouts:PurgeJob", refused.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(KitOne.PurgeJob).FullName!, refused.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(KitTwo.PurgeJob).FullName!, refused.Message, StringComparison.Ordinal);
    }

    // Its full name names one of them: that one is cut at its budget and counted under its own
    // series, the other runs on.
    [Fact]
    public async Task A_timeout_keyed_by_a_full_name_budgets_that_job_alone()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var twins = new Twins();
        var logs = new LogRecorder();
        var one = typeof(KitOne.PurgeJob).FullName!;
        var two = typeof(KitTwo.PurgeJob).FullName!;

        await using var provider = Harness.Build(
            services =>
            {
                services.AddSingleton(gate);
                services.AddSingleton(twins);
                Harness.Settings(services, ($"Background:JobTimeouts:{one}", "00:00:00.200"));
                services.AddBackgroundJob<KitOne.PurgeJob>();
                services.AddBackgroundJob<KitTwo.PurgeJob>();
            },
            logs);

        try
        {
            await Harness.Run(provider, meters, one, passes: 1);
        }
        finally
        {
            gate.Open.TrySetResult();
        }

        meters.Poll();

        Assert.Equal(1, meters.Passes(one, BackgroundJobMetrics.Failed));
        Assert.Equal(0, meters.Passes(two, BackgroundJobMetrics.Failed));
        Assert.Equal(0, meters.Passes(nameof(KitOne.PurgeJob), BackgroundJobMetrics.Failed));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(one, StringComparison.Ordinal));
    }

    [Fact]
    public void A_job_timeout_outside_its_bounds_is_refused()
    {
        var options = new BackgroundOptions { JobTimeouts = { ["X"] = TimeSpan.Zero } };

        Assert.NotEmpty(options.Validate(new System.ComponentModel.DataAnnotations.ValidationContext(options)));
    }
}
