# Sample

The Stack's own example app: one API and two clients over it, a **Blazor** one and a
**React** one, built from the Stack alone — no kit is referenced, so it travels with the
Stack wherever the Stack goes. The Sdk's `[Http]` messages are the only declaration of the
API: Blazor sends them as C# types, React as the TypeScript the generator writes from them
on every build of the host. Both clients read one string catalog.

The domain is deliberately plain — one `Contact` ABM — chosen to touch every wire kind a form
draws (text, email, phone, enum, date, integer with a range, boolean, multiline) and every
refusal path (client validation, server validation, not found, concurrency conflict).

The handler copies nothing by hand: `Contact` declares its messages (`[MapFrom]` for
`CreateContact` and `UpdateContact`, `[MapTo]` for `ContactRow` and `ContactModel`) and the
generated `EntityMapper` writes and reads them (data.md, *Mapping*; the `new-mapping` skill). What
stays in `ContactHandler` is the rule work: the create's already-exists guard and trimming the
name. The list's search is `query.Search(...)` over the search key `DbContextSetup` declares —
name and email as words, phone as a number (data.md, Indexes rule 3). `UpdateContact` carries
`Version` and the mapper holds the save to it, so a stale edit is a conflict with no
`ExpectVersion` call. The token is the contact row's own: an edit that changes only addresses
leaves `Version` and `UpdatedAt` where they were, and is never a conflict.

A contact owns its addresses: `Contact.Addresses` is a `[Composition]` of `ContactAddress`, and
`UpdateContact.Addresses` is the whole set, never a diff. An address with a known `Id` is merged
in place, one with `Guid.Empty` or an unknown `Id` is created, and an address the message no
longer carries is deleted — so a client that does not edit the list still sends it back as it
read it (the React edit screen shows the list read-only and returns it untouched). Blazor edits
it inline (`AddressesEditor`, an `NsListEditor`) and saves it with the contact. An address's
`[Required]` street is refused by both ends off `ContactAddressModel`'s own annotation:
`UpdateContact.Addresses` carries `[Validated]`, so the wire walks the rows element by element
and names the offender by its index (`Addresses[0].Street`), and the editor writes no copy of
the rule — the row the index names stays open under it.

It lives under `src/Stack` but is written the way a kit or an app is: it is the code a
stranger copies first, so it keeps the consumer-side rules: no vendor types, no doc comments, every
endpoint behind the gate. `SampleRoleTests` covers its role; no test composes its security, so a review does.

**Not for production.** No Iam is composed: there is no sign-in, so anyone who can reach the port
can read, change and delete the contacts, which are `[Personal]` data. Run it on localhost only;
never put it on a network the internet can see. The gate is on all the same — the messages are
open through one anonymous built-in policy (`Policies.cs`) that names each of them, never
`Sample.*`, registered on both sides: the server enforces it, the client draws by it. A new
message is refused until that list names it. Pages keep their `[Authorize<TMessage>]`; what
changes is the default page policy, which asks for anyone instead of a signed-in user
(`Screens.cs`). A collection on a message declares its maximum count (`UpdateContact.Addresses`).
No tenancy either: the install is one database.

## Layout

| Project | Role |
|---|---|
| `NSail.Sample.Sdk` | Writes `NSail.Sample.React/src/sdk.ts` on every build. Messages: `ListContacts`, `GetContact`, `CreateContact`, `UpdateContact`, `DeleteContact`; `GetStrings` (the host's merged string catalog for one language, for the client that runs no .NET) |
| `NSail.Sample.Data` | `Contact` (`IVersioned`) and its `ContactAddress` composition, their mappings (`Mappings.cs`, the `[Generated(Mappers.Entities)]` holder), `SampleDbContext`, migrations |
| `NSail.Sample.Wasm` | The Blazor client: layout, menu, home, the three contact screens and the address editor, a browser probe at `/probes/offer-menu` (a lookup's offer whose menu gets its rows late, and a menu opened by key on its own search whose rows are submenus holding a lookup alone), the anonymous authentication state, and the app's `strings*.json` — the one catalog both clients read |
| `NSail.Sample.Web` | The host: handlers, generated endpoints, enforcement, the Blazor app at `/` and the React build at `/react` (`MapReactClient`: its files, then `index.html` for every other address under it) |
| `NSail.Sample.React` | The React client (Vite): `src/sdk.ts` is generated, `src/routes.ts` is the route table, `src/contacts/` the two screens |

How the TypeScript side is built — the generator, the `@nsail/*` packages, the npm
workspace — is [react.md](../../../../plugins/nsail-stack/doctrine/react.md).

## Running it

```
npm install                                    # once, at the repository root
dotnet build src/Stack/Sample/NSail.Sample.Web
dotnet run --project src/Stack/Sample/NSail.Sample.Web --launch-profile http
```

The host connects as a role without superuser rights. On start,
`SampleRole.MigrateAndGrant` runs the migration chain through `Sample:AdminConnectionString`,
creates the role if it is missing, strips it of superuser, `BYPASSRLS` and role or database
creation whether it was just created or not, then grants it reads and writes on the tables,
nothing more. Both strings leave the password out: it arrives in `PGPASSWORD`, and
`sample_app` takes that same value. `dotnet ef` reads `Sample:AdminConnectionString` too, from
the command line or the environment.

Blazor answers at the host's root, React under `/react`. The build writes `sdk.ts`,
typechecks the client and builds it into `react/` beside the host project (gitignored). Without
the root `node_modules` the host still builds, Blazor runs, and `/react` answers a line saying
the client is missing.

For hot reload of the React client, run the host as above and
`npm run dev --workspace=@nsail/sample-react`: Vite serves it on its own port under `/react/`
and proxies `/api` to the host's http port.

## Ports

The sample owns the **41xx** block of NSail's port nomenclature.

| Entry | Port |
|---|---|
| `--launch-profile http` | 4001 |
| `--launch-profile https` (VS F5) | 4000 (https), 4001 (http) |
| Vite dev server | 4002 |

The connection strings are `Sample:ConnectionString` and `Sample:AdminConnectionString` in
`appsettings.json`; Npgsql reads the password from `PGPASSWORD`. The first run creates the
database.
