// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSail.Configuration;
using NSail.Data;
using NSail.Localization;
using NSail.Security;

namespace NSail.Background;

// One independent loop per registered job, so a slow or failing job delays only its own
// cadence and never another's. A per-tenant job's sweep runs at most SweepParallelism tenant
// passes at once, from a start that moves one tenant along the roster each tick: a slow tenant
// holds one of those seats and not every tenant after it, no tenant always waits last, and the
// job's load on the database never multiplies by the roster.
//
// A pass takes a Postgres advisory lock per job and tenant (JobLock), so a second replica over
// the same database skips a pass that overlaps its sibling's. Replicas tick on their own clocks,
// so the lock fences overlap and does not make a job run once per interval across replicas.
sealed class BackgroundJobRunner : BackgroundService
{
    readonly ConcurrentDictionary<Type, byte> _emptyRosterSaid = new();

    // The abandoned pass of each job and tenant: while it is still in flight the next tick skips
    // that tenant, so a hang costs one held scope and not one per tick.
    readonly ConcurrentDictionary<(Type Job, string Tenant), Task> _abandoned = new();

    // Its own signal beside the log lines, and not a duplicate of them: the export seam drops
    // every string attribute a log record carries (LogScrubber), so the line naming the job
    // reaches the backend with the job cut out of it and no alert could name what broke.
    readonly JobMeter _meter;

    readonly JobNames _names;

    // Per runner, never per process: a session holds its locks reentrantly, so two runners on one
    // session would not fence each other.
    readonly AdvisoryLocks _locks;

    readonly IServiceScopeFactory _scopes;
    readonly BackgroundJobs _jobs;
    readonly ILogger<BackgroundJobRunner> _logger;
    readonly TenantRoster? _tenants;
    readonly CultureInfo? _culture;
    readonly BackgroundOptions _options;

    // The roster is optional because only a mode that resolves tenants registers one, and this
    // runner is composed by every host: nothing registered means an install with a single scope,
    // which is what every job ran under before any of them were per-tenant.
    //
    // The configuration is optional for the harness that composes no host; a host always has
    // one, and it is where the install's language lives.
    public BackgroundJobRunner(
        IServiceScopeFactory scopes,
        BackgroundJobs jobs,
        ILogger<BackgroundJobRunner> logger,
        TenantRoster? tenants = null,
        IConfiguration? configuration = null)
    {
        _scopes = scopes;
        _jobs = jobs;
        _logger = logger;
        _locks = new AdvisoryLocks(logger);
        _tenants = tenants;
        _culture = configuration is null ? null : CultureInfo.GetCultureInfo(configuration.Load<LanguageOptions>().Default);
        _options = configuration is null ? new BackgroundOptions() : configuration.Load<BackgroundOptions>();
        _names = new JobNames(jobs.Types);
        _names.Refuse(_options);
        _meter = new JobMeter(_names);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // No loop, so the meter is told of no job and reports no series an alert could read as
        // late. The setting's name is in the template: the export seam drops string attributes.
        if (_options.JobsOff)
        {
            _logger.LogWarning("Background:JobsOff is true, so this host runs none of its background jobs and delivers no queued message.");

            return Task.CompletedTask;
        }

        return Task.WhenAll(_jobs.Types.Select(jobType => Loop(jobType, stoppingToken)));
    }

    public override void Dispose()
    {
        _meter.Dispose();

        base.Dispose();
    }

    async Task Loop(Type jobType, CancellationToken stoppingToken)
    {
        // Exactly what the request edge does (UseRequestLanguage), from the one place that has
        // no request: a job runs in the install's default language. Without it the loop runs
        // in the invariant culture, LanguageProvider seeds itself with "iv", and every send a
        // job makes looks for a template in a language nobody has — the reminder that never
        // reached a phone. Per loop, and so per async flow: nothing here outlives
        // the job or reaches a request.
        if (_culture is { } culture)
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        try
        {
            var declared = Declared(jobType);

            _meter.Scheduled(jobType, declared.Interval);

            using var timer = new PeriodicTimer(declared.Interval);

            var tick = 0L;

            // WaitForNextTickAsync waits before it ticks, so a loop that started with the
            // while would run its job for the first time one whole Interval after boot — an
            // hour of silence for BnaRateJob, six for HorizonJob. This tick runs once, up
            // front, before the timer is ever awaited.
            await Tick(jobType, declared.Tenancy, tick++, stoppingToken).ConfigureAwait(false);

            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await Tick(jobType, declared.Tenancy, tick++, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // Caught here rather than left to escape: the loops are joined by a WhenAll that
            // only completes at shutdown, so an exception thrown out of one would sit
            // unobserved in that task until the host stopped, and this job's silence would be
            // the only symptom.
            _logger.LogError(exception, "Background job {Job} could not be started and will not run.", _names[jobType]);

            // Counted as a failed pass because it is the one failure the gauges cannot carry:
            // a job that never got a cadence has no cadence to be late against, so it would
            // emit no roster and no overdue and the standing rules would never see it.
            _meter.Passed(jobType, succeeded: false);
        }
    }

    // One tick is one pass for an install-wide job and one pass per tenant for the other kind.
    // The job never enters a tenant itself: it is written as if there were one, and this is the
    // one place that decides how many there are.
    async Task Tick(Type jobType, TenancyScope tenancy, long tick, CancellationToken stoppingToken)
    {
        if (tenancy == TenancyScope.Install || _tenants is null)
        {
            _meter.Swept(jobType, passes: 1);

            var once = new Sweep();

            await Run(jobType, tenant: null, once, stoppingToken).ConfigureAwait(false);

            if (once.Current(rostered: 1))
            {
                _meter.Completed(jobType);
            }

            return;
        }

        IReadOnlyList<Tenant> roster;

        try
        {
            roster = await _tenants.Tenants(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The tenant roster could not be read, so background job {Job} ran for nobody this tick.", _names[jobType]);

            // The same number an empty roster reports, because it is the same outcome for the
            // job: this tick entered nobody. What tells the two apart is the error beside it.
            _meter.Swept(jobType, passes: 0);

            return;
        }

        // Said as the sweep starts, and said again below with what it actually entered. Twice on
        // purpose: a sweep cut short by shutdown — the stop ends the whole loop, at the pass in
        // flight or before the next tenant — would otherwise report no roster at all for that
        // tick, and a gauge that goes silent on a deploy is the one reading an alert cannot
        // interpret.
        _meter.Swept(jobType, roster.Count);

        if (roster.Count == 0 && _emptyRosterSaid.TryAdd(jobType, 0))
        {
            // Said once rather than every tick, because a per-tick repeat would bury the errors
            // this job's own failures are logged as — and once is enough even where the roster
            // is a file read every tick, which can empty again after it filled: the gauge above
            // is what reads a roster that comes and goes.
            _logger.LogWarning(
                "The tenant roster is empty, so per-tenant background job {Job} runs for nobody. An install whose rows belong to tenants declares them in Tenancy:Tenants and in the file Tenancy:TenantsFile names; one that connects per tenant has no provisioned database.",
                _names[jobType]);
        }

        var sweep = new Sweep();
        var start = roster.Count == 0 ? 0 : (int)(tick % roster.Count);

        // Each pass is awaited whole and its failure is its own, so a tenant that fails never
        // cuts the sweep. The bound is what keeps one job's load on the database from growing
        // with the roster; the rotating start is what keeps the same tenants from always waiting
        // behind the rest. The stop takes no further tenant.
        await Parallel.ForEachAsync(
                roster.Skip(start).Concat(roster.Take(start)),
                new ParallelOptions { MaxDegreeOfParallelism = _options.SweepParallelism, CancellationToken = stoppingToken },
                async (tenant, _) =>
                {
                    await Run(jobType, tenant, sweep, stoppingToken).ConfigureAwait(false);
                })
            .ConfigureAwait(false);

        // And the correction, because the roster is no longer the answer to what the gauge is
        // for: a suspended tenant is on the roster and is not swept. An install whose every
        // tenant is suspended reports zero, which is exactly what it is doing.
        _meter.Swept(jobType, sweep.Entered);

        if (sweep.Current(roster.Count))
        {
            _meter.Completed(jobType);
        }
    }

    // Its own async method, and that is load-bearing twice over: the tenant is entered on an
    // AsyncLocal, which an async method's execution context does not carry back to its caller,
    // so no other pass of the sweep starts from it — and the catch is per pass, so one tenant's
    // failure costs that tenant's tick and nobody else's.
    //
    // Files each outcome on the sweep, where a tenant is ENTERED when its pass ran, failed or was
    // yielded, and not when it is suspended: a failure is this job's problem and is counted, a
    // suspension is the install's answer about the customer and is not a pass at all.
    //
    // A pass a transient failure cut (a server restarting under it) runs again whole, on a fresh
    // scope and lock, after Transient's wait: a job is written to run again every interval, so
    // the pass it would have run next tick is the one it runs now. Counted and logged once, by
    // the attempt that ends it.
    //
    // A stopped host gets no further pass: a pass that ends as the host stops returns normally,
    // and the next tenant would be entered and run on a token already cancelled.
    async Task Run(Type jobType, Tenant? tenant, Sweep sweep, CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            stoppingToken.ThrowIfCancellationRequested();

            var (swept, retry) = await Attempt(jobType, tenant, sweep, attempt, stoppingToken).ConfigureAwait(false);

            if (retry is not { } wait)
            {
                if (swept)
                {
                    sweep.Enter();
                }

                return;
            }

            await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
        }
    }

    async Task<(bool Swept, TimeSpan? Retry)> Attempt(Type jobType, Tenant? tenant, Sweep sweep, int attempt, CancellationToken stoppingToken)
    {
        var key = (jobType, tenant?.Slug ?? string.Empty);
        var name = _names[jobType];

        if (_abandoned.TryGetValue(key, out var inFlight))
        {
            if (!inFlight.IsCompleted)
            {
                _meter.Passed(jobType, succeeded: false);
                sweep.Passed(succeeded: false);

                if (tenant is null)
                {
                    _logger.LogError("Background job {Job} skipped its tick: its abandoned pass is still running.", name);
                }
                else
                {
                    _logger.LogError(
                        "Background job {Job} skipped tenant {Tenant}: its abandoned pass is still running.",
                        name,
                        tenant.Slug);
                }

                return (false, null);
            }

            _abandoned.TryRemove(key, out _);
        }

        AsyncServiceScope? scope = null;
        ResolvedTenancyProvider? entered = null;
        IAsyncDisposable? held = null;
        var timeout = _options.TimeoutOf(name);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        Task? abandoned = null;

        // Counted once the pass is released, so a release that faults counts the pass failed
        // and never twice.
        bool? succeeded = null;

        try
        {
            scope = Scope();

            if (tenant is not null)
            {
                // Exactly what the request edge does (TenancyMiddleware), from the one place
                // that has no request — on a pool of the pass's own, emptied once it ends.
                entered = scope.Value.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>();
                entered.EnterInBackground(tenant);

                // And what the request edge asks next (TenantStateMiddleware): a customer the
                // install has suspended gets no work done on its rows either. Asked after Enter
                // because the state is read in the tenant's own scope, and before the job is
                // resolved so nothing of it runs.
                if (scope.Value.ServiceProvider.GetService<TenantStates>() is { } states
                    && await states.IsSuspended(stoppingToken).ConfigureAwait(false))
                {
                    sweep.Suspend();

                    return (false, null);
                }

                // The edge's first touch, only for a tenant one already reached: a deploy runs
                // its code on every tenant at once and its chain on each at its first request,
                // so a quiet tenant would run this pass on the schema before it. A tenant no
                // request has touched is not provisioned by a clock — its pass fails, loudly.
                // The host's token and not the budget, as at the edge: a chain cut off by one
                // job's timeout would be cut off again on every pass after it.
                if (scope.Value.ServiceProvider.GetService<TenantMigrator>() is { } migrator)
                {
                    await migrator.CatchUpCurrent(stoppingToken).ConfigureAwait(false);
                }

                if (scope.Value.ServiceProvider.GetService<TenantBootstrap>() is { } bootstrap)
                {
                    await bootstrap.CatchUpCurrent(stoppingToken).ConfigureAwait(false);
                }
            }

            // The budget covers the lock too: a sick database must not stretch the pass.
            budget.CancelAfter(timeout);

            // Under a mode that connects per tenant the lock sits on the maintenance database the
            // roster is read from: install-wide work has no install database (resolving the
            // DbContext is what throws), and a tenant's lock on the tenant's own database would
            // hold a session there per tenant the replica sweeps.
            var perTenant = scope.Value.ServiceProvider.GetService<TenancyOptions>() is { Connection: TenancyScope.Tenant };

            held = perTenant
                ? await JobLock.TryTakeOnCluster(
                        _locks,
                        scope.Value.ServiceProvider.GetService<TenantDatabases>(),
                        jobType,
                        tenant?.Slug ?? string.Empty,
                        budget.Token)
                    .ConfigureAwait(false)
                : await JobLock.TryTake(
                        _locks,
                        scope.Value.ServiceProvider.GetService<DbContext>(),
                        jobType,
                        tenant?.Slug ?? string.Empty,
                        budget.Token)
                    .ConfigureAwait(false);

            if (held is null)
            {
                // A sibling is doing this pass, or its hung lock holds it: the outcome is its own,
                // neither ok nor failed, so an alert can tell a replica that yields from one that
                // does nothing — and it does not put the overdue clock back, because this runner
                // cannot tell a sibling's pass from a sibling's hang.
                _meter.Skipped(jobType);

                if (tenant is null)
                {
                    _logger.LogDebug("Background job {Job} skipped a pass: another runner holds its lock.", name);
                }
                else
                {
                    _logger.LogDebug(
                        "Background job {Job} skipped tenant {Tenant}: another runner holds its lock.",
                        name,
                        tenant.Slug);
                }

                return (true, null);
            }

            // The token asks first; WaitAsync is what stops the sweep waiting for a job that
            // ignores it (a dead socket, a lock), which no token can interrupt.
            var pass = ((IBackgroundJob)scope.Value.ServiceProvider.GetRequiredService(jobType)).Run(budget.Token);

            try
            {
                await pass.WaitAsync(timeout + BackgroundOptions.Grace(timeout), stoppingToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (!pass.IsCompleted)
            {
                abandoned = pass;
                _abandoned[key] = pass;

                throw;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested && !pass.IsCompleted)
            {
                // The host stopped and the pass has not: it still uses its scope, so the scope
                // is released when the pass ends, as an abandoned one is.
                abandoned = pass;

                throw;
            }

            succeeded = true;

            return (true, null);
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested || exception is HostDisposedException)
        {
            throw;
        }
        catch (Exception exception) when (abandoned is not null || (exception is OperationCanceledException && budget.IsCancellationRequested))
        {
            // The budget fired, not the host and not the job's own cancellation: the pass is
            // counted failed so the sweep reaches the next tenant.
            succeeded = false;

            if (tenant is null)
            {
                _logger.LogError("Background job {Job} exceeded its budget of {Timeout} and was cut off; the runner continues on its next tick.", name, timeout);
            }
            else
            {
                _logger.LogError(
                    "Background job {Job} exceeded its budget of {Timeout} for tenant {Tenant} and was cut off; the sweep continues with the next tenant.",
                    name,
                    timeout,
                    tenant.Slug);
            }

            return (true, null);
        }
        catch (Exception exception) when (Transient.RetryAfter(exception, attempt) is { } wait)
        {
            if (tenant is null)
            {
                _logger.LogWarning(exception, "Background job {Job} met a transient database failure and runs its pass again.", name);
            }
            else
            {
                _logger.LogWarning(
                    exception,
                    "Background job {Job} met a transient database failure for tenant {Tenant} and runs its pass again.",
                    name,
                    tenant.Slug);
            }

            return (true, wait);
        }
        catch (Exception exception)
        {
            succeeded = false;

            // Every occurrence, not the first one only. A job failing on a minutes-scale
            // cadence is not log spam, and degrading the repeats to Debug — the shape used
            // for deliberate degradations elsewhere — is how a broken job stays broken with
            // nobody looking.
            if (tenant is null)
            {
                _logger.LogError(exception, "Background job {Job} failed; the runner continues on its next tick.", name);
            }
            else
            {
                _logger.LogError(
                    exception,
                    "Background job {Job} failed for tenant {Tenant}; the sweep continues with the next tenant.",
                    name,
                    tenant.Slug);
            }

            return (true, null);
        }
        finally
        {
            // Caught here: a fault out of the finally would replace the pass's outcome and end
            // the job's loop as one that could not be started.
            try
            {
                try
                {
                    await Abandonment.Release(scope, abandoned, held, _logger, "Background job " + name, tenant?.Slug).ConfigureAwait(false);
                }
                finally
                {
                    // After the scope gave its connections back, and even where it faulted doing
                    // so: an abandoned pass's still in use closes when it ends.
                    entered?.ReleaseConnections();
                }
            }
            catch (Exception exception)
            {
                succeeded = false;

                if (tenant is null)
                {
                    _logger.LogError(exception, "Background job {Job} could not release its pass; the runner continues on its next tick.", name);
                }
                else
                {
                    _logger.LogError(
                        exception,
                        "Background job {Job} could not release its pass for tenant {Tenant}; the sweep continues with the next tenant.",
                        name,
                        tenant.Slug);
                }
            }

            if (succeeded is { } outcome)
            {
                _meter.Passed(jobType, outcome);
                sweep.Passed(outcome);
            }
        }
    }

    (TimeSpan Interval, TenancyScope Tenancy) Declared(Type jobType)
    {
        using var scope = Scope();

        var job = (IBackgroundJob)scope.ServiceProvider.GetRequiredService(jobType);

        if (job.Interval <= TimeSpan.Zero)
            throw new InvalidOperationException($"Background job {_names[jobType]} declares a non-positive Interval ({job.Interval}) — a cadence is what the runner has to schedule on.");

        return (job.Interval, job.Tenancy);
    }

    // The one place a job's session is decided. A job acts for nobody, so the deny-by-default
    // gate would refuse every send it makes with the anonymous default; Session.System() is
    // the seam NSail.Security already carries for exactly this, short-circuited to allowed
    // inside SecurityManager rather than modelled as a role or an audience to be granted.
    //
    // It holds no OrganizationId, no PartyId and no memberships. A job passes every id
    // explicitly in the messages it sends and must never lean on ambient organization
    // context: a handler or an audience keyed on @current sees nothing here.
    AsyncServiceScope Scope()
    {
        var scope = HostScopes.Create(_scopes);

        scope.ServiceProvider.GetRequiredService<SessionProvider>().Session = Session.System();

        return scope;
    }

    // One sweep's outcomes, filed by passes that run at once.
    sealed class Sweep
    {
        int _entered;
        int _succeeded;
        int _failed;
        int _suspended;

        public int Entered => Volatile.Read(ref _entered);

        public void Enter()
        {
            Interlocked.Increment(ref _entered);
        }

        public void Passed(bool succeeded)
        {
            Interlocked.Increment(ref succeeded ? ref _succeeded : ref _failed);
        }

        public void Suspend()
        {
            Interlocked.Increment(ref _suspended);
        }

        // Whether the job is current after this sweep, which is what puts its overdue clock back:
        // no pass failed and one succeeded, or the install suspended every tenant it holds. A
        // yielded pass is neither, so a sweep the siblings held whole keeps the clock running.
        public bool Current(int rostered)
        {
            return Volatile.Read(ref _failed) == 0
                && (Volatile.Read(ref _succeeded) > 0 || (rostered > 0 && Volatile.Read(ref _suspended) == rostered));
        }
    }
}
