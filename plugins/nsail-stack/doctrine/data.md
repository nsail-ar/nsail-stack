# Data access

How NSail persists data in a semi-modular monolith. This page is the entry point; the tenant
wall, the org filter, tenant resolution and background-job tenancy are in
[data-tenancy.md](data-tenancy.md) (routed from Tenancy, below).

---

## Model

One database, one app `OpticalDbContext`, modular configuration per kit and app. The Stack owns
the extensions; kits own entities; apps own the context, composition, migrations and seeds.

```
Stack/NSail.Data              → IDbContextSetup, DbContextExtensions
Kits/{Kit}/NSail.{Kit}.Data   → entities + DbContextSetup + Add{Kit}Data
Apps/{App}.Data               → OpticalDbContext, migrations
App host (Web)                → AddDataAccess (context factory + SetDefaultDbContext)
```

Handlers inject `DbContext` (or the concrete `OpticalDbContext`) and use `Set<T>()` — no typed
`DbSet` properties on the context, no repository layer.

---

## Stack: NSail.Data

Infrastructure only. No domain entities, no shared DbContext type.

| Type | Role |
|---|---|
| `IDbContextSetup` | Kit/app registers EF model configuration |
| `Setup.AddDbContextSetup<T>` | Registers a kit's `IDbContextSetup` in DI |
| `DbContextExtensions.ApplySetups` | Applies `IDbContextSetup` instances to a `ModelBuilder`, then the Stack's own three tables (seed history, tenant state, declared features) and the model-wide rules (search keys, row version, collation, personal-data comment, tenant column, org filter) |
| `DbContextExtensions.ApplyTenancy` | What a product's context states in `ConfigureConventions` — see Tenancy |
| `DbContextExtensions.SetDefaultDbContext<T>` | `DbContext` resolves to the scope's registered `T` (one instance) for handler injection |
| `Setup.AddDataAccess<T>` | The tenancy seam plus the app's context — what a host calls instead of `AddDbContext` |
| `TenancyOptions` / `TenancyProvider` / `Tenant` / `ITenanted` | The seam itself — see Tenancy |
| `TenantRoster` | Who the install's tenants are: what a sweep enters, and under `SingleDb` what a request's slug must be on — data-tenancy.md |
| `IInstallScoped` / `ITenantSeed` | What a tenant does NOT own, and what it is born with — data-tenancy.md |
| `TenantSeedStep` / `AppliedSeedStep` | One named step of that seed, and the tenant's history of which it has run — one of the Stack's three tables (data-tenancy.md, First touch bootstraps) |
| `TenantState` / `TenantStates` / `TenantStateMemo` | What the install records ABOUT a tenant — whether it is served, why, until when, and which plan it is on, written from outside the app — the scoped reader of it, and what holds that reading for minutes: the second Stack table (data-tenancy.md, The install's own record) |
| `DeclaredFeature` | The entitlement keys this build declares, published by the install at startup for whoever writes the bag above — the third Stack table, and the only one the app writes outwards (data-tenancy.md, What this build declares) |
| `WellKnownRows` / `TenancyProvider.Row` | The ids code names by constant, and which scope's copy one means (data-tenancy.md, A frozen id) |
| `[Personal]` / `[NotPersonal]` / `PersonalDataComment` | What a column holds about a person, declared on the property and carried to the column's comment — see Provider |
| `PagedQueryExtensions.ToDataPageAsync` | The seam every paged list reads through: counts on the first page or without a `KnownTotal`, see Paged lists count once |
| `SearchKeys` (`HasSearchKey`, `Search`) | The indexed search seam: a folded key the database computes, its trigram index, and the term helper — see Indexes |
| `Transient` (`Is`, `RetryAfter`, `Open`) | Which failures a database restart produces, the bounded wait before the unit they cut runs again — an open, an operation whose handler had not started, a pass — and an open that waits it out — see A database restart |

Connection string: app `{App}Options` with `[Required] ConnectionString`, loaded via
`configuration.Load<OpticalOptions>()` from `NSail.Configuration`. See
[types.md](types.md#nsailconfiguration).

### Tenancy

**A tenant is a customer inside an install, not the install itself.** An install states its
mode in `Tenancy:Mode`; nothing else about tenancy is written by a product:

| `Tenancy:Mode` | Connection | Rows |
|---|---|---|
| `None` (absent means this) | install | install |
| `MultiDb` | tenant | install |
| `SingleDb` | install | tenant |

**A mode is a preset of two independent switches, never a three-branch `if`** — `Connection`
and `Rows` on `TenancyOptions` are derived separately, so the quadrant no mode names (sharding)
stays representable without being built, and nothing downstream reads `Mode`. Both switches are
implemented. The `Connection` switch keeps one refusal: a scope that reached a `DbContext` with
no tenant resolved, which would otherwise be served the install's own database.

`AddDataAccess<TDbContext>(connectionString, tenancy = null)` is the whole host-side surface —
a null `tenancy` *is* `None`, so a plain install composes as
`AddDataAccess<TDbContext>(connectionString)`. It registers the seam, registers a **scoped
`IDbContextFactory<TDbContext>`** that asks that scope's `TenancyProvider` for the connection,
sources the scoped context from that factory, and calls `SetDefaultDbContext<TDbContext>()`. The
factory is scoped rather than singleton because resolution is per request, and it is a factory
rather than a bound string because a Blazor circuit outlives the request that opened it. The
migrations assembly is derived from the context's own assembly, never named.

`TenancyProvider` is the one injected service: `Current` answers the `Tenant` (slug, database,
row key, whether one is resolved at all) and `ResolveConnection` the connection the work runs
on. The default answers `Tenant.None` and, under `None`, the install's own completed string, so an install that
states nothing behaves as if the seam did not exist. A host that resolves tenants replaces the
provider. `RequestOrganizationProvider` has the same shape and is **not** this seam: it brands an
anonymous page and is never a tenant selector.

The rest lives in [data-tenancy.md](data-tenancy.md), under these headings:

- **The tenant is a column EF puts on every entity** — `SingleDb`'s shadow `TenantId`, filter,
  stamp and tenant-leading indexes; the primary key does not move; `IgnoreQueryFilters` is
  refused; an unresolved scope reads nothing.
- **The second wall: a policy Postgres enforces** — `TenantPolicies`, `TenantSession`,
  `migrationBuilder.AddTenantPolicies`, `FORCE ROW LEVEL SECURITY`, `Tenancy:RequireRowSecurity`,
  `TenantPolicyAudit`.
- **The install's own rows, and the one law that decides which they are** — `IInstallScoped`;
  an entity a tenant can WRITE is the tenant's; the directional FK law.
- **The org is the other axis** and **The org filter: a subtree WHERE no handler writes** —
  `IOrgScoped`, `OrgFilter`, the message-named subtree, `OrgScope.Everywhere`.
- **First touch bootstraps** — `TenantBootstrap`, `ITenantSeed`, `AppliedSeedStep`,
  `AddTenantCache<T>`.
- **A frozen id is a row's NAME** — `TenancyProvider.Row`, `WellKnownRows`.
- **A document is a caller too** — `TenancyProvider.Owned`, `PackLoader`.
- **Caddy assigns the tenant, Postgres is the registry** — `X-NSail-Tenant`,
  `TenancyMiddleware`, `TenantSlug.Normalize`, and under `SingleDb` the declared roster.
- **The credential is stamped, and checked on every request** — the `tenant` claim,
  `TenantClaimMiddleware`, `AmbientTenant`, `TenantMigrator`.
- **The install's own record of a tenant** — `TenantState`, `TenantStates`, `TenantStateMemo`,
  `TenantStateMiddleware`, the suspended page.
- **What this build declares** — `DeclaredFeature`, `FeaturePublisher`, the contract table the
  writer of that bag reads from outside, the two compositions with nowhere to publish to, and why
  an empty table reads *not reported* and never an empty list.
- **Background jobs** — `IBackgroundJob.Tenancy`, one tenant per scope, `Tenancy:Tenants` and
  `Tenancy:TenantsFile`, `BackgroundJobMetrics`.

### Provider

**PostgreSQL, through `Npgsql.EntityFrameworkCore.PostgreSQL`.** A slot's connection string is
`Host=localhost;Database=optical_devN;Username=postgres` — **no password, by design**: every
connection route goes through `ConnectionStrings.Complete` (`NSail.Data`), which fills a missing
password from the machine's `PGPASSWORD` (the variable psql already honors; Npgsql alone does
not read it). `PGHOST` and `PGPORT` ride the same seam: set, they repoint the string's `Host=`
and port (a containerized run, or one whose Postgres listens on another port, never
edits the string); unset, nothing changes. A string that names no `Username=` connects as
`PGUSER`, and as `postgres` when that is unset; one that names its user keeps it — libpq's rule,
a variable is the default for what the string leaves out, never an override of what it says.
That is how the suites and an app whose string names no user run as a role that is not a
superuser on a machine shared with code it does not trust (testing.md). An explicit `Password=`
always wins (a deployed install's full string passes through untouched), and no repo carries the dev
password. The first `ApplyMigrations` creates the database the string names.

**Every text column is case- and accent-insensitive.** Postgres compares text byte for byte, so
a `search=` filter written as `Contains` would miss a capitalized name. `ApplySetups` closes that
over the whole model: it declares a non-deterministic ICU collation
(`Collations.CaseInsensitive`, locale `und-u-ks-level1`) and assigns it to **every** text column,
so handlers keep writing plain `Contains`. Deliberate consequences:

- Equality folds too — `Code`, `Name` and `Login.Identity` are unique case-insensitively, and
  signing in as `ADMIN` finds the `admin` login.
- A value that must compare byte for byte opts out with `[CaseSensitive]` on the property —
  among others `Login.ProviderKey`, `Login.AccessKey`, `Policy.Document`, and Calendar's
  external keys and tokens (`CalendarEvent.SourceKey`, `CalendarConnection.Credential`,
  `CalendarFeed.Token`, …). The rule, not the roster, is the source of truth: anything secret,
  keyed or serialized belongs on it — folding case there widens what counts as a match.
- Nondeterministic collations require **PostgreSQL 18 or newer** — earlier versions reject
  `LIKE` against such a column, which is what `Contains` compiles to.
- That `LIKE` is unanchored and nondeterministic, so no index serves it: a search over a table
  that grows past a few thousand rows declares a **search key** instead (Indexes, rule 3), whose
  two columns the collation skips besides the `[CaseSensitive]` ones: they hold the value folded.
- A string the model stores as a type that is **not text** — `jsonb`
  (`TenantState.Entitlements`) and its kin — is not a text column and takes no collation:
  Postgres refuses one there and the migration would not apply (`Collations.Collatable` holds
  that roster). Naming a text type (`text`, `varchar(120)`, `citext`) changes nothing; the rule
  is about what the column holds, not about who named the type.

**Every text column says whether it holds a person's datum.** `[Personal(PersonalData.Email)]`
on the property, or `[NotPersonal]`; the pair is exhaustive, and a text column wearing neither
reds the sweep over the apps' models. The declaration is set once over the whole model by
`ApplySetups`, like the collation and for the same reason: a per-kit fluent call is one a kit can
forget, and nobody may forget this one. Deliberate consequences:

- **The schema is the carrier.** The pass writes the kind into the column's comment, so it rides
  the migration into Postgres's `col_description` — the only place a program outside the app can
  read it. That program is the fleet runner copying a tenant's rows into somewhere people and
  agents walk: it knows no product, kit or entity and reads only the catalog. Both ends spell the
  kind through `NSail.Privacy.PersonalDataComment`, never a literal.
  A reader older than the writer meets words it does not know: `In` names no kind for them, and
  `Declares` still says the column is personal, so a copy that fakes fakes it as free text rather
  than landing it verbatim.
- **`[NotPersonal]` writes nothing** — a column with no comment holds no personal datum. What
  makes the declaration unforgettable is the sweep that demands one, not a mark on hundreds of
  columns every reader of the schema would have to discount. A column's comment therefore IS this
  declaration: nothing else in the model writes one.
- **The kind says what a plausible fake looks like**, and nothing else — not a sensitivity level,
  not a retention rule. A value that is secret rather than personal (`Login.AccessKey`, a token,
  a hash) is `[NotPersonal]`, and neutralizing it belongs to whoever restores. Takeout's
  `ITakeoutWithholding` answers that other question, per column too, and the two must not be read
  as one list.
- **Allowed on any property, demanded on text.** A date of birth identifies a person as plainly
  as a name does and declares itself the same way; the sweep insists only where it cannot judge
  for itself, which is every `string`.
- **A search key's columns are the one exception** (Indexes, rule 3): shadow properties with no
  property to wear either attribute, and no comment. They hold the declared columns folded, and
  the database recomputes them from those columns on every write, so whatever fakes the sources
  fakes the key. The sweep skips them by `SearchKeys.IsKey(property)`.

**Dates split by meaning** — three shapes, each with its own storage:

- A **business date** is `DateOnly` on Postgres `date` — no zone, no `Kind`, nothing to convert.
  Its `today` is the host's local day, read through `NSail.Dates.BusinessDate.Today` — never
  `DateTime.Now`/`UtcNow` inline: UTC rolls over hours before local midnight and would move an
  evening's business into tomorrow while the day is still open. **Tests obey this too**: a
  fixture pinning behavior to "today" reads `BusinessDate.Today`; one reading `UtcNow` goes red
  from 21:00 local to midnight — a failure that belongs to no commit.
- A **system timestamp** is `DateTime` from `DateTime.UtcNow`, on `timestamp with time zone`,
  always UTC.
- A **civil time** — when it happens on somebody's wall clock, not on the timeline — is a
  `DateTime` mapped **explicitly** to `timestamp without time zone`, paired with an IANA
  `TimeZoneId` text column (`CalendarEvent.StartsLocal` is the precedent). The explicit column
  type is required: Npgsql maps `DateTime` to `timestamptz` by default and refuses an
  `Unspecified` kind on write.
  - A zoned value at the HTTP edge (`18:00:00Z`) deserializes with `Kind = Utc`, which the column
    rejects — the handler rejects it as a caller error (`BusinessException`), never coerces it:
    stripping the zone from `18:00Z` silently names a different instant. UTC conversion at rest
    is wrong for the same reason: zone rules can change between writing and the event.
  - The handler resolves the zone id through `Zones.TryFind` (`NSail.Dates`) and rejects one
    that does not resolve — a typo stored today fails far from its cause. Never a raw
    `FindSystemTimeZoneById`: a browser reports tzdata aliases (`America/Buenos_Aires`) that a
    host without the alias files does not resolve raw, and `Zones` follows the `tzdata.zi` links
    and Windows ids, so every reader of a stored id agrees. A test in `test/Stack` refuses the raw
    call outside `Zones`. Resolvable Windows ids are **canonicalized to IANA at rest**
    (`Zones.Canonical`; the host's own zone is `Zones.LocalId`, never a raw
    `TimeZoneInfo.Local.Id`): that preserves meaning (normalize-and-validate in one step,
    the `IChannelProvider.Normalize` precedent), and the real calendar providers (Google, Graph)
    demand IANA.
  - **Never branch on zone-id equality.** tzdata keeps its `backward` aliases:
    `TryConvertWindowsIdToIanaId("Argentina Standard Time")` answers `America/Buenos_Aires`, not
    `America/Argentina/Buenos_Aires`, and .NET exposes no alias resolution — so two stored ids
    can name one zone while string equality **and** `TimeZoneInfo.Equals` both say no (on .NET
    10: `HasSameRules` true, `Equals` false). Convert both sides to instants and compare those;
    when the question really is "same wall-clock behaviour", resolve both ids and ask
    `HasSameRules`.

A business date typed as a bare `DateTime`, paired with nothing, is not a shape the model has;
it fails at write time.

---

## App DbContext

Each app defines its own context in `{App}.Data`:

```csharp
public class OpticalDbContext : DbContext, ITenanted, IHasOrgScope
{
    readonly IEnumerable<IDbContextSetup> _setups;
    readonly TenancyProvider _tenancy;
    readonly OrgScopeProvider _orgs;

    public OpticalDbContext(
        DbContextOptions<OpticalDbContext> options,
        IEnumerable<IDbContextSetup> setups,
        TenancyProvider? tenancy = null,
        OrgScopeProvider? orgs = null)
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

`ITenanted` over an injected `TenancyProvider` (defaulting to `TenancyProvider.Install`, so a
design-time or fixture-built context needs no argument), `ApplyTenancy` and `ApplySetups` are
everything a product says about tenancy. `TenantId` is `Guid?` and reads `RowKey`, not
`Current.RowKey`: null is what an unresolved scope gets under `SingleDb`, and it is what makes
that scope read nothing. Answering `Guid.Empty` there would hand it the install's rows.
`IHasOrgScope` is the org axis' half of the same shape (data-tenancy.md) — `ApplySetups` asks
for both — and `UseAuditStamps` is what stamps `IAudited` (*Mapping*, below).

The context applies all registered `IDbContextSetup` instances in `OnModelCreating`, so EF
conventions stay active. Do not pre-build the model with `UseModel` — a conventionless
`ModelBuilder` cannot map primitive types.

---

## Kit Data projects

Each kit with persistence has `NSail.{Kit}.Data`:

```
Entities/                 # persistence types (NSail.{Kit}.Entities)
DbContextSetup.cs         # IDbContextSetup — model config in one place
Persistence.cs            # Add{Kit}Data()
```

`Add{Kit}Data()` registers `DbContextSetup` via `services.AddDbContextSetup<DbContextSetup>()`.
It does **not** call `AddDbContext`.

### EF model configuration

Configure entities in `DbContextSetup` with explicit `modelBuilder.Entity<T>()` calls —
typically one private static method per entity.

**Do not** use `ApplyConfigurationsFromAssembly` or `IEntityTypeConfiguration<T>` scanning:
assembly reflection works against AOT, adds startup cost, and hides what the model contains. A
large setup splits into `partial class` files (e.g. `DbContextSetup.Party.cs`) with extra
`Configure*` methods, still wired with **explicit calls**.

```csharp
public class DbContextSetup : IDbContextSetup
{
    public void Configure(ModelBuilder modelBuilder)
    {
        ConfigureParty(modelBuilder);
        ConfigureOrganization(modelBuilder);
        // ...
    }

    static void ConfigureParty(ModelBuilder modelBuilder) { ... }
}
```

**An entity's text properties declare themselves** — `[Personal(PersonalData.Name)]` or
`[NotPersonal]`, on the property and never in the setup (see Provider). A text column wearing
neither reds the sweep over the apps' models, so a new entity answers before its migration
lands.

---

## Directory as foundation kit

`NSail.Directory.Data` holds shared entities (Party, Organization, Location, Relationship).

- Other kits may reference `NSail.Directory.Data` from their **Data project only** — not from Sdk
  or WebApi (e.g. `NSail.Iam.Data` references it for FKs to `Party`).
- Peer kits (Iam ↔ Billing) do not reference each other's Data projects. Use IDs or messaging.

**`Location`** is a generic place (street/city/province/postal code, optional `Name` for
depots/branches without a formal postal address, optional `Latitude`/`Longitude`), owned by
neither Party nor Organization. It carries no reverse navigation collections, so it does not
accumulate one per consumer kit. `Party`/`Organization` link to it through join entities
(`PartyLocation`/`OrganizationLocation`: FK to owner + FK to `Location` + FK to `LocationType` +
`IsPrimary`) — the association-entity pattern of `Membership`/`Relationship`. `LocationType` is a
reference table (`Id`/`Code`/`Name`/`IsSystem`), not an enum. `IsPrimary` is scoped to
`(owner, LocationType)` by a filtered unique index, so one primary Billing and one primary
Shipping location can coexist for the same owner, even pointing at the same `Location` row.

**Contact channels** reach the opposite conclusion: a place is shared (three parties at one
address are three joins to one row), but an email or phone belongs to its owner alone, so
`PartyChannel` / `OrganizationChannel` carry `Type` (string key) and `Value` directly — no shared
table. `Type` is a string, neither enum nor reference table: channel types are *code*-extensible
(each has behavior — validation, normalization, a contact URI), so the catalog is the registered
`IChannelProvider` set, with `ChannelTypes` constants naming the built-ins. `IsPrimary` scopes per
`(owner, Type)` with the same filtered index. A stored type whose provider is gone degrades to a
plain value — displayed without action, never an exception.

### Enum vs. reference table

Plain enum (`.HasConversion<string>()`) for structural distinctions unlikely to need
business-specific extension (`PartyKind`: Individual/LegalEntity). Reference table with
`Id`/`Code`/`Name`/`IsSystem`, seeded with `IsSystem = true` rows, when values are
business-configurable (`Role`, `LocationType`) — a category a customer may want to extend
without a deploy. Directory's entities serve close to any small/medium business (a generic ERP
foundation, not one vertical) — when in doubt, prefer the table.

**Party is an identity, not a base class.** A concept references Party when it has a civil
identity — it bills, gets paid, signs, holds a CUIT or DNI. A concept with its own data and
behavior gets its own entity, linking to Party only where the identity is real:
`Workshop { Name, IsEnabled, PartyId? }` — the internal workshop is a named workstation (no
Party), the external one a supplier (Party, so it can have a current account). Modeling
everything as Party-or-Organization is the universal-graph anti-pattern: when everything is a
node, nothing means anything.

**Table names are unique across the shared database, and the plain name belongs to the
platonic owner.** Kits share one DbContext, so two kits cannot both have an `Accounts` table. In
an ERP *the* Account is the ledger account, so Accounting keeps `Account` and Iam's
credential-per-provider is `Login` (ASP.NET Identity's name for that table). A kit reaching for a
shared noun checks the database first and yields the plain name to the better claim.

**A flag lives on the entity whose OWN query has to read it, not on the kit that writes it.**
Dependencies point one way, so a mark on Iam's `User` is invisible to Directory's `ListParties` —
and "this Party holds nothing but what a sign-in provider claimed" is a sentence the people list
has to answer. So `Party.IsProvisional` is Directory's, written by each sign-in provider's
founding branch and lifted by Iam's `CompleteSignUp`. The alternative — the flag upstairs plus a
filter Iam contributes into Directory's query — is machinery bought to keep a column in the kit
that happens to set it.

---

## App composition

The app host wires everything once:

```csharp
public static void AddOpticalWebApi(this IServiceCollection services, IConfiguration configuration)
{
    services.AddDirectoryData();
    services.AddIamData();
    services.AddOpticalData();

    var optical = configuration.Load<OpticalOptions>();
    var iam = configuration.Load<IamOptions>();

    services.AddDataAccess<OpticalDbContext>(optical.ConnectionString, configuration.Load<TenancyOptions>());

    services.AddOpticalServices();
    services.AddOpticalEndpoints();
    services.AddIamWebApi(iam);
}
```

Order: **data setups → AddDataAccess → kit WebApi → app handlers**.

Kit `Add{Kit}WebApi()` methods must not register DbContext or call `Add{Kit}Data()` — the app
owns persistence composition.

---

## Migrations

Migrations live in `{App}.Data` (e.g. `NSail.Optical.Data/Migrations/`). Design-time factory:
`OpticalDbContextFactory` in the app Data project.

```bash
dotnet ef migrations add <Name> \
  --project src/Apps/Optical/NSail.Optical.Data \
  --startup-project src/Apps/Optical/NSail.Optical.Data \
  --output-dir Migrations
```

**The Data project is its own startup project.** Pointing at the Web host fails with
`Method 'ReduceExtensionMember' ... does not have an implementation` and writes nothing: the
host's output holds `Microsoft.CodeAnalysis.dll` at the source generator's version next to
`Microsoft.CodeAnalysis.Workspaces.dll` at EF's, and the migration code generator loads both.
The Data output carries no Roslyn.

Apply pending migrations at host startup, after `Build()` and before serving requests:

```csharp
var app = builder.Build();
await app.ApplyMigrations<OpticalDbContext>();
```

**A migration that adds a tenant-scoped table walls it in the same migration**, with
`migrationBuilder.AddTenantPolicies("TheTable")` — the second wall is schema and the chain is
where schema lives (data-tenancy.md, The second wall). A table added and not walled reds in the
sweep over the migrated database, which prints the call.

**A data migration that must touch rows that are the TENANTS' drops the wall and puts it back,
in its own body**, around the statement:

```csharp
migrationBuilder.DropTenantPolicies("Contacts");
migrationBuilder.Sql("UPDATE \"Contacts\" SET \"Kind\" = 'Person' WHERE \"Kind\" IS NULL");
migrationBuilder.AddTenantPolicies("Contacts");
```

The chain runs on a connection carrying the install's own key, so over a walled table an
`UPDATE` or a `DELETE` reaches the install's rows and nobody else's — and **silently**: the
policy narrows the statement rather than refusing it, the migration is recorded as applied, and
a script run against an empty database (`MigrationScriptTests`) has no tenant's rows to miss.
An INSERT of the install's own rows needs none of this: those rows ARE the install's, which is
why the chain carries that key at all (data-tenancy.md, The second wall).

**Migrations are normal and append-only.** A schema change adds a new migration; nothing is
folded, no database is dropped. Every slot's next `ApplyMigrations` moves its own database
forward, so parallel sessions take schema changes from each other without recreating anything.

**A scaffolded migration is read before it lands.** The differ is wrong about at least one thing
by construction: a provider-implemented row version (Optimistic concurrency, below) scaffolds an
`AddColumn`/`DropColumn` pair for a column the database refuses to create. Keep that migration
and empty its bodies by hand. The refusal is `AddColumn`'s alone — inside `CreateTable` the
provider drops the system column itself, so `InitialCreate` keeps every
`xmin = table.Column<uint>(type: "xid", rowVersion: true, …)` the differ writes.

**The model snapshot is one shared generated file.** Two schema stories landing together
conflict in the app's `{App}DbContextModelSnapshot.cs`; the resolution is never a manual merge
of generated code: pull-rebase, **remove your migration, re-add it on top** of what landed. Who
keeps two schema stories apart is the consuming repository's operating model, not the Stack's.

**A kit entity change migrates every composing product in the same story.** A migration
generated for one product leaves every other product composing that kit with a model that no
longer matches its chain — it stops booting. Before generating, enumerate the composing apps from
their Web.cs; one migration per product, same commit.

**A raw SQL statement ends with its own semicolon.** `migrationBuilder.Sql` passes its text
verbatim, and `dotnet ef migrations script` concatenates the chain's commands without adding a
terminator — so a statement missing its `;` gets EF's next command glued onto its tail, and
Postgres reads one malformed statement (`… AND w."StoreId" IS NOT NULL INSERT INTO
"__EFMigrationsHistory" …`). Applying the chain one command at a time (every `Migrate()`, every
`database update`) never notices; the script — how a chain is read before it touches a database
— does. The rule covers every `Sql` call, the `Seed.*` blocks included. `MigrationScriptTests`
generates both chains' scripts through the one call the CLI wraps and applies them to an empty
database, so a missing terminator is red in CI.

```bash
dotnet ef migrations script \
  --project src/Apps/Optical/NSail.Optical.Data \
  --startup-project src/Apps/Optical/NSail.Optical.Data \
  -o /tmp/optical.sql
```

### Compaction

The chain was last compacted 2026-09-16 (both apps; chains are per-app) and restarts from
`InitialCreate` + `Seed`. A compaction is a deliberate, announced event, never assumed. The
procedure:

- **Seeds are hand-authored `InsertData` with fixed Guids and do not regenerate** — they carry
  over by mechanical transformation, and the stored-shape pin tests (`PolicyDocumentTests`) prove
  the carry-over byte-identical.
- **A seed block's `InsertData` names every column the model gives no default.** In an appended
  chain a column arrived through `AddColumn` with a `defaultValue` that filled the seeded row;
  born inside `InitialCreate` it is `NOT NULL` with no default and the bare INSERT fails (e.g.
  `Parties.IsProvisional` and the two consent flags, `Users.RequiresSecondFactor`, `VoucherTypes.TaxInclusive`/
  `DiscriminatesTax`, `Workshops.Mounting`). A retrofit `UpdateData` that wrote a flag over the
  seeded rows folds INTO the block's own INSERT.
- **Data-only migrations fold into the `Seed.*` blocks**, or are dropped where they only rewrote
  rows a fresh database never has.
- **A block that READS a column a later migration drops does not survive** (`SeedSellingPrices`
  backfilled from `Products.Price`, which the compacted model never has): the backfill goes, the
  list it planted beside stays.
- **Retrofit halves die, and so do the tests that replay them.** A migration-replay test migrates
  to a migration BY NAME (`MigrateTo(database, Before(database))`), so it is deleted with the
  migration it pins. Coverage of the tenant guard (`SeedSql`) then rests on the tenant-seed
  retrofit tests.
- **Prove the carry-over by diffing two fresh databases, never by reading the diff.** Build a
  scratch database from the OLD chain before deleting anything and another from the new one, and
  compare `to_jsonb(row)` per table — column order changes under a re-scaffold, so a `pg_dump`
  text diff says everything moved and nothing about the rows.
- **A deployed install is re-based, never dropped** (a staging cell may instead be dumped,
  dropped and reloaded around the compaction — last bullet): truncate its `__EFMigrationsHistory` and
  insert the new `InitialCreate`+`Seed` as applied (the schema already matches, byte-verified);
  then the deploy runs and only genuinely-new migrations apply. **This happens WITH the deploy,
  back-to-back** — a truncated history under the old container is a crash waiting for a restart.
- **Check the install's real state before truncating.** An install BEHIND the compaction
  baseline (missing a migration the compaction folded in) needs that migration's delta replayed
  by hand FIRST — back up, apply the missing delta (e.g. one `ALTER … ADD COLUMN`), then re-base
  — or the folded column is lost forever.
- **Data loaded from an old dump crosses columns it never had.** Every column born `NOT NULL`
  with no default inside the new `InitialCreate` refuses the dump's rows outright. `SET DEFAULT`
  on each, load, `DROP DEFAULT` — the schema ends identical to the model. Seed-owned rows come
  back refused as duplicates on the second pass: the seed winning, as intended.

---

## Seeding

Kits do not seed data — the **app** owns bootstrap data. A kit may ship rows and the way to
plant them, and only the app's chains run it: Directory's geography is a data migration and a
`TenantSeed` step in each app, both calling `GeographySeed`
(geography.md (nsail: `src/Kits/Directory/docs/geography.md`)).

**Seed carries the boot minimum; everything else is a pack.** Boot minimum is not "the least
that starts a process": it is **the data with which the system can administer itself and be
filled in until it is usable on day one**. Content an install could live without or replace —
catalogs, reference content, role *presets* (the permission bundles hung on a role) — is a pack,
imported per install.

**Role rows are Seed.** `NSail.Optical.Sdk/Roles/SeededRoles.cs` names those roles **by id** from
code, and the portal policies wire `Paciente` and `Cliente` in. A row the code names by id is not content
an install may replace; it is structure that happens to live in a table.

Optical's seed as the worked example:

| Block | Verdict | Why |
|---|---|---|
| `Seed.Core.cs` | Seed | the admin login, the Default organization, the rows without which the first screen cannot render |
| `Seed.Roles.cs` | Seed | named by id from `SeededRoles.cs` and from the portal policies |
| `Seed.Staff.cs` | Seed | `vendedor`/`encargado`: named by id from the preset's own `RoleId` constraint, and a shop that must import before it can hire is half-administered |
| `Seed.Personnel.cs` | Seed | `Personal`, the marker a seat earns: named by id from `SeededRoles.Staff`, and it grants nothing, so there is no preset it could be a pack of. Appended after the last compaction, so it ships in its own migration with a guard, and is the one role block that also writes MEMBERSHIPS — its retrofit content is who already holds the role |
| `Seed.Policies.cs` | Seed | `Iam.Users.ChangePassword` — the system administering itself is the definition |
| `Seed.Accounting.cs` | Seed | no settlement can post without a chart of accounts |
| `Seed.EntryTemplates.cs` | Seed | the templates the chart above is posted through |
| `Seed.Vouchers.cs` | Seed **today**, pack the day there is a second country | Factura A, Consumidor Final, Exento are AFIP/ARCA shapes — country structure, not universal |

Catalogs are packs: the starter catalog is imported per install (`ImportStarterCatalogCard`).

**A pack is not the same thing as a click.** Where content is a pack and the system must still
arrive able to administer itself, both hold: the document stays a pack — replayed through the
mediator, landing ordinary editable rows — and the app replays it itself, at startup for the
install and from an `ITenantSeed` step for a shop. Optical's role presets are the case: the
grants are a pack, the roles under them Seed, and nobody presses anything. It is safe unattended
for the seed chain's reason — **once per scope**, recorded under a step name in
`AppliedSeedSteps`, so a row the shop deleted is not replanted by a restart.

### Seed migrations

Bootstrap rows go in a **separate** app migration (schema first, data second) with
`migrationBuilder.InsertData` and matching `DeleteData` in `Down`, with fixed Guids so `Down`
removes the same rows. That keeps data with the schema history and applies it once, with
`dotnet ef database update` / `Migrate()`. New bootstrap rows go in new data migrations, same
rules.

Example, `NSail.Optical.Data`: `InitialCreate` builds tables; `Seed` inserts the admin role,
Default organization, Party, Membership, User and `nsail`/`admin` Login (password hash
precomputed for `PasswordHash.Verify`). `Seed`'s `Up` is a list of calls, one per area —
`SeedCore`, `SeedAccounting`, `SeedVouchers` and the rest, each a static class in its own
`Seed.*.cs` file beside the migration, `Down` running them in reverse. Kept apart rather than
concatenated because a thousand-line `Up` is unreviewable, and the order the calls are written in
*is* the dependency order.

**The blocks are also read by the tenant bootstrap.** A `SingleDb` tenant's first touch plants
the same shape from the same tables (`ITenantSeed`, data-tenancy.md) under ids of its own, so a
compaction that re-authors these files keeps them exposed — the alternative is a second copy of
the chart, drifting.

**A block added after a tenant exists needs a tenant seed step, or it never reaches that
tenant.** The migration chain is the INSTALL's, and every `InsertData`/`UpdateData` names a
frozen id — a row the tenant's filter hides. The tenant's own chain is `ITenantSeed`'s ordered
list of named steps: appended, never edited, run once per tenant, recorded in the same
transaction as its rows (data-tenancy.md, First touch bootstraps). Growing the seed is two
writes — the block, and the step that plants its twin — and the step guards its own rows, so a
shop that edited or deleted one keeps its decision.

### The seed guard

**A guard or read-back matching on a business key names the tenant; matching on the primary key
does not.** Every unique index leads with the tenant — `(TenantId, Code)`, `(TenantId, Name)` —
so a code is taken only WITHIN a tenant, and a `SingleDb` database holds one such row per
tenant. Asked without the column, "is this row already here?" is answered by ANOTHER tenant's
row and the block silently plants nothing; a scalar subquery reading a row back by code returns
one row per tenant and fails the whole `INSERT` with Postgres 21000. A migration's rows land
under tenant zero, the `TenantId` column's own default (`SeedSql.Tenant`):

```csharp
$"\"Id\" = {SeedSql.Literal(id)} OR ({SeedSql.Tenant} AND \"Code\" = {SeedSql.Literal(code)})"
```

The **id half stays unscoped**: the primary key carries no tenant, so a row under it is a
collision whoever owns it, and scoping that half would let the block plant a duplicate key. A
guard reading a whole table is scoped the same way — "any lab at all" means any of *this
install's*. A guard anchored on a frozen id needs no tenant, because a tenant's twin derives its
own id (`TenantKey.For`). The tenant seed's twin asks the same questions through the query
filter, which scopes them for free; a migration has no filter and must say so itself.

**A block that writes SQL instead of `InsertData` terminates its own statement** (Migrations,
above). Optical's shared emitter carries the `;` in its format string (`Seed.Sql.cs`); Therapy's
blocks write their SQL inline and carry it in the text.

---

## Handlers

```csharp
[Injectable]
public class AuthenticationHandler : IHandler<SignIn>
{
    private readonly DbContext _db;

    public async Task Handle(SignIn message, CancellationToken cancelToken = default)
    {
        var user = await _db.Set<User>()
            .FirstOrDefaultAsync(a => a.Identity == message.Identity, cancelToken);
        // ...
        await _db.SaveChangesAsync(cancelToken);
    }
}
```

Inject `DbContext` when kits should stay provider-agnostic; inject `OpticalDbContext` in app
handlers when the concrete type is acceptable. Both are the scope's one instance, so both save in
the send's transaction — and inside a send that instance already has it, so
`Database.BeginTransactionAsync` on the injected context throws (`TransactionAlreadyStarted`) —
save in a send marked `[OutsideUnitOfWork]`, which has none (below).
Work that needs a transaction of its own takes a context of its own: a scope of its own
([messaging.md](messaging.md#the-ambient-unit-of-work)) or `IDbContextFactory<T>`, as
`TenantBootstrap` does. A send that is an operation of its own — an item of a batch — goes
through `Mediator.SendApart`, and a handler that waits on another system runs with no
transaction at all under `[OutsideUnitOfWork]` (same section).

**`SaveChanges` is not a commit.** The outermost in-process `Send` owns a transaction every
nested send joins (one sent apart excepted), so a handler's saves — its own and every nested
handler's — are visible to the rest of the operation at once and durable only when that
outermost send returns. A handler writes and saves exactly where the work is, and never orders
its steps to make a half-failure survivable. `SetDefaultDbContext<T>()` enlists the scope's
context (`DbContextUnitOfWork` as `IUnitOfWork`); mechanism and boundaries:
[messaging.md](messaging.md#the-ambient-unit-of-work).

**Under `[OutsideUnitOfWork]` it is.** That message's own send begins no transaction, so each
`SaveChanges` of its handler stands the moment it returns, each send it makes commits where that
send returns, and a later failure undoes none of them. Writes that must stand or fall together
go in one send of their own (the usual way), or in a transaction the handler opens on its
injected context with `Database.BeginTransactionAsync` — which, with none open, does not throw.
Hold it only across the writes, never across the wait the mark is for; a send made inside it is
an operation of its own on another connection, not part of it.

### A database restart

A restart under the cell (a patched library, a failover, a cell move) ends every session for a
few seconds: the ones in use fail with `57P01`, new ones are refused, then refused at
authentication with `57P03`. The data layer rides it up to where a handler starts; nothing in a
handler or a job does, and a handler the restart cut fails to its caller.

- **What is transient** is `Transient.Is` (`NSail.Data`): `57P01`, `57P02`, `57P03`, a refused
  or reset socket, and what Npgsql calls transient. **A timeout is not**: it is a slow server,
  and running the work again multiplies the wait. A refusal no second try changes (a missing
  database, a bad login, a constraint) is not either.
- **Opening a connection is always retried** — nothing of the caller's has run on it:
  every EF open (`TransientOpen`), the tenant write's reopen of a session that ended in the pool
  (data-tenancy.md), the session advisory locks and the tenant registry go through `Transient.Open`.
- **An operation is retried only before its handler starts.** A transient failure while the
  outermost send's unit begins (the open, the tenant write, the transaction) runs the operation
  again on a fresh scope and transaction: nothing of the caller's has run. One inside the handler
  rolls the operation back and reaches the caller, because the handler may have called another
  system, which no rollback undoes ([messaging.md](messaging.md#the-ambient-unit-of-work)); a
  `[Queue]` delivery's retry is the queue's next attempt. A background pass runs again whole on a
  fresh scope and lock. Never a statement inside a transaction on its own, and never a commit,
  whose outcome a failure leaves in doubt. EF's retrying execution strategy stays off: it
  refuses the transaction the unit of work opens.
- **The wait is seconds, then the failure is loud.** `Transient.RetryAfter` holds the
  schedule — a few waits growing to a few seconds, in code, not configuration. A server still
  gone past the last is down, and the caller is told.
- **A failure a retry rode past is not an error.** EF's own report of a failed command, query,
  save or transaction is logged at Warning by `AddDataAccess`: it is a copy of the exception the
  call throws, and whoever that exception reaches logs it as the error it is (the error
  middleware, the runner's failed pass). A pass run again logs a Warning; one that fails for good
  logs its Error once.

Pinned by `PostgresRestartTests` (`NSail.Background.Tests`), which restarts the Data tests'
Postgres under a running host through a relay, and `TransientTests` and `DeadlockTests` (`NSail.Data.Tests`).

---

## Mapping

A handler that writes a message's graph onto rows, or reads rows as a model, declares it on the
entity and lets `Mappers.Entities` generate it (generation.md). The entity names the message —
`[MapFrom(typeof(UpdateParty))]` writes, `[MapTo(typeof(PartyRef))]` reads — and never the
reverse, because the Sdk that holds the message cannot see the Data project's types.

`EntityMapper` (`NSail.Data`, registered by `SetDefaultDbContext`) runs them over the scope's
`DbContext`. Nothing is saved; the handler's `SaveChanges` writes what the run decided.

| Call | Does |
|---|---|
| `Map<TSource, TEntity>` | Loads the root by the source's key, graph included, and merges onto it; a key that names no row is `NotFound`; no key is a create |
| `Upsert` | The same, creating the row that is not there; one source or many |
| `Import` | Upsert for a document that cannot order its rows: a reference to a row not written yet is created from what the document says about it |
| `Project<TEntity, TRow>(query)` | The query read as rows: an expression tree, so the store selects only the columns the row carries |

The graph rules are Detached Mapper's:

- **A member typed as an entity is an aggregation**: attached by key and never written — a
  message cannot rewrite the row it points at. `CustomerId` writes `Customer`, `ChildIds`
  writes `Children`, and a row reads them back the same way.
- **`[Composition]` is owned**: created, merged, replaced or deleted with its root; a
  collection is matched by key, kept in place, and what the source no longer carries is
  removed — a null collection as much as an empty one. A key named twice is one row, written
  from its first occurrence. `[Parent]` receives the owner.
- **A tree is merged level by level**: the root load includes each composition once, and a
  level it did not bring (a composition that holds its own type) is read as the merge
  reaches it, never taken for missing. Depth costs heap, not stack.
- **The concurrency token rides in**: an `IVersioned` entity's `Version` read from the
  message is the expected version, as `ExpectVersion` sets it (Optimistic concurrency).
- **The root's token guards the whole graph.** Postgres moves `xmin` only when that row is
  written, so a run that changed only compositions writes the root too (one of its own columns,
  as it is — `StoreMapContext.WriteRootWithParts`): the save checks the version the caller read,
  moves it for the next one, and an `IAudited` root's `UpdatedAt` says when its parts last
  changed. A root with no token is not written for its parts; a run that changed nothing writes
  nothing.
- **`OrganizationId` is never written by name alone** (NSG004): `[MapFrom(typeof(M),
  "OrganizationId")]` on the member says it, `[MapIgnore]` leaves it to the handler. A
  projection reads it like any member — a read moves no row.
- **What pairs with nothing is said out loud**: a member of the `[MapFrom]` message that no
  member of the entity writes is NSG011, and a settable member of the `[MapTo]` row that no
  member of the entity fills is NSG012 — the first is data the caller sends and every save
  drops, the second a default the screen shows as data. Never the opposite directions: an entity
  column a partial message does not carry, and an entity member a row does not show, are the
  normal shape of both. The answer is the member-level rename (`[MapFrom(typeof(M), "X")]`,
  `[MapTo(typeof(T), "X")]`), `[MapIgnore]` on the entity's member, or the drop declared on the
  entity's declaration — `Ignore = [nameof(M.X)]`, `Ignore = [nameof(T.X)]`, since the Sdk that
  holds M and T never sees the Data project. A `[MapFrom]`'s `Ignore` withdraws the member from
  that declaration's pairing, so it is not NSG025 either. An `Ignore` naming a member that does not exist is
  NSG013. Both are warnings, so an app refuses them through its own `.editorconfig` or
  `WarningsAsErrors`.
- **"No value" is never silently zero** (NSG025): a `[MapFrom]` that reads a nullable value
  (`int?`, `decimal?`, an enum`?`) into a non-nullable member does not build — make the member
  nullable, the source non-nullable, `[MapIgnore]` it and let the handler decide (in both
  directions), or withdraw it from that one pairing with `Ignore = [nameof(M.X)]` on the
  `[MapFrom]`: the save no longer writes it, the entity's `[MapTo]` projections still read it,
  and the handler writes it around the mapper's run. A message
  field left nullable so an enum can stay unchosen ([messaging.md](messaging.md)) meets this
  rule here. The target's key (its `[Key]`, else its `Id`) is exempt: a `Guid?` Id is the id
  still to be made. Text is not covered: a null or empty string read into a number, bool, date,
  `Guid` or enum is the target's default, so a field that must be filled says `[Required]` on
  the message. A `[MapTo]` row reads the default, because a query provider translates the
  projection.
- **A conversion that cannot hold fails out loud**: on the `[MapFrom]` path a narrowing number
  or enum is `checked` (`OverflowException`, never a wrapped value), and text that does not parse
  as a number, bool, date, `Guid` or enum is the `InvalidFormat` input problem, sourced at the
  source member the caller sent. An enum text names a member (a number or list of a non-flags
  enum that names none is refused), and a date-time text with no zone is read as UTC, one with a
  zone converted to it, so the server's zone never shifts a stored moment. That path is for
  instants: a civil time travels as a `DateTime` member, never as text, so it never reaches it.
  A projection stays unchecked and parses nothing — the query provider translates it.
- **A row may be init-only** (`{ get; init; }`, a record): a projection builds it with an
  initializer. A `[MapFrom]` target merges in place, so its members need a setter.
- **An entity is what the model declares**: a `DbSet<T>`, a `ModelBuilder.Entity<T>()`, an
  `[Entity]`, or what those navigate to, unless `[Owned]` or `[NotMapped]`.

**Aggregations are the boundary of a map; compositions are its nodes.** An `UpdateInvoice`
writes the invoice and its `[Composition]` rows as one document, and stops at every aggregation:
it can say which `InvoiceType` the invoice points at and can never rewrite that type. So a
message carries the **whole** set of a composition, never a diff.

**One message per act.** C# has no *undefined*, so `null` cannot mean "leave it alone", and the
mapper has no patch type for it. The answer is the small specific message: `CreateX` and
`UpdateX` are separate contracts with their own `[MapFrom]`, and an act that changes one field
is its own message. What differs between a create and an update (a constant the create sets)
is the handler's step after the call, never a mapping profile — the audit stamps are neither
(below).

A member whose write is a rule, not a copy — a consent that stamps when it was given, a
channel whose verification a new address drops — is `[MapIgnore]`d and written by the handler
around the mapper's run. `[MapIgnore]` holds in both directions.

The handler keeps its guards, the constants a create sets and every side effect; the audit
columns of an entity that implements `IAudited` are not its: the save stamps them
(`UseAuditStamps` in the context's `OnConfiguring`) — `CreatedAt` when the row is added,
`UpdatedAt` when it is added or a save changes it, a row nothing changed untouched. A value the
caller set before the add (an import, a seed) is kept; one assigned on a row that already exists
is discarded, so a handler that writes either column of an `IAudited` entity writes nothing. An
entity that is not yet `IAudited` is still stamped by its handler: converting that handler is
when the entity takes the declaration, and its stamping lines go in the same change, never before.
The order is guards, the mapper's call, what the mapper does not write, `SaveChanges`. How to
declare and call it, and what not to convert: the `new-mapping` skill.

Proof: `NSail.Mapping.Tests` (the graph rules without a store), `NSail.Data.Tests/Mapping`
(Detached's EF suite on SQLite in memory, projections included; `AggregateTokenPostgresTests`
on a real `xmin`) and
`NSail.SourceGenerator.Tests/Mappers` (every refusal above).

---

## Optimistic concurrency

**A new edit form over a persistent row means the entity is `IVersioned` and its Update carries
`Version`** — otherwise a screen loaded long ago saves its stale values over newer data.
Append-only rows (ledgers, documents, audit trails) and transition-guarded ones (a `Status`
machine that already refuses the illegal move) never carry it — their invariant is the guard.

- **`IVersioned { uint Version }`** (`NSail.Data`) is the whole opt-in. `ApplySetups` calls
  **`IsRowVersion()`** on every implementing entity; the token itself is the provider's. Postgres
  answers with the row's transaction id, a system column it maintains, so **no column is added
  and nothing has to remember to bump anything**.
- **The migration is real and its body is empty.** EF's differ has no notion of a system column
  and scaffolds an `AddColumn`/`DropColumn` pair the database refuses. **Empty both bodies by hand
  and keep the migration** — the snapshot carries the property and the chain must stay in step
  (`SettingsRowVersion`, Optical and Therapy, is the precedent).
- **The handler rides the version into the UPDATE**: load, `db.ExpectVersion(entity, version)`,
  mutate, `SaveChanges`. Setting `OriginalValue` **before** the mutation puts the check in the
  statement's own `WHERE`, so no read sits between check and write. **A zero version means the
  caller holds no token** — a background job — and `ExpectVersion` states no opinion about it.
  Any other version the row does not carry refuses the write, so a form that read no row sends
  `StoredSettings.NoRow`, never 0: no loaded row carries it, and the save is refused once one
  exists.
- **`ExpectVersion(entity, 0)` does not make the write unconditional.** The row version is a
  concurrency token EF checks against whatever `OriginalValue` the load carried in, so a second
  writer between that load and this `SaveChanges` still earns a `DbUpdateConcurrencyException`.
  A caller that means "write over whatever is there" catches it and retries against the row's
  current state — `DbSettingsManager.Save` is the precedent, bounded the way
  `ConcurrentNumbering`'s retry is.
- **The refusal is a Problem, not an exception**, for a version the caller DOES hold.
  `ConcurrencyInterceptor` (registered by `AddUnitOfWork`, so a harness gets it too) maps
  `DbUpdateConcurrencyException` to `BusinessProblem.Conflict` — 409, code `Conflict`. It sits in
  the **pipeline**, not at the HTTP edge, because an in-process caller never passes that edge.
  The row's `UpdatedAt` narrates it when the entity has one (issue code `ConflictAt`, `{at}`
  argument, ISO 8601 UTC, localized by the client); the token decides, the audit field only
  says when. Nothing records a **who** yet.
- **A lost race on a unique index is a Problem too.** The same interceptor maps SQLSTATE `23505`
  to `BusinessProblem.AlreadyExists` — 409, the failing entry's entity and the value the user
  typed (the scalar columns of the index or alternate key, read off the entry — never the
  tenant, organization or foreign-key columns, never the driver's text) — so the loser of two
  saves of one natural key meets what the handler's own existence check would have thrown, not a
  500. A handler that catches the violation itself (`ConcurrentNumbering`'s retry,
  `AlreadyBilled`) keeps its own answer: it catches first. A primary-key collision is not a natural key and stays the raw failure.
- **The screen keeps the user's values** and draws the Problem where every refusal draws
  (intentional-ui.md). A conflict — only a conflict — adds one act: `NsForm`'s `OnReload`, the
  screen's first read run again. Re-applying the edit is the user's; a merge is never attempted
  and a silent overwrite never happens.

Proof: `NSail.Google.WebApi.Tests` (current version saves, stale version answers `Conflict` and
changes nothing, the refusal narrates `at`), `NSail.Components.Tests/NsFormConflictReloadTests`
(values kept, refusal inline, the act offered only for a conflict and only while it stands), and
`NSail.Settings.WebApi.Tests/SettingsUnconditionalWriteConcurrencyTests` (a version-zero save
wins over a row another writer moved under it, instead of throwing). `NSail.Data.Tests/UniqueRaceTests`
covers the unique race: two concurrent saves of one key, one wins, the other answers `AlreadyExists`.

---

## Transaction locks

**A check-then-write that a version cannot guard takes a lock inside the send's transaction** —
a balance read before money moves, a period's state read before a posting, a resource another
operation may claim. A version guards one row a screen loaded; these guard what the handler
reads now and writes next. `TransactionLocks` (`NSail.Data`) has one primitive per shape, and a
handler never writes the SQL itself.

- **`db.LockRowsAsync<T>(ids)`** (`LockRowAsync<T>(id)` for one) takes `SELECT 1 … FOR UPDATE`
  on the rows with those primary keys; `db.LockRowsAsync<T, TKey>(x => x.SaleId, values)` locks by
  another property. **Table, schema and column come from the EF model**, so a renamed column
  moves the lock with it. Lock first, then read: a second transaction waits on the lock and then
  reads what the first committed.
- **`RowLockMode.Shared`** is `FOR SHARE`: shared holders proceed together, an exclusive one waits
  for them and they for it. Postings take it, the close that freezes their period or till session
  takes it exclusive.
- **`db.LockKeysAsync(keys)`** (`LockKeyAsync(key)` for one) guards what has no row yet or is not
  a row — an address being claimed, a session's money as a whole: `pg_advisory_xact_lock` over
  `hashtextextended(key, 0)`, the very lock a raw statement over the same text takes.
- **Many are taken in one statement in a stable order** — rows by the locked column, keys by
  their hash — so two operations over overlapping sets wait for each other and never deadlock.
- **They hold until the transaction ends**, commit or rollback, and nothing releases them by
  hand. Outside a transaction they throw: the statement's own commit would free the lock as it
  is taken. Under `[OutsideUnitOfWork]` that means a transaction the handler opens.
- **Not the session locks.** `AdvisoryLock` and `AdvisoryLocks` belong to a connection of their
  own and outlive any transaction — a background pass, a tenant's migration.

Proof: `NSail.Data.Tests/TransactionLockTests` (a second transaction waits and then reads the
committed row; crossed sets of rows and of keys finish; shared and exclusive; a non-key column;
the helper's key blocks the raw `hashtextextended` statement and the reverse).

---

## Queries vs commands

| Operation | Rule |
|---|---|
| **Queries** (reads, joins, reports) | May use `Include` and cross-kit joins via Directory entities |
| **Commands** (writes) | Mutate only the handler's module entities; cross-kit = FK/ID |

Write boundaries stay clear while reads stay pragmatic in a shared database. Extracting a module
to a service later means replacing joins with IDs + remote calls.

### A figure a daily screen reads is stored

A balance, a debt, a stock on hand, a "settled" or "closed" state that a screen shows every day
is **kept, never summed over all history per read**: a balance row or a period's closing figure
updated by the command that moves it, or a status column set by the event that changes it. A
sum over the whole ledger grows with every row the business writes, so a screen that was
instant in the first month is the slowest one in the third year. A report over a range the
reader picks may still aggregate — bounded by that range, and by the stored figure at its start.

### Paged lists count once

An exact count is a second scan, so a list pays it only when the total can have changed: the
first page, or a read that carries no `KnownTotal`. A handler pages through
`ToDataPageAsync(message, project)` (`NSail.Data`) on an ordered query and never calls
`CountAsync` for a page by hand. With a client's total, the seam reads one row past the page in
the same query: a page that ends the list sets the total itself, and an empty page or a row past
a total the page has reached recounts, so a total that went stale, shrunk or grown, cannot strand
the pager. The client holds the total per filter and drops it whenever the next read must count:
Blazor's `NsTable` sends it as `QueryEventArgs.KnownTotal` (the screen copies it onto its
message) and its `Reload` drops it; a React screen keeps it in its filter state and drops it on a
filter or search change and before a `reload()`, since `useLoad`'s `reload()` re-sends the filter
as it stands. A sort change keeps it: an order does not change a count.

---

## Indexes

The index audit's rules; every new entity answers to them before its migration lands.

1. **A declared FK is already indexed** by EF convention — never restate it by hand.
2. **A soft reference** (an id column with no navigation/FK) **earns no free index** — only a
   query that actually traverses it does.
3. **A `search=` column is never btree-indexed**: `Contains` compiles to unanchored
   `LIKE '%term%'`, which btree cannot serve — and under the nondeterministic collation nothing
   can. A search that has to scale declares a **search key** (`HasSearchKey` in the kit's
   setup, `query.Search(term)` in the handler); the rest keep `Contains`.
   - The key is a **stored generated column**: the declared text columns joined and folded,
     deterministic, with no collation. The fold reads the value decomposed (NFD) and drops the
     marks, lowers every letter, takes the stroked ones (ø, ł, đ) to their base and expands ß, æ
     and œ — what the collation equated, «Ødegård» and «odegard» alike, through one table the
     term's fold shares. The database computes it on every write from any door — handler, mapper, seed
     SQL, import — and for every existing row when the migration adds it, so nothing backfills
     by hand and no handler assigns it.
   - Number columns (a document, a CUIT, a phone) go to a second generated column of their
     digits alone. A term of digits and separators asks that column for the whole number
     (equality: «28.456.789» and «28456789» reach the same row, «456» reaches none); a term
     with a letter in it is a name and asks only the words, every word, in any order — so
     «Óptica 9 de Julio» never matches a number holding a 9. One column per term, never an OR
     across both: the planner answers that OR by reading the tenant's whole slice of the index.
     An entity that declares no number columns keeps its numbers in the words, separators and
     all, so there a number term is a name like any other: «0001-00001234» finds itself as typed.
   - `Search` on an entity with no key throws when the query is built, blank term or not.
   - Both columns share one GIN index (`gin_trgm_ops`) the tenant leads (rule 9), which is why
     a declared key brings `btree_gin` beside `pg_trgm`. The tenant and org filters apply to
     `Search` as to any query.
   - The evidence: over 80k rows a word search went from 354 ms (seq scan, the collation `LIKE`
     over two columns) to 8 ms on the index, two words to 4 ms, a number to under 2 ms; a test
     in `NSail.Data.Tests` proves the index answers with sequential scans denied.
4. **A natural key always gets a unique index, no exception** — a handler's existence check is
   not the guarantee (races, and seeds/imports bypass it).
5. **`Code` is the natural key where it exists; `Name` where there is no `Code`.**
6. **Text uniqueness is case/accent-insensitive by the model collation** — a feature, but ask it
   explicitly before adding a unique index on text; a column that truly needs byte distinction
   goes `[CaseSensitive]`.
7. **Uniqueness over a nullable column has to say so.** Postgres counts every NULL as distinct,
   so a plain unique index over `(A, B?)` lets the same `A` land any number of times while `B` is
   null (two global `Settings` rows under one key happened behind an index that read as unique).
   The shape is one index with `NULLS NOT DISTINCT` (`.IsUnique().AreNullsDistinct(false)`,
   PostgreSQL 15+): the whole invariant in one object, one convention across the tree. The older
   filtered pair — composite `IS NOT NULL` plus single-column `IS NULL` — is still correct but
   says the same thing twice; it earns its keep only when the filter carries more than null
   handling. Either way, **adding one to a table that has been running dedupes first, in the
   same migration, before the index** — a `CREATE INDEX` that assumes a clean table fails at
   startup on every database carrying rows it refuses.
8. **Low-selectivity flags (`IsEnabled`, `IsSystem`) are not indexed** — the planner scans
   anyway. A status column qualifies only as the real exception (primary filter, skewed
   distribution — `WorkOrder.Status`).
9. **The scope column (`OrganizationId`) leads a composite**, never trails it — and the **tenant
   leads even that**, on every index, set by `ApplySetups` (data-tenancy.md). Nothing declares
   `TenantId` by hand.
10. **A bounded table needs no ordering index** — only unbounded ledgers/documents do
    (`Voucher.Date`, `JournalEntry.Date`).
11. **A high-volume row that is listed on its own carries its own scope column.** A row that
    reaches its `OrganizationId` only through a parent (`Voucher` through its point of sale)
    cannot have the `(OrganizationId, Date)` index rule 9 wants, so the list walks every
    organization's rows and discards the others. It copies the scope when it is created — the
    parent's scope never changes under it — and the index leads with it.
12. **A table that fills by itself prunes or indexes its open set.** A queue, a task log, a
    schedule of outgoing messages: either a retention deletes what is done past its keep, or a
    partial index covers only the pending rows its pollers scan (`WHERE "State" = 'Pending'`).
    One of the two, decided when the table is created; a poller over an unbounded table with
    neither is the scan that grows without anyone writing a line.

---

## Sdk vs Data entities

| Assembly | Contains |
|---|---|
| `{Kit}.Sdk` | Messages, API/UI models — no EF |
| `{Kit}.Data` | Persistence entities and EF configuration |

Map between them in handlers. Do not duplicate Sdk types as entities 1:1 without reason.
