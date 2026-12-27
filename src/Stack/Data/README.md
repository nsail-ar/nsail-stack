# Data

EF Core over PostgreSQL, set up once for the whole model. A host calls one registration, a
`DbContext` applies the kits' model slices and the Stack's rules (row version, collation,
personal-data comment, tenant column, org filter) over every entity, and a handler injects
`DbContext` and uses `Set<T>()` — no repository layer, no typed `DbSet` properties.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.Data` | `AddDataAccess`, `ApplySetups`, `IDbContextSetup`, `IVersioned`, `IAudited`, tenancy (`TenancyOptions`, `TenancyProvider`, `ITenanted`, `IInstallScoped`), the org filter, `EntityMapper`, `ToDataPageAsync` (the paging seam), migration helpers | Data (entities, the context), Web (host) |
| `NSail.Data.Testing` | `HandlerHost` (real pipeline over a throwaway Postgres database), `TestDatabase`, `Sessions`, `TenantPolicyAudit` | test projects |

`NSail.Data` depends on `NSail.Mapping` and the messaging runtime, so a Data project gets the
mapper annotations through it.

## Use it

The Data project references `NSail.Data`; the context applies every registered setup:

```csharp
public class AppDbContext : DbContext, ITenanted, IHasOrgScope
{
    readonly IEnumerable<IDbContextSetup> _setups;
    readonly TenancyProvider _tenancy;
    readonly OrgScopeProvider _orgs;

    public AppDbContext(DbContextOptions<AppDbContext> options, IEnumerable<IDbContextSetup> setups,
        TenancyProvider? tenancy = null, OrgScopeProvider? orgs = null)
        : base(options)
    {
        _setups = setups;
        _tenancy = tenancy ?? TenancyProvider.Install;
        _orgs = orgs ?? OrgScopeProvider.Ambient;
    }

    public Guid? TenantId
    {
        get { return _tenancy.RowKey; }
    }

    public OrgScope OrgScope
    {
        get { return _orgs.Current; }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseAuditStamps();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.ApplyTenancy();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplySetups(this, _setups);
    }
}
```

A kit or app contributes its slice of the model with `IDbContextSetup` and registers it:

```csharp
public sealed class DbContextSetup : IDbContextSetup
{
    public void Configure(ModelBuilder modelBuilder) { /* explicit Entity<T>() calls */ }
}

services.AddDbContextSetup<DbContextSetup>();
```

The host replaces `AddDbContext` with one call and applies migrations after `Build()`:

```csharp
services.AddDataAccess<AppDbContext>(connectionString, configuration.Load<TenancyOptions>());

var app = builder.Build();
await app.ApplyMigrations<AppDbContext>();
```

`AddDataAccess` registers a scoped `IDbContextFactory<TDbContext>` (the connection comes from the
scope's `TenancyProvider`), enlists the context in the ambient unit of work and registers
`EntityMapper`. A null `tenancy` is `Tenancy:Mode = None`.

It also rides a Postgres restart with nothing to configure: every connection it opens waits out a
server that refuses it for a few seconds (`Transient.Open`), an outermost send a restart cut
while its unit began runs again whole (one cut inside its handler reaches its caller), and EF's own report of a failed command, query, save or
transaction is logged at Warning — the exception it copies is logged as an error where it ends.
What is retried and what is not: [data.md](../../../plugins/nsail-stack/doctrine/data.md#a-database-restart).

## Configuration

**Connection string.** Yours to bind (the Sample reads `Sample:ConnectionString`). Passed through
`ConnectionStrings.Complete`, which fills a missing `Password` from `PGPASSWORD`, a missing
`Username` from `PGUSER` (`postgres` when unset), and repoints `Host`/`Port` from
`PGHOST`/`PGPORT`; an explicit `Password=` wins.

**`Tenancy` section** (`TenancyOptions`, loaded with `configuration.Load<TenancyOptions>()`):

| Key | Default | Meaning |
|---|---|---|
| `Mode` | `None` | `None`: one customer, install's own database. `MultiDb`: a database per tenant (`{Product}_{Cell}_{tenant}`). `SingleDb`: one database, a `TenantId` column on every entity |
| `Product`, `Cell` | none | Required under `MultiDb`; lowercase alphanumerics and hyphens, refused at startup otherwise |
| `Tenants` | none | Comma-separated slugs: the roster background jobs sweep and requests are checked against. Only read under `SingleDb` |
| `TenantsFile` | none | A file with one slug per line, unioned with `Tenants` and read again when its last-write time or length changes; replace it atomically. Named but unreadable fails the request |
| `StateCacheSeconds` | `120` | How long this process holds a tenant's state; range 1 to 3600 |
| `SupportContact` | none | Shown as a line on the suspended page |
| `ProxySecret` | none | When set, a request must carry it in `X-Proxy-Secret` (the proxy writes it) or is refused 403 before any tenant is resolved; unset outside Development, a host that resolves tenants refuses to start, naming the key |
| `DatabaseHitSeconds` / `DatabaseMissSeconds` | `30` / `5` | How long MultiDb remembers that a tenant database exists / does not; a tenant provisioned meanwhile is served once the miss window lapses, and a database dropped or moved still resolves until the hit window lapses (the request then fails on connect, not 404) |
| `RequireRowSecurity` | `false` | Refuse to start if the Postgres role can bypass the tenant row policies. Valid only under `SingleDb` |

Under `SingleDb`, a cell that declares a roster (either key) answers 404 to a slug not on it and
plants nothing; one that declares none serves every well-formed slug.

`Connection` and `Rows` are derived from `Mode`, never written. Under `SingleDb` the connection
string may not set Npgsql `No Reset On Close`; startup refuses it (Npgsql itself refuses a
`Multiplexing` key).

**Registrations**

| Call | Does |
|---|---|
| `AddDbContextSetup<T>()` | Adds a kit's `IDbContextSetup` |
| `AddTenantSeed<T>()` | An `ITenantSeed`: ordered, named, run-once `TenantSeedStep`s planted on a tenant's first touch (`SingleDb`) |
| `AddTenantCache<T>()` | An `ITenantCache` that forgets a tenant after its first touch |
| `AddWellKnownRows(ids)` | Frozen ids code names by constant; `TenancyProvider.Row(id)` translates them per tenant |
| `AddInstallScopedRows(ids)` | Ids of seeded `IInstallScoped` rows, so `TenancyProvider.Owned(id)` leaves them alone |
| `SetDefaultDbContext<T>()` / `AddUnitOfWork()` | Called by `AddDataAccess`; for a host that composes its context another way, which registers `T` itself — `DbContext` resolves to that same instance |

**Model rules**, applied by `ApplySetups` to every entity:

| Declaration | Effect |
|---|---|
| `IVersioned` (`uint Version`) | Optimistic concurrency token (Postgres `xmin`, no column). `db.ExpectVersion(entity, version)` rides the caller's version into the `UPDATE`; a stale one answers a 409 `Conflict`. Zero means no token |
| `IAudited` (`CreatedAt`, `UpdatedAt`) | Stamped on save by `UseAuditStamps()`; handlers never assign them |
| `IInstallScoped` | Marks reference data the install shares: no tenant column, no filter |
| `IOrgScoped` | Puts the org filter on an entity: reads narrow to the branches in `OrgScope`. `OrgScope.Everywhere` (the default) and `OrgScope.Of(ids)`; `OrgScopeProvider.Enter` and `ReadEverywhere` set it |
| `[CaseSensitive]` | Opts a text column out of the case- and accent-insensitive collation every text column gets (needs PostgreSQL 18+) |
| `[Personal(PersonalData.X)]` / `[NotPersonal]` | Every text column declares one; the kind is written to the column comment |
| `HasSearchKey(x => new { x.First, x.Last }, x => new { x.Document, x.Phone })` | In the kit's `IDbContextSetup`: adds the generated columns `SearchKey` (the text columns folded: lowercase, no accents, the stroked letters to their base, ß æ œ expanded) and `SearchNumbers` (each number column's digits), the `pg_trgm` and `btree_gin` extensions and a GIN index the tenant leads. `query.Search(term)` filters by it: a name by every word, a number by its digits as a whole — as typed, a word like any other, where the entity declared no numbers. The numbers argument is optional. The two columns wear no `[Personal]`/`[NotPersonal]`: a personal-data sweep skips them by `SearchKeys.IsKey(property)` |

**Transaction locks** (`TransactionLocks`, on the context, inside its current transaction; held until it ends):

| Call | Takes |
|---|---|
| `db.LockRowAsync<T>(id)` / `db.LockRowsAsync<T>(ids)` | `FOR UPDATE` on the rows with those primary keys, in one statement in key order; table, schema and column from the model |
| `db.LockRowsAsync<T, TKey>(x => x.Prop, values)` | The same over another mapped property |
| `mode: RowLockMode.Shared` | `FOR SHARE` instead: shared holders proceed together, an exclusive one waits for them |
| `db.LockKeyAsync(key)` / `db.LockKeysAsync(keys)` | `pg_advisory_xact_lock(hashtextextended(key, 0))`, many in one statement in hash order |

Outside a transaction they throw. `AdvisoryLock` / `AdvisoryLocks` are the session locks, held past
a transaction on a connection of their own.

**Migrations.** A search key's migration needs no backfill: adding a generated column computes it
for every existing row. `migrationBuilder.AddTenantPolicies("Table")` walls a tenant-scoped table with a
Postgres row-level security policy, in the migration that creates it; `DropTenantPolicies` brackets
a data migration that must touch tenants' rows. Scaffold migrations with the Data project as its own
startup project.

**Stack tables.** `ApplySetups` also maps `AppliedSeedSteps`, `TenantStates` (status, plan,
entitlements, the request a tenant is born with, suspension window; written from outside the
app) and `DeclaredFeatures`, so a migration for them lands in your app's chain.

**Tests** (`NSail.Data.Testing`). `TestDatabase` connects to `Host=localhost` as the user
`PGUSER` names (`postgres` when unset), starts every session in the install's own tenant (a
fixture that writes another tenant's row is refused by its policy under a role that is not a
superuser), and caps live fixtures per server (default 4 among every run; a run
that declares more in `NSAIL_TESTDB_CONCURRENCY` counts its own apart, so it never takes the default's
turns). A `PGUSER` that is not a superuser is `CREATEDB CREATEROLE` and a
member of `pg_signal_backend`, which a forced drop needs to end the autovacuum worker; why a
shared machine names one: [testing.md](../../../plugins/nsail-stack/doctrine/testing.md).
`HandlerHost.Start(prefix, context, compose)` migrates a throwaway database and sends through the
real pipeline with the security gate on; `Sessions.User(partyId)` builds a session.
`TenantPolicyAudit.Unwalled(db)` lists tenant-scoped tables a migration forgot to wall.

## How it fits

- Messaging: the context is the unit of work every outermost send opens ([../Messaging/README.md](../Messaging/README.md)).
- Mapping: `EntityMapper` runs the generated mappers over the scope's context ([../Mapping/README.md](../Mapping/README.md)).
- Security: the org filter follows the message's organization field and the policy that vetted it; `TenantState.Entitlements` is read through `Entitlements` ([../Security/README.md](../Security/README.md)).
- BaseServices: the tenancy middleware resolves the tenant from the `X-NSail-Tenant` header and fills the provider ([../BaseServices/README.md](../BaseServices/README.md)).
- Background: jobs enter one tenant per scope, from `TenantRoster` ([../Background/README.md](../Background/README.md)).

## Going deeper

- Doctrine: [data.md](../../../plugins/nsail-stack/doctrine/data.md), [data-tenancy.md](../../../plugins/nsail-stack/doctrine/data-tenancy.md), [testing.md](../../../plugins/nsail-stack/doctrine/testing.md)
- Guide: [mapping.md](../../../docs/mapping.md), [getting-started.md](../../../docs/getting-started.md)
- Sample: [NSail.Sample.Data](../Sample/NSail.Sample.Data)
- Tests: [NSail.Data.Tests](../../../test/Stack/Data/NSail.Data.Tests), [NSail.Data.Testing.Tests](../../../test/Stack/Data/NSail.Data.Testing.Tests)
