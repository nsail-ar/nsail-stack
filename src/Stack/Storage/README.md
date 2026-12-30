# Storage

The object store: put, get, list and delete a named object, and say where one can be read,
behind a provider per protocol. An install keeps several stores, each by name, with a `default`
every name without a target of its own falls back to. It keeps no entity and no table; the
targets a business configures are a settings row, and the install's are configuration.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.Storage.Sdk` | The settings screen's messages and models (`ListStorageStores`, `GetStorageSettings`, `SaveStorageSettings`, `LookupStorageProviders`, `TestStorageTarget`) and `StorageNames.Default` | `NSail.Storage.Shared`, `NSail.Storage.WebApi` |
| `NSail.Storage.WebApi` | `StorageManager`, `AddStore`, the `IStorageProvider` seam, `StorageOptions`, the settings handlers | The host, and any server code that writes objects |
| `NSail.Storage.Shared` | The settings screen, its strings and its guide chapter | The client composition roots that show the screen |
| `NSail.Storage.FileSystem` | A directory on the host's own disk (provider `file`) | The host that may write to its disk |
| `NSail.Storage.S3` | Any store speaking the S3 REST API, path-style, SigV4 (provider `s3`) | The host that writes to a bucket |
| `NSail.Storage.Git` | A git repository: an object is a file committed and pushed (provider `git`); runs the host's `git` executable | The host that writes to a repository |

## Use it

```xml
<PackageReference Include="NSail.Storage.WebApi" Version="$(NSailStackVersion)" />
<PackageReference Include="NSail.Storage.FileSystem" Version="$(NSailStackVersion)" />
<PackageReference Include="NSail.Storage.S3" Version="$(NSailStackVersion)" />
<PackageReference Include="NSail.Storage.Git" Version="$(NSailStackVersion)" />
```

On the server, the install's default store, then the providers it may write through, by name:

```csharp
var install = builder.Configuration.Load<StorageOptions>();   // section Storage, validated

services.AddStorageWebApi(install.OnDisk("/data/storage"), guard);   // OnDisk: optional floor; guard: what settings may name
services.AddFileSystemStorage();
services.AddS3Storage();
services.AddGitStorage();
```

A kit that writes to a store of its own names it with a constant and declares it; the host may
declare the same name again with the install's target for it:

```csharp
public static class AccountingStores { public const string Reports = "reports"; }

services.AddStore(AccountingStores.Reports);                                   // the kit
services.AddStore(AccountingStores.Reports,
    builder.Configuration.Load<StorageOptions>("Storage:reports"));            // the host, optional
```

The settings screen reads the store under the words its kit supplies as `Storage.Stores.{name}`
in the kit's client strings (`"Storage.Stores.reports": "Reportes"` in `strings.es.json`), and
under the declared name when it supplies none.

On each client composition root that shows the settings screen:

```csharp
services.AddStorageComponents();
```

Code that writes objects takes `StorageManager` — unkeyed for the default store, keyed by name
for its own:

```csharp
public ReportsHandler([FromKeyedServices(AccountingStores.Reports)] StorageManager storage)

await storage.Put($"exports/{tenant:N}/{name}", stream, "text/csv", cancellationToken);
using var content = await storage.Get(key, cancellationToken);   // null: no such object
var objects = await storage.List($"exports/{tenant:N}/", cancellationToken);
await foreach (var item in storage.Enumerate($"exports/{tenant:N}/", cancellationToken)) { }   // one page at a time on S3
var link = await storage.Link(key, cancellationToken);           // null: the provider has none
await storage.Delete(key, cancellationToken);
```

## Configuration

`StorageOptions` is one store's install target, used wherever the settings row names no
provider for it. The host loads the default's with `Load<StorageOptions>()`
([Configuration](../Configuration/README.md)), which reads the `Storage` section and runs its
validation at startup, and passes it to `AddStorageWebApi`; a named store's is the
`Storage:{name}` section, loaded the same way and passed to `AddStore`.

A store resolves its target most specific first: its own settings row, its own install target,
then the default store's row and the default's install target. An install with no target
anywhere stores nowhere.

| Member | Meaning |
|---|---|
| `Provider` | `file`, `s3` or `git`. Empty: the install stores nowhere until a row names a target. |
| `Container` | The directory (`file`), the bucket (`s3`) or the repository under `Endpoint` (`git`). Required once `Provider` is named; refused at startup otherwise. |
| `Endpoint` | The store's address (`s3`); the address the repository lives under (`git`), so the remote is `Endpoint/Container`; it must be the address that answers, since a redirect is refused. |
| `Region` | The signing region (`s3`); defaults to `auto`. |
| `AccessKey`, `SecretKey` | The key pair (`s3`); the user and the token, sent as an HTTP basic header to the repository's origin only (`git`). |
| `Branch` | The branch objects are committed to (`git`); defaults to `main`. |
| `LinkTemplate` | Where an object is read (`git`), `{key}` standing for its path, e.g. a private repository's raw address. No template, no link. |

`StorageGuardOptions` is what the settings screen may point a store at; the install passes it as
`AddStorageWebApi(install, guard)`, and save and test both refuse a target outside it with a coded
issue, and an `s3` row's endpoint is judged again when each connection opens (`AddressGuard`,
`NSail.Security`), refused with the same `StorageEndpointNotAllowed`. Install targets
(`StorageOptions`) are trusted and not checked by it.

| Member | Meaning |
|---|---|
| `FileRoots` | Directories a `file` container must be or sit under. Empty: settings cannot name a `file` container. |
| `AllowedSchemes` | Endpoint schemes; default `https` only. |
| `AllowedHosts` | When set, the endpoint's host is one of these or a subdomain. |
| `AllowPrivateAddresses` | Default false: a host `PrivateHost.Is` (`NSail.Security`) answers for is refused — a non-public address (loopback, private, link-local, CGNAT, NAT64, 6to4, documentation and benchmark space) and `.local`/`.internal` names, literal or resolved — on save, on test and, for `s3`, at connect. |

Saving a changed `Provider`, `Endpoint` or `Container` with no new secret clears the stored one.
`TestStorageTarget` answers a failed probe — a provider's refusal with the remote's text
included — with a fixed message and logs the detail; a refusal anchored on a field and the
probe's own verdicts keep their own. A store's 5xx is an `ExternalProblem` (503, 504 for a gateway
timeout) and carries no remote text.

| Call | Meaning |
|---|---|
| `AddStorageWebApi(install, guard)` | The default store's `StorageManager` (unkeyed, and keyed `StorageNames.Default`), the endpoints, in-process clients and permissions, and `AddSettings()`. Registers no provider and no `KeyProtector`: the host registers the key that seals the stored secrets. |
| `AddStore(name, install)` | Declares a store: a keyed `StorageManager` under `name`, and a row on the settings screen, worded by `Storage.Stores.{name}`. `install` is optional; declared again with one, the last target wins. |
| `AddFileSystemStorage()` | The `file` provider. |
| `AddS3Storage()` | The `s3` provider and its `HttpClient`, with no wall-clock timeout; the caller's `CancellationToken` is the deadline. |
| `AddGitStorage()` | The `git` provider. |
| `StorageOptions.OnDisk(directory)` | The `file` provider at `directory` when the install named no provider; a named one is kept. |
| `AddStorageComponents()` | The settings screen (Settings, Integrations), its strings and its guide chapter, which the list and a store's form each open at their own section where the app registered a guide page. |
| `StorageManager.IsConfigured()` | Whether a put would be refused for want of a target, before anything is read to put. |
| `StorageManager.Link(key)` | The address the object can be read at — the S3 provider's path-style URL, the git provider's template, none for a directory — computed, whether or not the object is there. |

Every key passes `StorageManager.Guard`, which refuses one that would climb out of its container.
A key is `<kind>/<tenant:N>/<leaf>`; where the tenant is the row wall, the manager refuses a key
carrying another's segment (`ObjectKeyOutsideTenant`) and `List` and `Enumerate` answer only the scope's own; a
scope in no tenant reads nothing (null, empty) and a write there is refused (`NoTenantForStorage`),
as the data stamp does. `Key(kind, leaf)` builds the shape. Under None and MultiDb nothing
is checked.

## How it fits

- [Settings](../Settings/README.md): the business's targets are one `[SystemSettings]` row, a
  slot per store name.
- [Security](../Security/README.md): `KeyProtector` seals the secret key; the settings messages
  carry their permissions.
- [Components](../Components/README.md): the settings screen.

## Going deeper

- Doctrine: [storage.md](../../../plugins/nsail-stack/doctrine/storage.md)
- Tests: [test/Stack/Storage](../../../test/Stack/Storage)
