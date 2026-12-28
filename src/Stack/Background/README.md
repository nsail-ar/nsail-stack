# Background

Work that runs outside a request, in two shapes: **recurring jobs** that a runner invokes on a
cadence, and **deferred work**, an in-memory fire-and-forget queue for what a handler should not
wait on. Both run as the system session, in the install's default language, and both are
tenant-aware: the runner enters the tenant, the work never does.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.Background` | `IBackgroundJob`, `AddBackgroundJob<T>`, `DeferredWork`, `AddDeferredWork`, the runners and their metrics | Kits that ship a job, hosts; `NSail.Telemetry` subscribes its meters |

## Use it

```xml
<PackageReference Include="NSail.Background" Version="$(NSailStackVersion)" />
```

A job, contributed by the kit that ships it from that kit's own composition method:

```csharp
public sealed class ExpireInvitesJob : IBackgroundJob
{
    public TimeSpan Interval => TimeSpan.FromMinutes(5);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        // resolve the DbContext here, from the scope's provider, never in the constructor
    }
}

services.AddBackgroundJob<ExpireInvitesJob>();
```

Deferred work:

```csharp
services.AddDeferredWork();

deferred.Enqueue("Acme.Orders.Confirm", tenant, async (services, cancellationToken) =>
{
    // a mail, a template: resolved from services, a scope of its own
});
```

## Configuration

The runners read three things from the host:

| Source | Used for |
|---|---|
| `Background` (`BackgroundOptions`) | `JobsOff` (default `false`) set to `true` runs no job at all, below. `JobTimeout` (default 5 min) is the budget of one pass of a job, one tenant's for a per-tenant job; `JobTimeouts` overrides it per job, keyed by the job type's simple name, or by its `Type.ToString()` (the full name, a generic's arguments included) where two registered jobs share the simple one (a key by that shared simple name stops the host); `DeferredTimeout` (default 30 s) is a deferred item's. Each is 1 ms to 1 day; outside that the host does not start. `SweepParallelism` (default 2, 1 to 64) is how many tenant passes of one job's sweep run at once; 1 sweeps them one after another. |
| `Language:Default` | The culture every job pass and every deferred item runs in, since no request sets one. Absent configuration keeps the ambient culture. |
| `Tenancy` (`NSail.Data`) | The roster a per-tenant job sweeps (`Tenancy:Tenants`, `Tenancy:TenantsFile`, or the provisioned databases under a per-tenant connection). Under `SingleDb` a declared roster also refuses a request's slug off it with a 404 ([Data](../Data/README.md)). |

**Jobs** (`IBackgroundJob`):

| Member | Meaning |
|---|---|
| `Interval` | How often `Run` is invoked; must be positive. Read once, before the first tick. |
| `Tenancy` | `TenancyScope.Tenant`: one pass per tenant on the roster, each in its own scope with that tenant entered. `TenancyScope.Install`: one pass for the install. No default. |
| `Run` | One tick's work. The job decides what is due ("run often, ask what expires"). |

- `AddBackgroundJob<T>()` calls `AddSecurity()`, registers the job scoped and adds one hosted
  runner however many jobs are contributed. Registering the same job twice does not double its
  loop.
- `Background:JobsOff` set to `true` is for an install that is a copy of another, whose reminders,
  invoices and charges would go out twice. No job runs, at startup or later, per tenant or
  install-wide; the host says so in one Warning at startup, and no job reports a metric, so no
  alert reads it as late. It is all or nothing and read at startup; the section is validated all
  the same. Deferred work still runs, because a person's act asked for it. The durable queue's
  drain is a job, so a `[Queue]` message, copied or newly sent, waits in its row until the install
  runs with its jobs on.
- Each job has its own loop and, unless `JobsOff` is set, runs once at startup, then every `Interval`. A per-tenant job's
  tick runs `SweepParallelism` tenant passes at once and starts one tenant further along the
  roster than the tick before, so a slow tenant holds one seat and not every tenant after it, and
  no tenant always waits last. A failing pass is logged and counted; the loop continues. A suspended tenant is skipped, neither a pass nor a
  failure. Before a tenant's pass the runner brings it up to the chain (`TenantMigrator`) and the
  seed (`TenantBootstrap`) when a request already touched it; one never touched is not
  provisioned, and a catch-up that throws fails that tenant's pass.
- A pass past its budget has its token cancelled and, after a short grace, is abandoned: counted
  failed, logged with job and tenant, and the sweep goes on to the next tenant. A job that ignores
  its token keeps running, with its scope held open until it ends, so honour it. Its fault after
  the abandonment, and a scope or lock that faults on release, are logged at Error with job and
  tenant. While it runs, the
  tenant's later ticks are skipped, each counted failed and logged, so a hang holds one scope, not
  one per tick. Keep a job's budget below `Queue:Lease` (or the lease above the budget), or an
  abandoned drain pass leaves rows another drain claims again. A job
  that stops on its own cancellation or timeout is logged as the failure it threw. A pass still
  running when the host stops keeps its scope and lock until it ends too, and the loop ends
  quietly; a stopped host starts no further pass, so a sweep enters no tenant it had left. A host
  disposed before it stopped (a failed start, a timed-out shutdown) ends the loop the same way at
  the next pass: a scope its disposed provider refuses is the host's end, not a failure, so the
  tenants after it are neither run nor logged nor counted. A pass whose scope or lock faults on
  release is counted failed and logged at Error with the exception; the loop goes on to its next
  tick.
- A job must be constructible with no tenant entered: anything that needs one (a `DbContext`) is
  resolved inside `Run`. A job that is not logs "could not be started" and never runs again in that
  process.
- The session is `Session.System()` with no organization, party or memberships, so ids travel in
  the messages the job sends.
- A pass holds a Postgres advisory lock per job and tenant until the pass ends (an abandoned one,
  until it does). The runner's locks share one connection per connection string (`AdvisoryLocks`)
  while any is held, so however many jobs a host composes, its locks cost one connection of the
  pool its jobs draw from and never the connections the jobs wait for. The key names the job by
  its full type name, so two kits' jobs of one simple name are two jobs; config, logs and metrics
  keep the simple name unless another registered job shares it, and then use the full name as
  `Type.ToString()` writes it (a generic's arguments included), which is the `JobTimeouts` key. A
  second replica over the same database skips a pass that overlaps it: counted `skipped`, neither
  ok nor failed, and it does not put the overdue clock back (a sibling's hung lock looks the same).
  The lock fences overlap only — replicas tick on their own clocks, so a job still runs once per
  replica per interval. Under a per-tenant connection every pass locks on the cluster's maintenance
  database, under a key of the cell's `{product}_{cell}_` prefix, the job's full name and the
  tenant (none for install-wide work), so neighbouring cells and products do not fence each other
  and no lock session sits on a tenant database. A tenant pass's own connections ride a pool apart
  from the requests' (`ResolvedTenancyProvider.EnterInBackground`), emptied when the pass ends, and
  the lock a tenant's catch-up takes over its chain rides that pool too, so a replica holds no
  idle connection to a tenant database on background work's account. A host with no Npgsql `DbContext` takes no lock. The durable queue's drain is
  a job like any other, so a tenant's drain runs on one replica at a time and a sibling yields its
  pass. A pooled session the server already ended (a restart, a terminate) does not cost the pass:
  Npgsql empties the pool when that session breaks, and the lock asks once more on a fresh one.
  A pass a restart cuts (`Transient.Is`) runs again whole on a fresh scope and lock, after a wait of
  seconds, and logs a Warning; any other failure, or one past the last wait, fails the pass at
  Error. The locks a session held die with
  it, so every pass holding one on the runner's shared session when it ends is unfenced until it
  ends, and the drop is logged at Warning naming the jobs and tenants that held one.

**Deferred work** (`DeferredWork`):

- `Enqueue(kind, tenant, work)` returns at once. `kind` is a short stable metric tag, not a
  sentence. The tenant is re-entered on the item's own scope.
- One consumer, one item at a time, each with a `DeferredTimeout` budget; a failure or timeout is
  logged and counted and the queue continues. Work that ignores its token is abandoned after a
  short grace and logged; if it faults later, that is logged at Error with its tenant. Its scope stays open until it ends and the queue moves on at once, so
  an item that ignores its token holds a scope (and what it resolved, a connection included) for
  as long as it hangs, one per such item and with no ceiling: honour the token. An item still
  running when the host stops keeps its scope until it ends the same way, an item queued behind
  it does not run, and the queue ends on any stop of its runner without a failure, one that comes
  while the host still starts and a host disposed without its `StopAsync` included: one disposed
  before it stopped ends the queue at the next item, which is neither logged nor counted. An item
  whose scope faults on release is counted failed and logged at Error.
- The queue is in memory: an item queued when the process dies is lost. Work that must survive
  goes through a `[Queue]` message instead ([Messaging](../Messaging/README.md)).
- `DrainAll(scopes, ct)` runs everything queued inline, for test hosts that start no runner;
  unlike the runner it lets exceptions escape.

**Metrics.** Names are public constants, so subscribers and alert rules derive from them:

| Meter | Instrument | Tags |
|---|---|---|
| `BackgroundJobMetrics.MeterName` (`NSail.Background`) | `Passes`, `Roster`, `Overdue` (intervals since a sweep last ended current: no pass failed and one completed, or every rostered tenant suspended) | `nsail.job` (the simple name, `Type.ToString()` where two jobs share it); `Passes` also `nsail.outcome` (`ok`/`failed`/`skipped`) |
| `DeferredWorkMetrics.MeterName` (`NSail.Background.Deferred`) | `Completed` | `nsail.deferred.kind`, `nsail.outcome` (`ok`/`failed`/`timeout`) |

Failures are metrics because log attributes that are strings are dropped at export; an alert has to
name what broke.

## How it fits

- [Data](../Data/README.md): `TenancyScope`, `Tenant`, `TenantRoster` and the tenant state check come
  from there.
- [Security](../Security/README.md): the system session.
- [Telemetry](../Telemetry/README.md): subscribes both meters; `AddBaseWebApi` composes it.
- [Configuration](../Configuration/README.md) and [Localization](../Localization/README.md): the
  language.
- [Messaging](../Messaging/README.md): the durable `[Queue]` drain is itself a per-tenant job.

## Going deeper

- Doctrine: [data-tenancy.md, Background jobs](../../../plugins/nsail-stack/doctrine/data-tenancy.md#background-jobs-the-runner-sweeps-the-job-says-whose-the-work-is),
  [baseservices.md, Telemetry](../../../plugins/nsail-stack/doctrine/baseservices.md#telemetry)
- Tests: [test/Stack/Background](../../../test/Stack/Background)
