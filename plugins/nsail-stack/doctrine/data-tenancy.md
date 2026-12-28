# Data access — tenancy and the org axis

Part of [data.md](data.md), which holds the modes (`Tenancy:Mode`), `AddDataAccess` and
`TenancyProvider` (data.md, Tenancy). This page: the tenant wall, the org filter, and how a
tenant is resolved, credentialed, bootstrapped and swept by background jobs.

---

## The tenant is a column EF puts on every entity

Under `SingleDb` isolation is a **predicate, not a connection**, so the mode is rules the
Stack sets and no product writes:

- **The column and the filter are set over the whole model**, in `ApplySetups`, beside
  `ApplyRowVersion` and `ApplyCaseInsensitiveText`. Every entity gets a **shadow** `TenantId`
  (no entity class names the tenant; `modelBuilder` does) and a query filter comparing it
  against the context's own tenant. Skipped: owned types (their columns are the owner's row),
  derived types in a hierarchy (EF allows one filter, on the root), and install-scoped entities
  (below). **A skipped type mapped to a table of its OWN is refused**, there and then: an owned
  navigation told `ToTable`, an owned collection, a derived type given its own table would be a
  second table carrying every tenant's rows with no column to filter and none to wall (The
  second wall), and no sweep can see it — the table owes no policy, so a migrated database
  reads clean. Map it into its owner's table, or make it an entity of its own. **Unless the row
  it shares is the install's**: a table hanging off an install-scoped root — an `OwnsMany` under
  one, a TPT leaf of one — is the install's own table, the same rows for every tenant, which is
  what the marker means and not a defect; the remedy would give back exactly that table. The
  marker is asked of the ROOT of the chain, never of the type beside it, which carries none.
- **The write is stamped from the resolved identity**, in a `SaveChanges` interceptor
  registered by `AddDataAccess` — where the unit of work sits, never in a handler. A payload
  cannot name a tenant: the column is a shadow property, so no message and no entity carries
  it. Even a caller that reached the change tracker itself is overwritten. A **Modified** entry
  is never restamped, it is refused when its `TenantId` differs from the resolved tenant's: a
  row's tenant is fixed when it is added, and an `UPDATE` carries no tenant filter, so a
  detached entity handed to `Update` (default tenant) or a hand-set value throws
  `InvalidOperationException` naming the entity. The rule holds in every mode, judged by value:
  where every row carries the same key (`None`, `MultiDb`) nothing differs. Load the row under
  its tenant and change its fields. A **Deleted** entry is judged the same way: a `DELETE`
  carries no tenant filter either, so removing an entity that was never loaded — a stub with a
  known id, an entry set to `Deleted` by hand — is refused naming the entity, and a stub delete
  does not work in tenant-scoped code: load the row first. Where no stamp runs — a context `AddDataAccess` did not
  build, a design-time factory's or a retrofit's — the column's value generator writes the
  install's `Guid.Empty`: EF refuses to insert a row whose shadow key it does not know, and the
  column sits in a key wherever another table names the row (below). The generator never writes
  the context's tenant, because EF also generates on `Attach` and `Update`, and a detached entity
  arriving with the resolved tenant would pass the refusal above.
- **Every index leads with the tenant**, foreign keys included, on every entity that has the
  column; an install-scoped entity keeps the plain indexes its own foreign keys earn, restored
  by the same pass. A filter is cheap only when its index leads with the tenant; otherwise the
  index is scanned whole and filtered after — the small tenant paying the large one's size.
  This is why a product's context calls `configurationBuilder.ApplyTenancy()` in
  `ConfigureConventions`: it removes EF's `ForeignKeyIndexConvention`, which would otherwise put
  its single-column index back beside each tenant-leading one.
- **Keys carry the tenant too.** A foreign key between two tenant-scoped entities is the
  composite `(TenantId, Fk)` onto `(TenantId, Key)`, and the principal gains the unique
  `(TenantId, Key)` it names. Referential checks bypass the row policy, so a plain `Fk` would
  accept any Guid that exists: the database itself refuses a row naming another tenant's. An
  alternate key and a unique index are unique **per tenant** — two tenants hold the same value,
  and a unique violation never reveals that another tenant holds one. Nothing here is written by
  a product: the pass derives it from the model, so the migration of every product's foreign
  keys is the one `dotnet ef migrations add` scaffolds. An optional foreign key with a null `Fk` is
  not checked (Postgres's default match), so it names nothing; `DeleteBehavior.SetNull` becomes
  `ClientSetNull`: EF Core's DDL for `ON DELETE SET NULL` on a composite key nulls the tenant
  column too, so the database no longer clears it. EF clears the key of every dependent it has
  **loaded** when the principal is deleted; one it has not loaded makes the `DELETE` fail with
  23503, so a handler that deletes a principal loads its optional dependents first. A derived type's
  indexes and foreign keys follow its root; an **owned** type cannot name its owner's column in a
  key or index of its own, so **what the pass cannot scope is refused at model build**, naming
  the type: a foreign key an owned type under a tenant-scoped owner declares onto a tenant-scoped
  entity, a unique index or key of its own, and an alternate key a dependent the pass skips still
  names — an install-scoped entity through `HasPrincipalKey`, an owned type under the install's
  row — which would stay unique across tenants. Give such a reference an entity of its own; an
  owned type of plain columns, or one naming an install-scoped entity, builds. **Install-scoped
  entities keep their plain keys**, and a foreign key from a tenant row onto one stays plain: it
  is the same row for every tenant.

**The primary key does not move.** It stays `Id` alone in every mode; the tenant is a column
BESIDE it. A row is globally unique by its id and the wall is the filter, not the key — two
tenants cannot be handed the same id and rely on the tenant column to separate them. Anything
that MINTS an id for a tenant-owned row derives it per tenant (`TenantKey.For`); a document
that ships fixed ids goes through `TenancyProvider.Owned` before it is replayed (below).

**The model is identical in every mode.** A column present under one mode and absent under
another is a second snapshot and a second migration chain, drifting. So the column is always
there and the filter always compares; only the VALUE compared against varies. A tenant walled
by its **database** (`MultiDb`) carries `RowKey == Guid.Empty`, as `Tenant.None` does under
`None`, so every row carries `Guid.Empty` and the predicate matches everything. Needing an
`IModelCacheKeyFactory` is the sign the model diverged.

**The key is derived from the slug, not stored** (`TenantKey`). A shared database has no
`pg_database` to read and a catalog table would be a third runtime dependency, so the same slug
is the same key in every process, replica and restart — and the proxy stays the whitelist.

**The filter reads the tenant through the CONTEXT** (`ITenanted`, the whole of what a product's
context says about tenancy). A query filter is compiled into the model, built once per context
type, so a filter closing over the tenant itself would bake the first request's answer in for
the life of the process; closing over the context lets EF rebind it per query.

**`IgnoreQueryFilters` is not used, anywhere.** It leaves no trace at the call site; a query
that genuinely spans tenants is a seam nobody has ruled. `TenantAxisTests` holds all of it:
every entity filtered or explicitly install-scoped, every index leading, no call site opting
out.

**An unresolved scope reads nothing, and a write without a tenant throws.**
`TenancyProvider.RowKey` answers `Guid.Empty` wherever the wall is not the column, the resolved
tenant's key where it is — and **`null` where the wall IS the column and nothing resolved**.
Null is the answer: the filter's comparison is lifted, SQL's `= NULL` is unknown, and no row
equals it — not another tenant's, not the seed's unstamped ones. So a background job that
entered no tenant reads NOTHING, where a constant-true fallback would hand it every tenant's
rows. The write cannot answer that way: every value an insert could stamp is somebody's, and
an update or a delete carries no tenant filter, so with no tenant to judge it by it would reach
any tenant's row by its id, with only the policy below — warn-only unless
`RequireRowSecurity` — behind it. So `TenantStamp` refuses the save, an insert, an update and a
delete alike, naming the entity; an `IInstallScoped` entity saves under any scope. Work that must touch a tenant's rows enters one
(`ResolvedTenancyProvider.Enter`), and **which** tenants it enters is the runner's answer, not
each job's (Background jobs, below).

## The second wall: a policy Postgres enforces, under a connection that says whose rows it is on

The filter above is one wall, and a forgotten one is a leak. **Every tenant-scoped table also
carries a Postgres row-level security policy comparing its tenant column against a setting the
connection carries** (`TenantPolicies`), so the same forgotten filter is a query that returns
nothing instead of another customer's rows — and a write that named somebody else's tenant is
refused rather than stored.

- **The policies are in the chain in every mode**, and the connection carries `Guid.Empty`
  wherever the wall is not the column. DDL that appeared only under `SingleDb` would be a second
  snapshot and a second chain, drifting; this is the same rule as *the model is identical in
  every mode*, applied to the schema. Under `None` and `MultiDb` every row carries `Guid.Empty`,
  the connection says `Guid.Empty`, and the policy matches everything.
- **Which tables: the tenant-scoped set, asked by the marker and never by the column.**
  `TenantPolicies.Tables` reads a built model for the entities the tenant pass put the column
  on, minus `IInstallScoped` — so `TenantStates`, which names the tenant it is ABOUT in a column
  of its own, owes no policy, exactly as `TenantStamp` skips it by the marker; and so does
  `DeclaredFeatures`, which names no tenant at all.
- **The DDL lives in each product's own migration chain** (`migrationBuilder.AddTenantPolicies`),
  never in a startup pass: a chain is what CI applies to an empty database, so schema written
  outside it is schema no test ever sees. The tables are NAMED there, because a migration's own
  `TargetModel` is the snapshot's and its entity types carry no CLR type to ask the marker of.
- **One database role by default, with `FORCE ROW LEVEL SECURITY`.** A table's owner bypasses
  its policies unless the table forces them, and the app role owns the tables because it runs the
  chain. Splitting them — the chain under an admin role, the app under a non-owner one — is
  allowed and owes what the Sample's `SampleRole` does on every start, after the chain: the grant
  pass over every table a migration added, and the role's attributes re-stated (`NOSUPERUSER
  NOBYPASSRLS`), because a role that already exists keeps whatever someone gave it.
- **The tenant reaches the connection as a session setting written on connection open**
  (`TenantSession`), from `TenancyProvider.RowKey` and from nothing else — **written empty
  where the wall IS the column and nothing resolved**, which the policy reads as NULL, and no
  row equals it. That is *an unresolved scope reads nothing*, said by Postgres, which is what
  makes it true of a query that forgot the filter. Npgsql resets a pooled connection's state on
  return and `Enter` refuses a second tenant on one scope, so the setting outlives neither its
  connection nor its scope — and because both of those rest on the connection string, the seam
  **refuses the two tuning switches that would break them**: multiplexing, which hands one
  physical connection to several scopes in turn, and `No Reset On Close`, which returns a pooled
  connection still carrying the setting. The write is the first statement a pooled connection
  runs, a scope in no tenant included, so it is where a session that ended in the pool (a
  server restart, a terminated backend) is found: the connection is **opened once more** and
  written there, since nothing of the caller's has run. Once is enough: Npgsql empties the pool
  when a session breaks, so a restart that ended every pooled session still hands the second
  open a fresh one, and that open waits out a server still coming back. A second failure of the
  write is the caller's; what runs again after it is the whole unit, which has not started its
  handler yet ([data.md](data.md#a-database-restart)), never the statement alone.
- **The chain is the install's own work and its connection says so.** `ApplyMigrations` writes
  the install's key onto the connection it opens and runs the whole chain on it: a startup scope
  resolves no tenant, and a data migration's INSERT into a tenant-scoped table would otherwise
  be refused by the very policy it just created. A background job keeps the other answer, which
  is why the two are not one rule: the job must read nothing, the chain must write the install's
  rows. **What that key cannot do is touch a TENANT's rows**: over a walled table the policy
  narrows an `UPDATE` or a `DELETE` to the install's own rows and does not refuse it, so a
  backfill written the obvious way applies, is recorded, and changes nothing. A migration that
  must reach those rows brackets the statement with `DropTenantPolicies` and
  `AddTenantPolicies` (data.md, Migrations), which the chain itself can be read for.
- **The wall only stands where the app's role cannot step over it.** A superuser and a
  `BYPASSRLS` role are let through whatever a table says, and the defect is silent — every query
  answers exactly as it did before. So the install asks once at startup (`TenantWall`) and, by
  default, **starts, warns and reports it** as the gauge `nsail.tenancy.wall`: provisioning the
  role is an operator pass on a live box, and a release carrying the policies must take no cell
  down for work nobody has been given yet. A cell that HAS done the pass says so where it states
  `Tenancy:Mode`, and **refuses to start** instead — and owes its `backup` verb a credential that
  CAN bypass, because `pg_dump` reads with `row_security off` and Postgres refuses that to a role
  the policies apply to (baseservices.md, Install verbs). That question is only asked where the
  column IS the wall, so `Tenancy:RequireRowSecurity` under `None` or `MultiDb` is **refused at
  startup** rather than ignored: a cell that turned the switch on without moving `Tenancy:Mode`
  would get neither the refusal nor the warning it asked for.
- **The laws are tested, not remembered.** `TenantPolicyAudit.Unwalled` reads a migrated
  database back against the model and names every tenant-scoped table whose policy is missing,
  not enabled or not forced — the database-side twin of `TenantAxisTests`, and what keeps each
  chain's hand-written list true when a later migration adds a table. The behaviour itself is
  measured by the Stack's own tenancy suite, which is the one suite in the house that connects
  as a role the policies apply to by design. Every other connects as whoever `PGUSER` names, a
  superuser on a workstation and a role the policies meet on a shared machine (testing.md), so
  a count past the wall either reads as the tenant it counts or is a case only a superuser can
  stage.

## The install's own rows, and the one law that decides which they are

The wall's one exception is a marker on the entity's own file: `IInstallScoped` (`NSail.Data`,
beside `IVersioned`). The pass skips a marked entity — no column, no filter, nothing to stamp —
so one planted row answers every tenant, and a scope that resolved none reads it too. Which
entities wear it: org-map.md (the codebase's own map; in nsail, `plugins/nsail-kits/doctrine/org-map.md`), Shared. The
Stack's own `TenantState` wears it too, and is the one marked entity that names a tenant in a
column of its own — it is the install's record ABOUT a customer rather than reference data (The
install's own record, below). So does `DeclaredFeature`, which names no tenant at all: it is what
the install declares about ITSELF (What this build declares, below).

**An entity a tenant can WRITE is the tenant's**: the editor's existence is the classification.
Under a per-tenant database the customer already edits such rows freely, so marking one
install-scoped would not share reference data — it would let one customer rewrite everybody's.
That is why `Role`, `Policy`, `Currency` and `VoucherType` are NOT marked: each ships a screen
(`UpdateRolePage`, `UpdatePolicyPage`, `CreateCurrencyPage`, `UpdateVoucherTypePage`) — and why
`Country`, `Province` and `City` are not either: the lookups' quick add writes them. If a marked
entity ever grows an editor, it crosses sides in that same PR.

**The law is directional**: *an install-scoped row may never hold a required foreign key into a
tenant-scoped table; a tenant-scoped row may reference install-scoped rows freely.* Shared
pointing at private is the wall crossed backwards — one shared template naming one shop's
account, wrong for everybody else and reachable from outside its owner. Private pointing at
shared is using the furniture. `TenantAxisTests` encodes **the law, not the resulting list**, so
the next entity that tries the illegal direction fails CI. It is what puts `Account`,
`EntryTemplate` and `VoucherTemplateLine` on the tenant's side: the chart is the shop's own
(`CreateAccount`), so everything that names an account belongs to the shop.

## The org is the other axis, and its map is a page of its own

The tenant is a wall; the **org is a branch inside one**, and it filters far less. Which rows it
filters is org-map.md (the codebase's own map; in nsail, `plugins/nsail-kits/doctrine/org-map.md`): every entity of every kit and app classified once —
org-scoped if it records something that happened AT a branch, tenant-level if the company owns
or defines it, shared if nobody edits it (exactly the `IInstallScoped` set). The same page
classifies every MESSAGE that reads or writes those entities (Messages — where each send
stands): which name a branch, which consolidate over the seat's, what protects a row a send
names by id, and where the axis is declared and nothing constrains it.

## The org filter: a subtree WHERE no handler writes

By-id read sites number in the hundreds (`GetWorkOrder`, the shared `Load(id)` behind every
work-order transition, …), so scoping them is a WHERE set where the model is assembled, never a
hand edit per site. A model-wide pass (`OrgFilter`, beside the tenant column's) puts a query
filter on every entity the map classifies **org-scoped**, and a by-id read from outside the
operation's subtree answers not-found.

- **The classification is the entity's own file**: `IOrgScoped` (`NSail.Data`), the positive
  twin of `IInstallScoped`. The map decides what wears it; the pass reads only the marker.
  `Membership`, `Branding`, `OrganizationChannel`, `OrganizationLocation`, `Relationship` and
  `Asset` carry an organization column and are NOT marked — the column says which branch the row
  is ABOUT, and the rows that define the org graph are read to COMPUTE the scope, so scoping
  them by it is circular. Therapy's `ConsultingRoom` is not an Organization: its column says
  where the room stands, which is the axis, so it wears the marker like `Store`.
- **The pass adds no column.** An entity that records where it happened declares
  `OrganizationId`; a **rider** — a line, a tender, an attendee — declares none and reaches its
  head's through the required reference it cannot exist without (`WorkOrderLine.WorkOrder`,
  `VoucherLine.Voucher.PointOfSale`): the map's *a row that inherits its answer states its
  parent*, made mechanical. So: no migration, nothing to stamp, and **a rider's answer cannot
  drift from its head's** — a stamped copy could, on exactly the rows a background job writes
  (`HorizonJob` materialises appointments under no session).
- **The visible set is a SUBTREE, reached through the context** (`IHasOrgScope`, the org axis'
  `ITenanted`) so EF rebinds it per operation. Read from the root org it is every branch; from a
  branch, that branch's own — the organization selector's law, applied to rows.
- **The subtree is the organization the MESSAGE names, else the session's.** A message carries
  its organization in a `[PolicyField(RestrictAs.Organization)]` field, the policy says which
  values this caller may put there (permissions.md), and the filter reads that branch — a caller
  the gate let ask about B reads B, not an empty slice of A. A message with no such field, or
  with it null or `Guid.Empty`, names none and the session's organization answers — every by-id
  read and every transition. Several fields, or a collection, read the **union** of their
  subtrees. The filter re-checks nothing (it stays plumbing, never a second policy), but it does
  ask the gate what the gate looked at:
- **It follows the field only where the gate READ the field.** A send an implication alone
  allowed (`[Requires]`, permissions.md) met a gate that answers the key and the audience and
  ignores values on purpose, so its organization field carries no permission — the caller's own
  subtree answers. The gate leaves the verdict on the flow (`AmbientAuthorization.FieldsVetted`)
  and the interceptor reads it. A reaction or a delegated send the gate exempts asks nothing and
  reads the verdict of the gated send it runs behind; where no gate ran at all — a fixture, a
  queue delivery, the system's own send — the field is taken, because no value there is
  unchecked.
- **The subtree is walked once per operation, never inside a query.** The chart only names a
  row's parent, so a WHERE cannot climb it: `RelationProvider.GetDescendants` is `GetAncestors`
  read downward, one level per query, no recursive CTE (shallow trees), and
  `OrgScopeInterceptor` (Iam) enters the answer onto the operation's scope behind the gate — a
  caller the policies refuse pays for no walk. A leaf branch costs one query, the root of a flat
  chart two. No ancestor-path column, no closure table. **The outer message decides**: a send
  nested inside the operation finds the scope entered and asks nothing.
- **A GRANT may say its reads cross the branches, and where the session stands says nothing
  about it**. What somebody holds towards the whole
  company rather than towards one of its counters — Optical's Cliente — is read from every branch,
  and the filter learns it from the policy that allowed the send: `Policy.EveryOrganization`,
  authored on the row (`PolicyBuilder.AcrossEveryOrganization`, the editor's *Reads every
  organization*), carried behind the gate beside `FieldsVetted` and answered with
  `OrgScope.Everywhere`. A message that names a branch anyway is asking for less and gets it.
  **No role is classified and no landing rule decides what anybody sees**: each screen is answered
  by its own policy — the customer's pinned `PartyId == @me` and across the branches, the
  counter's filtered by org — and somebody holding both reads both, each through the grant that
  allowed it, with nothing merged between them (permissions.md, Core doctrine). A row that crosses
  the branches while pinning nothing is a blanket cross-branch grant, which is its author's call.
  Where the session stands still decides where somebody *operates* (`OrganizationHierarchy.PickDefault`:
  the saved preference, else the shallowest membership). The Cliente membership itself is minted
  at the root for the same reason the grant crosses — a Cliente belongs to the óptica and not to a
  counter — and which memberships are of that kind is a **product's** word, never a kit's
  (`IPortalRoleProvider.GetPortalOrganizationId`).
- **Work that stands in no branch reads every branch** (`OrgScope.Everywhere`) — the org axis'
  `Guid.Empty`, not its `null`. A background job, a tenant's first touch, a migration and an
  anonymous request are the company's own work; a job reading no branch's rows would sweep
  nothing and write rows nobody can see. It is the one state a message cannot narrow, whatever
  field it carries. The **tenant** isolates customers; the org scopes access inside one.
- **The two axes are orthogonal and both filters apply.** EF holds one filter per key, so the
  tenant's is named `Tenant` and this one `Org` (EF refuses an anonymous filter beside a named
  one). Behaviour is identical under `None`, `MultiDb` and `SingleDb`: the org filter reads a
  message and a session, not a mode.
- **`IgnoreQueryFilters` stays refused**, and EF 10's per-key form with it: a call naming one key
  could keep the tenant wall and step over the branch scope. `OrgAxisTests` holds the sweep —
  every marked entity filtered, every organization column classified or answered with the map's
  sentence, every required reference into an org-scoped row itself org-scoped, no call site
  opting out.

**A head across a kit boundary is answered by carrying the column, not by an exception.** A
rider whose head the model cannot see states its branch itself: `ArcaAuthorization`'s
`VoucherId` is a soft reference into a peer kit, so the model holds no join to the voucher's
point of sale — it declares `OrganizationId` and is stamped where the row is written, off
Accounting's authorization request, which already knows the branch. No row the map calls
org-scoped is outside the filter; `OrgAxisTests.TheColumnIsNotTheAxis` holds the columns that
are not the axis at all.

**A stamp is not a ride: it does not follow the head when the head moves.** A rider is read
through its head and answers wherever the head stands; a stamped row keeps the branch it was
written at, so a head that changes branch leaves its stamped satellites behind, invisible from
the branch that now owns the work. Whoever moves the head owes that question an answer —
`UpdatePointOfSale` refuses to move a till that still has an issued comprobante no authority has
granted, because after the move the destination is the one branch that may authorize it and the
one branch that cannot read the attempts already made for it.

**An in-use guard that must NOT find a row fails open when it is filtered** (nsail's `plugins/nsail-kits/doctrine/org-map.md`, G2): a
delete asking whether any org-scoped row still names the id it is about to remove reads only the
caller's own subtree, so a row standing in another branch answers "free" and the delete hits the
provider's `Restrict` constraint instead of the `InUse` refusal it exists to pre-empt. The guard
is answered where the org axis allows reading every branch, `OrgScopeProvider.ReadEverywhere` —
`Enter(OrgScope.Everywhere)` for the one query, then back to the operation's own scope, never
`IgnoreQueryFilters`. The direction is what decides it: a guard that must FIND a row (a
workshop's store, a voucher's point of sale) fails closed under the same filter and stays as it
is.

**This filter does NOT answer which branch a caller may name.** It reads the message's field;
the gate says whether this caller may put that value there — so a marked field no policy
constrains is a filter pointed wherever the caller likes. Which messages carry the field, which
consolidate without one, and what the shipped policies pin it to: nsail's `plugins/nsail-kits/doctrine/org-map.md`'s message table,
held by `OrgAxisMessageTests`. The two halves lean on each other on purpose: because this filter
answers an omitted field with the seat's own subtree, a policy pinning that field to
`@memberOfOrDescendant` — the one symbol whose permitted set CONTAINS that subtree — lets the
omission through rather than refusing every by-id site. `@current` and `@memberOf` stay strict,
because there the fallback reaches below what the symbol allows (permissions.md, Null
semantics).

**The party axis** is the other half, answered in nsail's `plugins/nsail-kits/doctrine/org-map.md` (The party axis) on purpose. A
membership and a relationship are EDGES the scope is computed FROM, so no model-wide filter can
touch them without circularity; the two lists of one person's edges write the subtree WHERE
themselves, against the set this filter compares to, read from `OrgScopeProvider` rather than
walked again. It is the one place a handler writes this WHERE.

## First touch bootstraps, and onboarding is the proxy's block, the roster and this

Under `SingleDb` there is no database to create and no chain to apply: a new slug arrives at a
schema that is already there and rows that are nobody's. `TenantBootstrap` — the twin of
`TenantMigrator`, over the same advisory lock, in-process turn and per-process memo
(`FirstTouch`, First touch migrates below) — plants what
the app says a tenant is born with (`ITenantSeed`, registered with `AddTenantSeed`), once per
slug. So **provisioning a tenant is writing the Caddy block and, on a cell that declares a
roster, filing the slug on it first** — off the roster the first visit is a 404 and plants
nothing (Caddy assigns the tenant, below). Nothing else exists to do; the proxy secret is the
installation's, set once.

- **The seed is a chain, and the tenant has a history of it.** `ITenantSeed` is an ordered list
  of named `TenantSeedStep`s and each touch runs the ones this tenant has not, so a step added
  after a tenant existed still reaches it. `AppliedSeedStep` is that history and one of the
  Stack's three tables (`TenantState` and `DeclaredFeature` are the others): one row per step per
  tenant, written in the SAME transaction as the step's rows, so a step that throws is not
  recorded and is tried again. It has rows only where rows are a tenant's; under `None` and
  `MultiDb` the install's EF chain is the truth and the table stays empty. **The memo is per
  process on purpose**: a deploy restarts the process, so a step that deploy added runs on the
  first touch after it — a request's, or a per-tenant job's pass for a slug already planted.
- **The touch is the tenant's, not its caller's.** It runs on the host's stopping token, never
  the request's abort: a caller that leaves mid-touch (a reload, a closed tab, a proxy that gives
  up) would otherwise cancel a step's transaction in flight and end the request 500. A host that
  stops ends it, so a shutdown never waits on a seed, and the step's transaction makes that safe:
  the next process runs it again. The migrating touch below holds to the same rule.
- **A step's name is frozen the day it ships**, like a migration id: the history stores it, so
  renaming one makes every tenant run it again. Append, never edit.
- **What a process holds of a tenant's rows in memory is that tenant's, and the touch empties
  it.** A singleton that caches rows keys them by the tenant it read them for (one set per
  process would be whichever tenant loaded first) and registers with `AddTenantCache<T>`
  (`ITenantCache`): every first touch, the migrating one included, calls `Forget(tenant)` once its
  work ran, because a background job can enter a tenant and read before any request touched it.
  Iam's `PolicyStore` is the one there is.
- **What is planted is everything the tenant owns**: the organization, the administrator (party,
  user, `admin`/`admin` login), the membership pointing at the tenant's OWN administrator role,
  and the tenant's roles, policies and currencies. An app composing Accounting adds the
  accounting skeleton — the chart, the voucher types, the entry templates and the voucher
  template lines, re-pointed at its own accounts. The skeleton's shape is one; what hangs on it
  is the app's market (Optical's chart is an óptica's, Therapy's a consultorio's). Every app
  composing Directory adds the geography — every country and Argentina's places
  (geography.md (nsail: `src/Kits/Directory/docs/geography.md`)).
- **The shape comes from the app's own `Seed.*` blocks, never from a second copy** — the
  geography from the kit's own documents, which the migration reads too — and a tenant
  whose skeleton drifted would be a second product. The ids do not: each derives from the
  INSTALL's frozen id (`TenantKey.For(slug, wellKnown)`), so two processes planting one tenant
  write one set of rows and a restart writes the same ones.
- **The migration's own SeedCore rows stay**, because `None` and `MultiDb` need them. Under
  `SingleDb` they carry no tenant, match no filter and are read by nobody — harmless, dropped at
  the next compaction of that seed.
- `ImportStarterPackHandler` therefore asks for the root organization it can SEE rather than
  naming the seeded id: that id is the install's, and a tenant's derives from its slug.

## A frozen id is a row's NAME, and the seam answers it in this scope

The tree names some rows by constant — every id in `SeededRoles.All`, and the accounts and the
currency `AccountingSettings` defaults to. Where rows belong to a tenant, those constants name
the install's row, which the tenant cannot see: a read joins nothing, and a write naming it is
refused by the tenant-carrying foreign key (23503) — the request fails where it used to save a row
that joined nothing. **`TenancyProvider.Row(wellKnown)` answers "that row, in
this scope"** — the identity where rows are the install's, `TenantKey.For(slug, id)` where they
are a tenant's. It is the function the first touch derives with, so a handler resolving a frozen
id lands on the row the tenant was born with.

- **The set is closed and declared, never discovered.** `WellKnownRows` holds the ids,
  contributed with `services.AddWellKnownRows(...)` beside the constants (`SeededRoles.All`,
  `AccountingSettings.WellKnown`) — where the ROWS are composed, so a host that takes the data
  takes the set. An id outside it passes through untouched, which lets the seam be pointed at a
  stored setting: the customer's own choice is not a well-known row.
- **Translate at the boundary, once**: `CustomerManager.Ensure`, `PartyHandler`'s `RoleIds` (a
  screen and a deep link keep sending the frozen id), and `DbSettingsManager` for any settings
  type that says it names them (`INameWellKnownRows`). Nothing translated is written back
  untranslated — the stamp guarantees the row written is this scope's.

## A document is a caller too, and every id it carries is answered

A starter pack is a list of message invocations shipped as data, so it writes rows like any
handler — but it also CREATES them, with ids fixed in the file, and the primary key carries no
tenant. A pack id written verbatim is one row in the whole install, so the second tenant of a
cell replaying the same document collides on it: a unique violation at onboarding's Finish, which stays
a failure (a primary-key collision is not mapped to `AlreadyExists`), not one the replayer could skip.

**`TenancyProvider.Owned(id)` answers a document's guid** the way `Row` answers a handler's
constant, and tells only one class apart: an id the install SHARES — the seeded rows of an
`IInstallScoped` entity, declared with `services.AddInstallScopedRows(...)` where those rows are
seeded — answers itself, because there is one of that row and it is everybody's. Everything else
is a row of the importing scope and derives through `TenantKey.For`: what the tree freezes and
the first touch copies, what the document creates, and what it points back at. The derivation is
a function of the id alone, so both ends of a reference inside the document land on the same
value and nothing has to tell a creation from a reference.

- **One door, so no reader can skip the seam**: `PackLoader` resolves before it deserializes,
  and both callers — the onboarding wizard's `ImportStarterPack` and the Starter card's
  `ImportStarterCatalog` — read through it.
- **The laws are tested, not remembered** (`StarterPackScopeTests`, `TenantBootstrapTests`): no
  pack may name a row the first touch copies; every id a pack carries comes out derived unless
  the install shares it; two tenants replaying one pack write disjoint ids; and every row of
  every install-scoped table is declared — read from the model and the database, never from a
  list.
- **A row this scope already owns arrives as a token, not an id** — `{{OrganizationId}}`,
  substituted after the guids are answered, because answering it twice would send the document
  at a row nobody has.

## Caddy assigns the tenant, Postgres is the registry

Under `MultiDb`, **the tenant comes only from the proxy** and **there is no catalog database** —
a third runtime dependency buys nothing Caddy and Postgres are not already telling us:

- **Caddy is the whitelist.** Each tenant's site block — written at provisioning — strips any
  incoming copy of `X-NSail-Tenant` and writes its own (`header_up`). The wildcard demo route
  takes its slug from the host's label (`{labels.N}`), a custom domain from its own block: same
  header, two sources, and **the app never parses the Host**, so it cannot tell them apart.
  `TenancyMiddleware` (`NSail.BaseServices.WebApi`) reads that header; the
  header arriving twice is not a slug and is refused like any malformed one.
- **The installation's proxy secret.** The proxy also writes `X-Proxy-Secret`
  (`Tenancy:ProxySecret`), one value for the whole installation, not per block: when configured, a
  request without it is **403** before any tenant is resolved or created; unconfigured outside
  Development, the host refuses to start, naming the key, since the tenant header would be
  believed from whoever sends it.
- **Postgres is the registry — under `MultiDb`.** `TenantDatabases` derives the name as
  `{product}_{cell}_{tenant}` — `Tenancy:Product` and `Tenancy:Cell` from the cell's own
  configuration, the tenant from the header — and the row in `pg_database` **is** the truth that
  the tenant exists. Unknown slug → no database → **404, answered before authentication** and
  creating nothing (`/_framework` and `/_content` skip tenancy and are served). Only the database moves per tenant; server, user and password stay the
  install's. The lookup is memoised per name — longer for a hit, shorter for a miss
  (`Tenancy:DatabaseHitSeconds`, `DatabaseMissSeconds`) — so a flood of one unknown slug is one
  round trip, and a tenant Ops provisions is served within the miss window, and one Ops drops or moves still
  resolves until the hit window lapses, failing on connect rather than 404.

Under `SingleDb` there is no registry and no database name, so the install's **declared roster**
(`TenantRoster`, below) is the truth that a tenant exists: a cell that declares one — a
`Tenancy:Tenants` naming a slug, or a `Tenancy:TenantsFile` at all — answers **404** to a slug the
roster does not name, ahead of authentication and **before anything is planted for it**
(bar `/_framework` and `/_content`, which skip tenancy). A site
the proxy still routes to a cell its tenant has left must not get a second, empty copy of that
tenant there. The file is parsed again whenever its last-write time or length changes (once per
version, not per request), so a tenant filed by whoever provisions it is served on its next visit
with no restart; a named file that cannot be read **fails the request** — never served as if the slug were known. A cell that declares no roster
has only the proxy's whitelist, and a well-formed slug **is** its tenant. A malformed one is 404
in every mode, ahead of everything.

`TenantSlug.Normalize` is the one gate between the header and a database name: lowercase
alphanumerics and the hyphen, case folded, **anything else refused rather than repaired** —
stripping a character folds two words onto one tenant, which is the leak, not the fix. A
composed name Postgres would truncate at 63 bytes is refused for the same reason.

## The install's own record of a tenant: its state, its plan, what the plan includes and what it is born with

Everything above is a tenant's own rows. **`TenantState` is the install's record ABOUT a
tenant** — whether it is served at all, why, until when, which plan it is on, what that plan
includes and what the tenant is to be born with — and that is the whole of why it is the
Stack's and not a product's: the state of a customer is identical in every product, and
answered twice it would be answered differently.
It is the second of the three tables the Stack
owns (`DbContextExtensions.ApplySetups`, beside the seed history, for the same reason: a
product that forgot to compose it would serve a suspended customer).

**The contract, because the writer is not this codebase.** Whoever operates the fleet writes
the row — today by hand, next the Ops runner over the cell's own Postgres — so the columns are
the contract and the Stack only reads:

| Column | Type | Written as |
|---|---|---|
| `TenantId` | `uuid`, primary key | The tenant's `RowKey`: `TenantKey.For(slug)` where the wall is the tenant column, `Guid.Empty` where it is the connection or there are no tenants — exactly what the shadow column carries on every other table |
| `Status` | `varchar(32)`, not null | `Active` or `Suspended`. Compared, never parsed |
| `Plan` | `varchar(32)`, null | The plan's word, carried and not interpreted — **the Stack names no plan and knows none** |
| `Entitlements` | `jsonb`, null | What that plan includes: one key against a flag or a number — **the Stack names no key and knows none** either. `jsonb` and not text because this writer amends ONE key of the bag in plain SQL |
| `EntitlementsUpdatedAt` | `timestamptz`, null | When the bag was last written. "Has my write landed" is a real question asked of this row, and the memo below is why the answer is not immediate |
| `Bootstrap` | `jsonb`, null | What the tenant is to be born with — its first user, the house login's password hash — read by the product's own first-touch seed step. **The Stack names no key and knows none**: the bag is the writer's contract with the product, carried here like `Entitlements`. Written before the tenant's first request, because a tenant already planted reads it no more; it stays on the row afterwards as what was asked, and a move carries it with the rest. Null is the tenant every product seeds with nothing asked. `[NotPersonal]` like its sibling bag, though a login name and a customer's name ride in it: no kind fakes a `jsonb` object and keeps it one, and the hash is a secret, which [data.md](data.md) leaves to whoever restores a copy |
| `Reason` | `varchar(32)`, null | Why it is paused: `Maintenance` (a deploy, a big change, a maintenance stop), `Move` (between rings or servers), `Payment`. Compared, never parsed — it changes nothing about whether the tenant is served, only the words its page gets |
| `SuspendedFrom` | `timestamptz`, null | When the pause opens. No `SuspendedFrom`, no window |
| `SuspendedUntil` | `timestamptz`, null | When it closes, or null for a window with no end. It is also what the page says the service comes back at |
| `Message` | `varchar(500)`, null | Plain text the tenant's people read under the generic words. The writer is trusted and the text is escaped anyway: the page is markup |

- **A pause is either the switch or a window, and they are independent.** `Status = Suspended`
  is the immediate, open-ended switch. A window is `now >= SuspendedFrom` and
  (`SuspendedUntil` is null or `now < SuspendedUntil`) — a maintenance stop, a billing cut or a
  move written ahead of time. Either one suspends; a row with neither is active, and so is a row
  carrying only an end (an end with no beginning is what the switch wears to say when it comes
  back, not a suspension of its own). **Nothing schedules anything**: the window is judged
  against the clock in the gate on every request, so no job has to run at the minute it opens,
  nothing flips `Status`, and the cut lands to the second. Which is also why the switch is not
  lifted by a window that has closed — an operator who wants the pause to lift itself writes the
  window and no switch.
- **A tenant with no row is active**, and so is one whose `Status` this Stack does not know.
  Absence is the normal state of every customer nobody has had to act on, so the table is empty
  until something is suspended — and a typo in the writer's hand must not take a paying customer
  down. The gate refuses what is positively suspended and nothing else.
- **It is `IInstallScoped`, and the tenant it is about is a column of its own.** The row is not a
  tenant's, nothing inside the app writes it, and no filter hides it — so one query reads the
  whole cell's state where the cell shares a database, and `TenantStamp` skips it **by the
  marker** rather than by the absence of a tenant column, which is the one entity where those
  two answers differ.
- **Its migration is the product's, like every other table's.** The Stack authors no chain: the
  table enters a product on the migration that follows the pin carrying it, and
  `TenantStates` is created there exactly as `AppliedSeedSteps` was.
- **The row is memoed for minutes; the clock is not** (`TenantStateMemo`, the process-wide memo
  behind `TenantStates`, for `Tenancy:StateCacheSeconds` — a few minutes, whose default and floor
  are `TenancyOptions`'; zero is refused rather than read as "no memo").
  A primary-key lookup on every request of every tenant bought almost nothing: what it read was
  the same absent row. So the row is held per tenant (`TenancyProvider.StateKey`: the slug under `MultiDb`, where every
  tenant's `RowKey` is the install's own `Guid.Empty`; the row key elsewhere), a missing one included, and whether a held
  row's window is open is still asked of the clock on each request — the memo delays the *row*,
  never the *cut*. **What it costs is stated and not hidden:** the row is written by a program
  outside this process, so a suspension written now reaches a running install when its entry
  expires, and so does a restoration. Suspending for abuse is therefore not instant; an install
  that needs it closer shortens the setting, and whoever writes the row waits the window out
  rather than watching for an effect that has not arrived.
- **What the plan includes is read permissively, and refused in the gate.** `Entitlements.Read`
  (`NSail.Security`) turns the bag into flags and ceilings, and **every answer it does not find
  positively written is the permissive one**: no bag, an empty bag, a key nobody wrote, a value
  of the other kind and text no parser can read all come back "enabled" and "no ceiling". The
  fleet's bags are empty the day the column ships, so a restrictive default would cut paying
  customers off on deploy day — the same rule an unknown `Status` is read by, for the same
  reason. What a key's own default is belongs to whoever declared the key; the Stack reads the
  bag and nothing else.
  - **Who declares a key: the module that enforces it, never a central list.** A kit contributes
    its keys through `IFeatureContributor` — the shape of `ISettingsContributor` and the same
    reason — registered with `AddFeatures<T>`, and the Stack gathers them into `Features`. Each
    entry states the key, its `FeatureKind` (`Flag` or `Limit`) and **its default**, and
    `Features.IsEnabled`/`Features.Limit` are what turn a bag's silence into that default. A key
    nobody declared is open and uncapped: a mark naming one is a defect for the suite that reads
    the composed products to catch, not a door to close on a running install. Each install
    publishes the set its own build declares, so whoever writes the bag can type against it (What
    this build declares, below).
  - A message declares the feature it belongs to with `[RequiresFeature("key")]`
    (`NSail.Security.Annotations`), and `SecurityManager` refuses it **ahead of every policy**
    when the bag says the feature is off: `AuthorizationResult.FeatureOff` names it and the gate
    answers `SecurityProblem.FeatureUnavailable` — 403, but **not** the permission refusal.
    No grant widens a feature nobody bought, so a caller told "you do not have permission" would
    be sent to an administrator who cannot help them. `PreAuthorize` reads the same bag, which is
    how the page, the menu entry and the row action stop being offered at all
    ([permissions.md](permissions.md)).
  - The bag reaches the gate through `FeatureProvider`, permissive in the base
    (`Entitlements.Unrestricted`) exactly as `RelationProvider` is, and answered off the row by
    `TenantStateFeatureProvider`, which `AddBaseWebApi` registers. A mode that resolves no tenant
    registers no `TenantStates`, and a client has none either: both keep the permissive base,
    which is also why an install nobody wrote a bag for behaves as it did before the bag existed.
  - **A ceiling never blocks the work.** A limit that is reached is stated — how much of it is
    used, beside the figure — and the next act still succeeds; nothing is suspended by a number.
    A flag is the hard half and a ceiling is the soft one, and nothing reading this table may
    swap them.
  - **The one declared exception is a request budget**, because it is a rate and not an
    allowance: refused past it, the work is deferred rather than lost, and without it one
    tenant's flood is spent out of every other tenant's share of the install.
    `RequestBudgetMiddleware` (`NSail.BaseServices.WebApi`) counts the authenticated message sends
    of each tenant — keyed by slug, since under `MultiDb` every row key is the install's — in a
    window of a minute, and past the figure answers 429, the `TooManyRequests` problem and
    `Retry-After` in the seconds left in the window. An anonymous send is not counted: a public
    door's flood is the internet's, and spent out of the tenant's budget it would refuse the
    tenant's own users. The window is the process's, so behind N replicas a tenant is served up
    to N times the figure. The figure is asked of `RequestBudgetProvider`, whose base
    has none: **the Stack names no key**, so a product that sells a budget overrides it, reading
    the key it declared through `FeatureProvider.Limit`. A figure of zero or less is no budget —
    refusing every request is a suspension, and that is the state row's word, never a number's.
  - **A flag off closes a road; it never hides what already went down it.** What the tenant's own
    rows record of a feature stays readable where it was read before. And a flag answers a
    PRESSED send: what the system sends on its own passes no gate (`AmbientPublish`), nor does a
    delegated send (`DelegatedSend`), so whatever carries those sends is what has to find the
    road shut.

- **A suspended tenant's requests answer the suspended page** (`TenantStateMiddleware`,
  immediately behind `TenancyMiddleware`): 503 and the page to a browser, 503 and the `Suspended`
  problem to a program — the same `Accept` negotiation the error handler makes, asked through the
  one `RequestNegotiation.PrefersDocument`. 503 and not 403 because nothing is wrong with the
  caller or their credential and nothing they can do changes the answer. The refusal stands ahead
  of authentication, so a suspended tenant cannot mint a ticket either.
- **What is not a request is asked too.** An open circuit's sends never pass the pipeline again,
  so `TenantStateInterceptor` (registered by `AddBaseWebApi`) asks the same memoed state on every
  send and answers the same 503 `Suspended`. The send's outermost scope is its own and never
  the circuit's, so it reads the tenant from the flow: `TenancyCircuit` enters the circuit's
  tenant on every inbound activity, which is also what the send's `DbContext` connects by. A
  held push feed — an SSE line, a hub connection — is asked once a second through
  `PushAudience.Watch` and is closed when the answer turns.
  Both read the memo, so the bound is `Tenancy:StateCacheSeconds` (plus that second for a feed),
  and a feed opens a scope only when the memo's window for its tenant has expired. A failed ask
  is logged and asked again next tick: the watch never ends on an error, because a feed whose
  watch ended keeps listening past every later suspension. A system session is exempt — the
  runner has its own check, below.
- **The page carries its own styling and links nothing.** Every asset of an install is an
  endpoint, and endpoints run behind every middleware — so a document that linked a stylesheet
  would be refused its own stylesheet and arrive bare. That is the design and not its cost: a
  suspended tenant reaches nothing of the app, not its bundle, not its brand, not a font, and
  no part of that page can fail to render. It is why the page is `SuspendedDocument` and not a
  sibling of `NsPageFace`.
- **It speaks the install's default language**, from the Stack's own catalog in
  `NSail.BaseServices.WebApi`. The gate stands ahead of the step that resolves the reader's
  language, because a suspended tenant is refused before the pipeline does any work on its
  behalf — and the install's default is then the one answer that is not a guess, the same one the
  background runner gives for the same reason. A `SuspendedUntil` it states is in UTC and says
  so, for the same reason again: the gate resolves no reader, and a zone it guessed would be
  worse than one it names.
- **The page words itself by `Reason` and says nothing it was not given.** Work on the service
  (`Maintenance`, `Move`) says so and promises a return; everything else — `Payment`, a word this
  Stack does not know, no reason at all — gets the generic words, which are the only honest ones
  for a pause the page cannot explain. Under them it draws, when there is one: when the service
  comes back (only while that is still ahead), the row's `Message`, and the install's
  `Tenancy:SupportContact`. The contact is the **install's**, because it is the operator and not
  the tenant that lifts a pause; empty means no line, and a tenant that wants its own words puts
  them in `Message`.

## What this build declares, published for the writer of that row to read

The table above is written from outside and read here. **`DeclaredFeature` is the one that runs
the other way**: the entitlement keys the build composed into THIS install declares, written by
the install at startup and read by whoever operates the fleet. It is the third and last table the
Stack owns, and the only one the app writes outwards.

The reason is the gap between the two programs. A key exists because a module enforces it
(`IFeatureContributor`, above), so what can be sold on an install is a fact of the build running
*there* — and the program that writes the bags is one program for a whole fleet, often a version
ahead of the install it is writing to. Without this table that program would have to offer its
operator the keys *its own* build knows, which is a different list the moment a cell runs behind.

| Column | Type | Written as |
|---|---|---|
| `Key` | `varchar(128)`, primary key | The key as the module that enforces it spells it, under the model's case-insensitive collation — which is `Features`' own rule for two spellings of one key |
| `Kind` | `varchar(16)`, not null | The `FeatureKind` word, `Flag` or `Limit`. Text and not an enum because the reader is outside this codebase: a word it does not know must leave it reading the rest of the row |
| `Enabled` | `boolean`, not null | What a flag answers where a tenant's bag is silent |
| `Limit` | `numeric`, null | What a ceiling answers there, or null for no ceiling at all |

- **Rewritten whole at startup, which is the only moment it can change — and advisory.** The catalog is gathered
  from the modules composed into the process, so what a build declares is a compile-time fact and
  a deploy is the one event that moves it (`FeaturePublisher`, `NSail.BaseServices.WebApi` — the
  one composition that reaches both the catalog and the context, since `NSail.Data` references no
  `NSail.Security`). The table then says what THIS build declares: a key that left the build
  leaves the table with it, and the same build twice says the same thing. Publishing is advisory
  and never stops the host: two processes starting together race on a key, so the loser reads
  again and amends what the winner wrote, and a store that keeps refusing (three attempts, spaced)
  is logged at warning and the host comes up. **The table can then still say what the previous
  build declared** until the next start publishes — a reader treats it as what the install last
  managed to report, not as a guarantee about the running build.
- **Amended, never emptied and refilled.** A program outside this process reads it, and a
  delete-then-insert would show it empty to whoever read between the two.
- **An empty table is an honest answer and the reader owes it no entry.** A build that composes no
  module owning a key publishes nothing, and so does an install older than the table itself —
  nothing can tell those apart, and what a reader shows for either is *not reported*, never an
  empty list of keys and never a zero.
- **Two compositions have nowhere to publish to**, and neither is a failure: a host with no store
  composes no context at all, and a mode that connects PER TENANT has no database of its own —
  there the table rides each tenant's database, where the process holds no connection until a
  request names one.
- **It is `IInstallScoped` for the plainest of the reasons**: a key is the install's and no tenant
  holds a copy. No tenant column is stamped on it, no filter hides it, and it owes no row-level
  policy — a policy there would hide from the install what the install itself published.
- **Nothing in the app reads it.** The app's own answer about a key is `Features`, which this
  table is written from; a second reader here would be one question answered twice.

## The credential is stamped, and checked on every request

The tenant wall — a connection or a column — keeps the work inside one tenant; what would
otherwise cross it is the **actor**. So wherever a tenant is resolved (`MultiDb` or `SingleDb`)
sign-in stamps the tenant it ran on into the ticket (`PrincipalFactory`, claim `tenant`), the
adapter reads it back as `Session.Tenant`
(permissions.md), and `TenantClaimMiddleware` (`NSail.BaseServices.WebApi`) compares the two on
every authenticated request:

- **The claim is compared against the header's resolution, never a re-read of the Host.** One
  tenant is reached through a wildcard demo label and through its own domain; a wall that looked
  at where the request landed would refuse one of them.
- **A mismatch answers 401, not 403**: on this install the holder of another tenant's ticket is
  nobody, and signing in here fixes it (permissions.md, the three refusals). **A ticket that names
  no tenant is a mismatch too** — deny by default reads an absence as an absence.
- **Changing tenant is re-authentication.** No switch endpoint, no claim refresh: a different
  tenant is a different sign-in, on a different host, against a different database. The
  organization selector is the other wall and is untouched.
- **Changing the MODE is re-authentication for everybody, and the install has to say so.** A
  flip rewrites which tenant every row belongs to — under `MultiDb` a seeded row is its own id,
  under `SingleDb` the same row belongs to a tenant derived from its slug — while the ticket
  minted before it keeps decrypting, because the key ring is the install's and no deploy touches
  it. That session names rows the filter now hides and reads `NotFound` on a party that is
  right there. Raising `Security:TicketEpoch` is what voids it, and nothing else can: see
  [permissions.md](permissions.md#session).

**The refusal takes the ticket with it.** The wall stands ahead of every endpoint, sign-in
included, so a refusal that left the cookie standing would lock its holder out of the one act
that fixes it — and a ticket minted before the wall existed names no tenant, so that holder is
anyone still carrying a credential from the previous deploy, on their own tenant's host. So the
middleware signs the credential out, then answers as the install answers a caller with none: 401
to an API, the sign-in page to a browser. It cannot do that by throwing — the error handler
answers by clearing the response, and the `Set-Cookie` goes with it.

Under `None` nothing is stamped and the middleware is not installed. Under `SingleDb` it matters
most: the connection is not a wall there, so the credential check is the only thing between one
tenant's ticket and another tenant's rows. Both middlewares install wherever a tenant is
resolved at all — `host.ResolvesTenants()`, either switch; `host.ConnectsPerTenant()` stays for
what depends on the connection wall itself.

**The tenant is ambient, not scope-local** (`AmbientTenant`, an `AsyncLocal`). A request's own
work routinely opens child scopes — a prerendered component resolving a brand,
`DbAnonymousBrandingProvider` taking a fresh scope so two threads do not share one `DbContext` —
and a child scope that could not see the tenant would answer the refusal on a page the request
had already answered. Entering reaches every scope the request opens and no request beside it.
**Work that outlives its request pins instead**: `ResolvedTenancyProvider.Enter` also fixes the
tenant onto its own scope, and `TenancyCircuit` (`NSail.BaseServices.WebApp`) does that at
circuit-open — the one moment a Blazor circuit's scope is still inside the connect request. The
pin reaches the circuit's scope alone, and an event's outermost send runs in a scope of its own,
so `TenancyCircuit` also enters that tenant on the flow of every inbound activity.

**First touch migrates**, under `TenantMigrator`: a provisioned database carries no schema until
the first request reaches it, and that request applies the chain. The lock is a Postgres
**advisory lock on the tenant's own database**, so it crosses processes and replicas with nothing
to install; two concurrent first touches produce one migration and one wait. A per-process memo
keeps the cost off every later request. **Within a process the callers of one touch take turns in
memory before the lock**, so a burst of them — every job's first pass after a deploy, a wave of
first requests — holds one connection waiting and not one each: a wait on the lock holds its
session, and a burst wider than the pool would leave the holder none for its own work. Like the bootstrap's, it runs on the host's stopping
token, so a caller that leaves mid-chain leaves the chain applying. A per-tenant job's pass runs
the same touch for a database a request already migrated, and only for one (A job provisions
nothing, below).

For a host: `ApplyMigrations<T>` and any other startup pass over "the install's database" **do
nothing** under a per-tenant connection — ask `host.ConnectsPerTenant()` — because there is no
install database to migrate and a startup scope resolves no tenant.

## Background jobs: the runner sweeps, the job says whose the work is

A job's own scope resolves no tenant. **The answer is in the runner's contract, so no job
invents one**: `IBackgroundJob.Tenancy` is `TenancyScope.Tenant` or `TenancyScope.Install`,
**with no default** — a job that never answered would answer by accident, as the install, which
reads nothing and cannot write at all.

- **The runner acts on it and the job never does.** For a per-tenant job `BackgroundJobRunner`
  opens **one scope per tenant** and enters it before resolving the job, so `Run` is written as
  if there were one tenant in the world. The durable queue's drain is one of those jobs and not
  a loop of its own, so a `[Queue]` command is delivered in the tenant its send was made in
  (messaging.md, The durable queue). **One tenant per scope** is mandatory: `Enter` pins onto
  the scope and refuses a second tenant, because a context built on the first keeps its
  connection.
- **A job is constructible with no tenant.** Its `Interval` and `Tenancy` are read once, before
  the first tick, from a scope that has entered none — so the constructor must not ask for
  anything that needs one, a `DbContext` above all: its factory asks the scope for a connection,
  and under `MultiDb` there is nothing to answer with. What a pass needs is resolved inside
  `Run`, from the scope's own provider, which is the one the runner did enter a tenant on.
  Getting this wrong is silent: the runner logs the loop as unstartable, returns, and that job
  never runs again in the life of the process.
- **A sweep runs a bounded number of tenants at once, from a start that rotates.** A per-tenant
  tick runs at most `Background:SweepParallelism` passes together (default 2; 1 sweeps in turn)
  and starts one tenant further along the roster than the tick before. Unbounded, one job's load
  on the database would multiply by the roster; in turn and in a fixed order, one slow tenant
  would hold every tenant after it for up to its budget, and the same tenants would always wait
  last. Each pass is still its own async method (the tenant's `AsyncLocal` never reaches a
  sibling pass) on the loop's culture.
- **A tenant that fails costs its own pass.** The catch is per pass, not per tick; the log line
  names the tenant and the sweep goes on with the others.
- **A stopped host enters no tenant left.** The token is asked before each pass, because a pass
  that ends as the host stops returns normally and the sweep would otherwise enter the next
  tenant and run it on a token already cancelled.
- **A host that is gone fails no tenant.** A host disposed before its stop completed marks its
  provider disposed before it cancels the runner's token, so the next pass's scope is refused:
  the runner reads that as the stop and ends the loop, and the tenants left on the roster are
  not logged or counted failed — a teardown is not a job failure, and one error per tenant would
  bury the real ones the `failed` count alerts on.
- **A pass has a budget and a hung one is abandoned.** One pass that never returns (a dead
  socket, a lock) would hold its seat for good and, with every seat taken, stop every later
  tenant, so each pass gets
  `BackgroundOptions.JobTimeout`, overridable per job in `JobTimeouts`: the token is cancelled at
  the budget and, after a short grace, the runner stops waiting, counts the pass failed and logs
  job and tenant; the abandoned pass is still observed, so a fault it throws later, or a scope or
  lock that faults on release, is logged at Error with job and tenant; while the abandoned pass runs, that tenant's later ticks are skipped (counted and
  logged) so a hang holds one scope. `DeferredWork` abandons an item that ignores its token the same way
  (`DeferredTimeout`).
- **A runner's own stop is not a failure.** Both runners end their execute task completed when
  their stopping token cancels, by the host's stop or any other route (the service stopped or
  disposed on its own, a host torn down after a failed start): the host forgives a cancelled
  background service only after its own `StopAsync`, and logs `BackgroundService failed` at Error
  on every other route. Only the stopping token's cancellation, or the host's disposal (above),
  ends them; any other is the item's or the pass's failure or timeout.
- **A suspended tenant is not swept at all.** The runner asks the install's record once the
  tenant is entered and before the job is resolved, so nothing of the job runs (The install's own
  record, above) — the request edge's answer, applied to work no caller started: an open
  circuit and a held push feed have no request either, and are asked on the send and on the
  feed (A suspended tenant's requests, above). It is not a failed pass and not a pass: a
  failure is the job's problem, a suspension is the install's answer about the customer.
- **An install that is a copy runs no job.** `Background:JobsOff` stops every job of the host, per
  tenant and install-wide, because the copy would send the original's reminders, invoices and
  charges a second time. All or nothing, so no job added later runs on a copy because nobody
  listed it. The runner starts no loop and says so in one Warning at startup. `DeferredWork` still
  runs: a person's act on this install asked for it, and no other install repeats it.
- **A pass holds a lock, so two replicas never run one together.** The runner takes a Postgres
  advisory lock per job and tenant (`AdvisoryLocks`, under the keys `FirstTouch`'s `AdvisoryLock`
  uses) on a session apart from the job's, inside the pass's budget and held until the pass ends.
  The runner's locks share that session, one per connection string, because a connection held per
  pass lets the runner alone exhaust a capped pool: every lock holds a connection its own job
  waits for. An abandoned pass keeps its scope **and** its lock until it does. The key names the
  job by its full type name: a lock key identifies its resource, and two kits' `CleanupJob`s are two resources. `JobTimeouts`, the log
  lines and the metrics keep the simple name, which the fleet's config and alert series already
  carry, unless another registered job shares it: then both are named by their full name as
  `Type.ToString()` writes it (a generic's arguments in brackets, no assembly versions), and a
  `JobTimeouts` key by the shared simple name stops the host, because it would budget one of them
  by accident. A runner that cannot take it yields the pass: counted `skipped`, neither ok nor
  failed, and it does not put the overdue clock back — this runner cannot tell a sibling's pass
  from a sibling's hung lock. It fences **overlap**, not repetition: replicas tick on their
  own clocks, so a job whose passes do not overlap still runs once per replica per interval — a
  job that must run once per interval across replicas needs a lease, not this. A store that is
  not Postgres takes no lock. **Under a per-tenant connection every pass locks on the cluster's
  maintenance database**, the one the roster is read from, under a key of the cell's
  `{product}_{cell}_` prefix, the job's full name and the tenant (none for install-wide work): a
  neighbouring cell or product on the server is not a sibling, install-wide work has no install
  database to lock on, and a lock on each tenant's own database would hold a session there per
  tenant the replica sweeps. The durable queue's drain is a job like any
  other: a tenant's drain runs on one replica at a time. A restart or an administrator's terminate
  ends the session the runner's locks share as well as those the pool holds idle, so when a
  lock's first command learns its session was ended (`57P01`, `57P02`, a closed socket) it asks
  once more, on a fresh session because Npgsql emptied the pool when that one broke (the session
  setting, above). Once: any other failure, or a second one, is the server's answer — and where it
  is a restart's, the whole pass runs again ([data.md](data.md#a-database-restart)); otherwise it
  fails the pass at Error. The locks an ended session held die with it, so **every** pass holding one there
  runs unfenced until it ends — the price of one session for a runner's locks, paid only when the
  server ends it and announced then: a Warning names the jobs and tenants that held one. Under `SingleDb` a tenant's pass meets the ended session earlier, in the tenant setting
  its state read writes, which recovers on its own (the session setting, above).
- **A job runs in the install's default language, and so does a deferred item.** No request sets
  a culture on a loop or on a queue's consumer, so the runner sets `Language:Default` as
  `UseRequestLanguage` does on a request; `LanguageProvider` then seeds itself with "es" instead
  of the invariant "iv", and a send from a job or from `DeferredWork` finds the template a request
  would. The culture is per loop and per deferred item: it neither outlives the work nor reaches a
  request. A host that configures none keeps the ambient culture, which is what
  `HandlerHost`'s inline drain leaves a fixture on — so the language a deferred send asks for is
  proven in `NSail.Background.Tests` and nowhere a fixture reaches.
- **The roster is declared, never guessed** (`TenantRoster`), and under `SingleDb` it gates
  requests as well as sweeps (the 404 above). Where the wall is the connection, the provisioned
  databases ARE the registry and are read whole — the same truth a request
  resolves against. Where the wall is the tenant column there is no registry, so the install
  states it — in **`Tenancy:Tenants`**, comma-separated,
  read once and refused at startup if one entry cannot be a slug, and in the file
  **`Tenancy:TenantsFile`** names, one slug per line, the union of the two. Rows cannot answer
  the question — a query spanning tenants is what the filter refuses, and `DISTINCT TenantId`
  would name whoever has written rather than whoever exists.
- **The file is the same declaration, where whoever provisions a tenant can write it.** It is
  **read again whenever it changes**, never bound once, so an install whose tenants come and go has
  each new one swept on the next tick with no restart — and the roster is still declared, only
  re-read. It is not read at startup, because an install boots before its first roster is
  written; a named file that is **missing, unreadable or holding an entry that cannot be a slug
  refuses the whole answer**, at the sweep that asked for it, which the runner logs at error and
  reports as a roster of zero. A subset swept in silence is the one outcome a roster must never
  have — which is also what whoever writes the file owes it: **replaced atomically**, written
  beside it and renamed over it, never truncated and rewritten in place, because the read takes
  no lock and a sweep landing inside that window would enter a shortened roster, or a cut slug
  no tenant owns, in silence. The cost is unchanged: a tenant has to appear in a second place
  under `SingleDb`. On a cell that declares a roster, a slug in Caddy that is not on it is a 404;
  on one that declares none, it serves requests and gets no jobs — which is why an **empty
  roster under a tenant-scoped mode is logged at warning**, once per job, **and reported as a
  metric**.
- **An install that names the file empties `Tenancy:Tenants`.** The two are unioned so that an
  install nobody has re-composed keeps sweeping exactly what it sweeps today: the key is
  honoured, never retired. Left populated beside the file, though, it pins whoever it names —
  the file is written whole, so dropping a slug from it is how a tenant stops being swept, and
  a slug the key still declares keeps its jobs until the process restarts.
- **Background work holds no idle connection to a tenant database.** Under a per-tenant
  connection each tenant database is its own Npgsql pool, which a job revisiting every few
  seconds keeps warm for good, so a cell's connections would grow with its tenants times its
  replicas until the cluster's `max_connections` ran out. The runner enters a tenant with
  `ResolvedTenancyProvider.EnterInBackground`: the scope's connections use the tenant's string
  under a distinct application name (`TenantDatabases.BackgroundConnectionFor`), a pool apart from
  the requests', and `ReleaseConnections` empties it once the pass's scope is released, even
  where the release faulted. The catch-up's first-touch lock (A job provisions nothing, below) is taken on
  the scope's own string, so it rides that pool too and still fences a request's touch: one key on
  one database. So once a sweep ends a replica's runner holds no connection to a tenant database,
  and while it runs what `SweepParallelism` passes per job open — one each for the context, two
  while a catch-up holds its lock over the chain — plus one lock session on the maintenance
  database shared by all its passes. The price is a connection opened per pass.
- **The runner's silence is a metric, not a log line** (`BackgroundJobMetrics`, meter
  `NSail.Background`). `LogScrubber` drops every string attribute at the export seam, so the
  warning above reaches the backend with `{Job}` cut out and no alert could name what broke.
  Three instruments, one per way a job goes quiet, each tagged `nsail.job` (the type's name, its
  full name where another registered job shares the simple one — not `job`, which the Prometheus
  side of an OTLP gateway spends on the service):
  - `nsail.background.job.passes`, a counter also tagged `nsail.outcome` (`ok`/`failed`, the
    Mediator span's vocabulary, and `skipped` for a pass a sibling replica held) — **it fails**;
  - `nsail.background.job.roster`, the passes the last tick swept: the tenants ENTERED for a
    per-tenant job (the roster less whoever is suspended), **one** for install-wide work and for
    an install that resolves no tenant, **zero** for the job that runs for nobody — so the two
    never look alike; nothing is reported before the first tick. Written twice per tick, the
    roster as the sweep starts and the correction when it ends, because shutdown ends the loop at
    the pass in flight or before the next tenant, and a gauge that goes silent on a deploy is the
    one reading an alert cannot interpret;
  - `nsail.background.job.overdue`, time since a sweep last ended **current** — no entered pass
    failed and at least one completed, or every rostered tenant suspended — **divided by the
    job's declared `Interval`**: dimensionless, so one alert rule at `> 3` covers an hourly job
    and a six-hourly one. Per sweep and not per pass, because one tenant's success among many
    failures is not the job working; a suspended install is the job doing what it was told; a
    yielded pass resets nothing. It counts from boot until the first current sweep, so a job
    running for nobody, or whose roster cannot be read, is late too.

  With `Background:JobsOff` no job reports any of the three: a job off on purpose is neither late
  nor running for nobody.

  The install is **not** a metric attribute: it is already a resource attribute (`service.name`,
  `nsail.tenant`, `deployment.environment` — baseservices.md), and re-emitting it would be
  writing what is derived. Nothing per-item, per-user or per-exception is ever tagged: every
  distinct label value is a series on the backend.
- **Under `None` nothing is registered and the tick is the single pass it always was** — the
  invariant the contract must not break, held by the runner's suite.
- **A job provisions nothing, and brings a tenant already touched up to the chain before its
  pass.** After `Enter` and the suspension check the runner asks `TenantMigrator.CatchUpCurrent`
  and `TenantBootstrap.CatchUpCurrent`: a database with a migration history (`MultiDb`) or a slug
  with applied seed steps (`SingleDb`) gets what the deploy added, under the first touch's lock
  and memo, on the host's stopping token — so a quiet tenant never runs release N's jobs on
  N-1's schema, and its queued rows are not dead-lettered before anyone visits. A tenant no
  request has touched gets nothing: under `MultiDb` its pass fails, loudly, rather than having a
  database provisioned by a clock; under `SingleDb` its first touch reads the birth request, so a
  clock that ran it would plant before the birth landed. A catch-up that throws fails that
  tenant's pass, and the sweep goes on.

`BnaRateJob`, `HolidayFeedJob`, `HorizonJob`, `ScheduledMessageJob` and
`WhatsAppTemplateSyncJob` all declare `Tenant`. The question is asked rather than left to the job
because the defect is silent: a per-tenant job with no tenant never fails, its reads just return
nothing behind the filter (`HorizonJob` did exactly that). A `SingleDb` cell that names no roster
is the same silence one level out: **an install declares its tenants where its other deploy facts
live** (nsail-ops, `setup/hosting/cell-template`), and the alert rules written against the three
instruments are in that repo's `providers/grafana.md`.
