# BaseServices

Host bootstrap. One call on the builder and one on the app give an ASP.NET Core host the Stack's
messaging runtime, error handling, telemetry, tenant and credential walls, throttling, push and
Swagger; a Blazor host adds the render pipeline and request localization; a WebAssembly client
adds its HTTP clients. Apps and kits compose on top of these calls, never around them.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.BaseServices.WebApi` | `AddBaseWebApi` / `UseBaseWebApi`: the API host | Web host |
| `NSail.BaseServices.WebApp` | `AddBaseWebApp` / `UseBaseWebApp` / `MapRazorApp<TApp>`: the Blazor host | Web host that renders Blazor |
| `NSail.BaseServices.Wasm` | `AddHttpClients` for the WebAssembly builder, which also reports the browser's errors to the server's telemetry | Wasm client |

`NSail.BaseServices` must not reference a kit or an app.

## Use it

Web host (`Microsoft.NET.Sdk.Web`):

```xml
<PackageReference Include="NSail.BaseServices.WebApi" Version="$(NSailStackVersion)" />
<PackageReference Include="NSail.BaseServices.WebApp" Version="$(NSailStackVersion)" />
```

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddBaseWebApi();
builder.AddTenantKeys();                       // the KeyProtector Storage seals with
builder.AddBaseWebApp();                       // only if the host renders Blazor

builder.Services.AddSampleWebApi(builder.Configuration);   // your kits and app

var app = builder.Build();

await app.ApplyMigrations<SampleDbContext>();

app.UseBaseWebApi();
app.UseBaseWebApp();
app.MapRazorApp<App>();                        // without it the host serves no page

app.Run();
```

Wasm client:

```csharp
var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.AddHttpClients();
builder.Services.AddComponentServices();
builder.Services.AddMessaging();

await builder.Build().RunAsync();
```

A host that offers `backup` and `restore` calls `InstallConsole.Requested(args)` right after
`Build()` and before `ApplyMigrations`; see [Backup](../Backup/README.md).

## What each call does

`AddBaseWebApi` registers telemetry (`AddTelemetry`), the messaging runtime, the error handler,
the middleware below, the `MembershipStampMemo`, the permissive `RequestBudgetProvider`,
`SecurityOptions` (from `Security`), the tenant feature provider and a hosted service that publishes the declared
features, the push server end with the tenant as its audience, authorization, metadata, Swagger
with schema ids derived from `MetadataProvider`, and a DataProtection key ring persisted under
`<content root>/data/keyring` (so a backup carries it) under the host's `ApplicationName` as its DataProtection application name (the first link of the purpose chain: renaming the application leaves what was sealed under the old name unreadable), its keys encrypted at rest with the certificate `Security:KeyRingCertificate` names. A file that cannot be read as a certificate, or holds no private key, fails the call; a missing one is refused by `UseBaseWebApi` (below). It sets `RouteHandlerOptions.ThrowOnBadRequest` in every environment so a binding failure takes
the same exception path everywhere.

`AddTenantKeys` registers the `KeyProtector` that seals with the current tenant's key, one
`{slug}.key` file per tenant under `Security:KeysDirectory`. A tenant with no file makes a seal
or an open throw `MissingEncryptionKeyException`. Outside Development a host without the
directory refuses to compose; Development without it seals under a fixed key.

`UseBaseWebApi` builds the pipeline in this order:

1. Outside Development, the host refuses to start when `Security:TrustedProxies` is empty,
   when it resolves tenants and `Tenancy:ProxySecret` is empty, or when
   `Security:KeyRingCertificate` is empty; the error names the key. In any environment it
   refuses when `Security:KeyRingCertificate` names a file that is not there. `AddBaseWebApi`
   does not refuse that case, because the `restore` verb runs between the two calls and brings
   the file back; until it is there, the host writes no key.
   Forwarded headers, only when `ASPNETCORE_FORWARDEDHEADERS_ENABLED` is true (`X-Forwarded-For`
   and `X-Forwarded-Proto`), are believed only from the peers in `Security:TrustedProxies`
   (addresses or CIDR networks), whether the framework's own middleware (which the variable
   turns on) or the Stack's reads them; empty believes nobody. With the flag off outside
   Development, startup logs a warning that behind a proxy all callers share one address.
2. `BuildVersionMiddleware` (`X-NSail-Version`, signed-in callers only) and `ResponseHeadersMiddleware` (`nosniff`, `Referrer-Policy`, `Permissions-Policy`, every response).
3. Error handler, then HTTPS redirection.
4. Only where the host resolves a tenant: `ProxySecretMiddleware` (403 when `X-Proxy-Secret` does not carry `Tenancy:ProxySecret`), on every request; then, except for `/_framework` and `/_content`, `TenancyMiddleware` and `TenantStateMiddleware`.
5. Authentication (not for those two paths), then `CrossSiteGateMiddleware` (403 for a POST, PUT, PATCH or DELETE a cookie scheme authenticated when `Sec-Fetch-Site` is `same-site` or `cross-site` or arrives twice, or, without it, when `Origin` is not the request's own; no header, anonymous or bearer passes), then authorization.
6. `TenantClaimMiddleware`, only where the host resolves a tenant.
7. `TicketEpochMiddleware`, every host: refuses a ticket stamped with a generation other than
   `Security:TicketEpoch` (0 refuses nothing).
8. `ThrottleMiddleware`: a per-caller (IPv4 address, or IPv6 /64), per-message fixed window of one minute, read from the
   message's `[Throttled(perMinute)]` attribute; messages without it pass. `Identity = nameof(Msg.Prop)` adds a second window per message, resolved
   tenant and submitted identity (`IdentityPerMinute`, default `PerMinute`), across all addresses. The property must be a public `string` of the body without `[JsonPropertyName]`; NSG016 refuses any other.
9. `RequestBudgetMiddleware`: a per-tenant fixed window of one minute over every authenticated message send,
   against `RequestBudgetProvider.PerMinute` (the base answers null, no budget; a product
   registers its own, before or after `AddBaseWebApi`). Past it: 429 and `Retry-After`.
10. `CredentialMiddleware`: asks `CredentialProvider` whether the ticket still names a live party, and whether the party's memberships and roles (`Session.MembershipStamp`) are still those of sign-in; either failing signs the caller out and challenges (the default provider holds every ticket and answers no stamp). The current stamp is read once per party per `Tenancy:StateCacheSeconds` through `MembershipStampMemo`, so a change reaches a ticket within that window.
11. `EndpointGateMiddleware`: the security gate, ahead of model binding; a no-op unless a kit called
    `AddSecurityEnforcement`.
12. Swagger UI in Development, HSTS (with `includeSubDomains`) otherwise.
13. `MapEndpoints()` and `MapPush()`.

The tenant-state wall also stands on every send (`TenantStateInterceptor`, registered by
`AddBaseWebApi`) and on every held push feed (`PushAudience.Watch`, polled once a second), because an
open circuit and a push line are not requests: a suspension reaches them within
`Tenancy:StateCacheSeconds` plus that second, as the 503 or a closed feed. A system session is exempt.

`AddBaseWebApp` registers Razor components with server and WebAssembly render modes, the
`TenancyCircuit` that carries the tenant onto the circuit and onto every event's send, `AddMessagePolicies` (so a page's
`[Authorize<TMessage>]` resolves), the per-request `IDeviceProvider` and the
`IProblemDocumentProvider` that draws the error page for a document navigation.
`UseBaseWebApp` adds request localization, antiforgery (its cookie marked `Secure` whatever the scheme, outside Development), `Cache-Control: no-cache` on every anonymous HTML
document (`private, no-store` on an authenticated one; a response already saying `no-store` is left alone) and
`MapStaticAssets`. `UseHouseCulture` (after it) puts `HouseCulture.For` ([Localization](../Localization/README.md))
on each request's culture and UI culture, one frozen instance per name. `MapRazorApp<TApp>` maps the components with the WebAssembly render mode, and the server one (`/_blazor`) only where an assembly of the host, of the app or of a route contributor, or one they reference, names `RenderMode.InteractiveServer` or `InteractiveAuto` (one that cannot be loaded counts as naming it),
adds the assemblies of every `IRouteContributor` and installs the 404 fallback that lets the
router render its NotFound (it leaves `/api` and file-looking paths alone).

## Configuration

| Section | Keys | Read by |
|---|---|---|
| `Language` | `Base` (default `en`), `Default` (default `en`), `Offered` (default empty, meaning `Default` alone) | `UseBaseWebApp` request localization, the suspended page |
| `Security` | `TicketEpoch` (int, default 0); `TrustedProxies` (addresses or CIDR networks, default none, required outside Development); `KeysDirectory` (the per-tenant key files); `KeyRingCertificate` (password-less .pfx the key ring is encrypted with, absolute or relative to the content root; required outside Development) | `TicketEpochMiddleware`; forwarded headers; `AddTenantKeys`; `AddBaseWebApi`'s DataProtection |
| `Tenancy` | `Mode`, `StateCacheSeconds`, `SupportContact`, `ProxySecret` (required outside Development where a tenant is resolved), ... | the tenant steps and the credential wall's stamp read; options are `TenancyOptions` in `NSail.Data` |
| `Telemetry` | see [Telemetry](../Telemetry/README.md) | `AddBaseWebApi` |
| `HttpClients` | `<Area>:BaseUrl`, `<Area>:TimeoutSeconds` | `AddHttpClients` (Wasm), from `NSail.Messaging.Http` |

```json
{
  "Language": { "Base": "en", "Default": "es", "Offered": ["es", "en"] },
  "Security": { "TicketEpoch": 0, "TrustedProxies": ["10.0.0.0/8"], "KeyRingCertificate": "/srv/optical/vault/keyring.pfx" },
  "HttpClients": { "Tasks": { "BaseUrl": "{scheme}://{host}:{port}", "TimeoutSeconds": 30 } }
}
```

- **Language.** The supported set is every language some `IStringSource` carries; `Base` names the
  language of the base `strings.json`, `Default` is the install's preference, `Offered` is what a
  browser's `Accept-Language` may choose among. The language is the `.AspNetCore.Culture` cookie,
  else `Accept-Language` among `Offered`, else `Default`. Details: [Localization](../Localization/README.md).
- **HttpClients.** Each key is the Area the clients generator derived for an Sdk. `BaseUrl` is a
  template: `{scheme}`, `{host}` and `{port}` are filled at registration by the `IUrlResolver`;
  in a Wasm client `WasmUrlResolver` fills them from the address that served the client, so the
  client follows whatever port served it. A `BaseUrl` with no token is used as is.
- **Wasm transport.** `NSail.BaseServices.Wasm` references no push transport; a client that
  listens references `NSail.Messaging.Sse` or `NSail.Messaging.SignalR` and calls that project's
  `AddPush`. What the project references rides in every client's download, so
  `WasmDownloadClosureTests` pins its reference closure.

## How it fits

- Messaging: the runtime, error handler, throttle, gate and push come from
  [Messaging](../Messaging/README.md); a message declares `[Throttled]` there.
- Data: tenancy modes, tenant state and the migration step are [Data](../Data/README.md).
- Security: the gate, `SessionProvider` and credentials are [Security](../Security/README.md).
- Telemetry, Backup, Configuration: referenced directly: [Telemetry](../Telemetry/README.md),
  [Backup](../Backup/README.md) (key ring), [Configuration](../Configuration/README.md) (`Load<T>`).
- UI and strings: `NsApp`, the router and the catalogs are [Components](../Components/README.md)
  and [Localization](../Localization/README.md).

## Going deeper

- Guide: [Getting started, the host](../../../docs/getting-started.md#5-the-host)
- Doctrine: [baseservices.md](../../../plugins/nsail-stack/doctrine/baseservices.md),
  [data-tenancy.md](../../../plugins/nsail-stack/doctrine/data-tenancy.md)
- Sample: [NSail.Sample.Web](../Sample/NSail.Sample.Web/Program.cs) (host),
  [NSail.Sample.Wasm](../Sample/NSail.Sample.Wasm/Program.cs) (client)
- Tests: [test/Stack/BaseServices](../../../test/Stack/BaseServices)
