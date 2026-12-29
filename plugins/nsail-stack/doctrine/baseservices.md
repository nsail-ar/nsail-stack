# BaseServices

How NSail bootstraps application hosts. `BaseServices` projects provide shared setup for
API servers, Blazor hosts, and WASM clients; apps and kits call them before their own setup
methods. BaseServices must not reference Kits or Apps.

| Project | Host type |
|---|---|
| `NSail.BaseServices.WebApi` | ASP.NET Core API (minimal APIs, Swagger, error handling) |
| `NSail.BaseServices.WebApp` | Blazor interactive server/WebApp host |
| `NSail.BaseServices.Wasm` | Blazor WebAssembly client |

---

## Composition order

In app hosts:

1. `AddBaseWebApi` / `AddBaseWebApp` / Wasm equivalents
2. `AddTenantKeys`, in a host that composes Storage (the `KeyProtector` it seals with)
3. `AddHttpClients` (clients only)
4. Kit setup (`AddIamWebApi`, etc.)
5. App setup (`AddOpticalWebApi`, etc.)
6. After `Build()`, the pipeline: `UseBaseWebApi`/`UseBaseWebApp`, then `UseHouseCulture()` in a host
   that prints in the house culture (`HouseCulture`), and a Blazor host
   closes with `app.MapRazorApp<App>()` — skip it and the host serves no page.

---

## WebApi bootstrap

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.AddBaseWebApi();
builder.Services.AddOpticalWebApi(builder.Configuration);   // app + kits

var app = builder.Build();
app.UseBaseWebApi();
app.Run();
```

`AddBaseWebApi(builder)` registers: telemetry (`AddTelemetry`, first — see below), messaging
runtime (`AddMessaging`), error handler middleware, authorization services, Swagger/OpenAPI,
and the push's server end — both transports, their two doors, and the tenant as its audience
(`TenantPushAudience`; messaging.md, Pushed to clients). It registers
`TenantStateInterceptor`, the tenant-state wall on every send of a caller's, because an open
circuit's sends never pass `TenantStateMiddleware` again; where no tenant is resolved there is no
state to read and it asks nothing (data-tenancy.md, The install's own record). It also
contributes a string catalog of its own, the words of the one page this project draws without
the app (the suspended page, below).

`UseBaseWebApi(app)` configures, in order:

- Outside Development, a refusal to start: `Security:TrustedProxies` empty, or, where a
  tenant is resolved, `Tenancy:ProxySecret` empty, or `Security:KeyRingCertificate` empty,
  throws naming the key. A host with nobody named behind a proxy would read every caller as
  the proxy and every request as `http`; one with no secret would believe the tenant header
  from whoever reached the port; one with no certificate would keep its key ring in clear, and
  a copy of the ring opens and forges everything the host seals. In any environment, a
  `Security:KeyRingCertificate` naming a file that is not there refuses here and not in
  `AddBaseWebApi`: `restore` runs between the two and is what brings the file back, and until
  it is there the host writes no key.
- Forwarded headers, when `ASPNETCORE_FORWARDEDHEADERS_ENABLED` is on: believed only from the
  proxies in `Security:TrustedProxies`. The variable also turns on the framework's own
  middleware, whose defaults believe every peer; `AddBaseWebApi` post-configures the
  `ForwardedHeadersOptions` both read, so the named list is the whole trust whichever runs, and
  an empty one believes nobody.
- `BuildVersionMiddleware` — the build this host is running (`BuildVersion.Current`) under
  `X-NSail-Version` on the response to a **signed-in caller**: an anonymous probe is not told
  the build, and neither is an answer cut short before authentication (the HTTPS redirect, an
  unknown tenant's 404, the suspension page). Stamped through `Response.OnStarting` rather
  than on the way in, because `ErrorMiddleware` clears the response it rewrites — so a
  signed-in caller's refusal still carries it. It is the whole server half of the handshake:
  no endpoint, no polling. Client half: [messaging.md](messaging.md).
- `ResponseHeadersMiddleware` — `X-Content-Type-Options: nosniff`, a `Referrer-Policy` and a
  `Permissions-Policy` on every response, through `OnStarting` for the same reason; a header
  already set is kept. `frame-ancestors` and cookie flags are not its business.
- Error handler
- HTTPS redirection
- `ProxySecretMiddleware` — **only where a tenant is resolved**, on every request, static files included.
  It refuses first **403** when `Tenancy:ProxySecret` is set and the request does not carry it in
  `X-Proxy-Secret`, ahead of any tenant being resolved or created; unset, outside Development,
  the host refuses to start (above).
- `TenancyMiddleware` — **only where a tenant is resolved** (`host.ResolvesTenants()`: either
  switch), so under `Tenancy:Mode=None` the pipeline has no tenancy step. Before authentication
  on purpose: the refusals below come ahead of any sign-in. Not run for `/_framework` and
  `/_content`: the framework's files and the libraries' static content hold nothing of a tenant, and
  a cold Wasm load asks for hundreds. Under a per-tenant connection a slug that names no
  database answers 404, and under `SingleDb` so does a slug off the roster a cell declares, and nothing about it is
  reachable by signing in. See [data-tenancy.md](data-tenancy.md#caddy-assigns-the-tenant-postgres-is-the-registry).
- `TenantStateMiddleware` — whether this install is serving this tenant at all, **only where a
  tenant is resolved**, immediately behind the step above: a customer the install has suspended is
  as unreachable as one that does not exist, so it is refused ahead of a cookie, a session, a
  throttle counter, and an endpoint (not `/_framework` or `/_content`). 503 and the suspended page to a browser, 503 and the
  `Suspended` problem to a program, worded by the row's reason and carrying its message. A tenant
  with no state row is active; a pause can also be a window, and the clock it opens and closes on
  is read here, on every request. See
  [data-tenancy.md](data-tenancy.md#the-installs-own-record-of-a-tenant-its-state-its-plan-what-the-plan-includes-and-what-it-is-born-with).
- Authentication (skipped for `/_framework` and `/_content`) + authorization middleware (schemes are registered by kits, e.g. Iam registers cookie auth in `AddIamWebApi`)
- `CrossSiteGateMiddleware`, between the two — refuses **403** a POST, PUT, PATCH or DELETE that a
  cookie scheme authenticated (read off the ticket's scheme, not a header) when `Sec-Fetch-Site`
  is `same-site` or `cross-site` or arrives twice (no browser writes it so), or, with no
  `Sec-Fetch-Site`, when `Origin` is not the request's own. Tenants are sibling subdomains of one site, so `SameSite=Lax` sends the cookie
  with a form from any of them, and a command with no body fires from a plain form. A request
  with neither header (a server, a webhook), an anonymous one (a cross-site `form_post` callback)
  and a bearer one pass: another site cannot borrow what the browser does not attach itself.
- `TenantClaimMiddleware` — the identity half of the tenant wall, **only where a tenant is
  resolved**, like the one above. After authentication, because the claim only exists once the ticket is read,
  and before every endpoint, so a credential minted for another tenant is refused ahead of the
  page, the handler and the circuit alike. The refusal signs the ticket out and challenges, so
  the sign-in behind this same wall stays reachable. See [data-tenancy.md](data-tenancy.md#the-credential-is-stamped-and-checked-on-every-request).
- `TicketEpochMiddleware` — the install's own cut across its sessions: a credential is honoured
  only while it carries the generation `Security:TicketEpoch` names, so raising that number signs
  out everyone holding an older ticket and nobody else on the box. Installed by **every** host
  and under every tenancy mode, unlike the wall above it — an install with one customer has
  sessions to void like any other. Zero, the default, mints no claim and refuses nothing. Ahead
  of `CredentialMiddleware`, which re-mints a ticket whose party moved and would stamp the very
  generation this step is here to refuse. See [permissions.md](permissions.md#session).
- `ThrottleMiddleware` — the ceiling on a public door, in FRONT of the gate: volume is not a
  permission question, and a flood is refused before any policy evaluation. It reads
  `[Throttled(perMinute)]` off the message the matched route names, so an endpoint whose
  message declares none passes untouched; a message that names an `Identity` is also counted per
  tenant and submitted identity; see messaging.md.
- `RequestBudgetMiddleware` — a tenant's whole volume, beside the throttle: the authenticated
  message sends of each tenant per minute, against the figure `RequestBudgetProvider` answers
  (none in the base; the Stack names no key), refused past it with 429 and `Retry-After`. The
  one ceiling that refuses; see
  [data-tenancy.md](data-tenancy.md#the-installs-own-record-of-a-tenant-its-state-its-plan-what-the-plan-includes-and-what-it-is-born-with).
- `CredentialMiddleware` — the wall between a signed ticket and the rows it names. A credential
  outlives them (a party merged away, a user disabled or deleted), and until it is asked the
  session keeps naming the dead id and writes it into every row it touches — a foreign key
  refusal, then a 500 on every page, with nothing telling the person to sign in again. Behind the
  throttle, because the question costs a query and a flood must be refused before it buys one;
  ahead of the gate and every endpoint, because the gate, the page and the circuit all read the
  session this step may have re-issued. It reads the matched endpoint first and skips a static
  asset — `MapStaticAssets` maps behind this middleware, and a cold WebAssembly load is dozens of
  files that can neither write a row nor draw a notice. Installed by every host; what it asks is
  `CredentialProvider`, whose permissive floor leaves a host that composed no identity exactly as
  it was. It also refuses a ticket whose memberships changed since sign-in, at one cached read per
  party per `Tenancy:StateCacheSeconds` (`MembershipStampMemo`). See [permissions.md](permissions.md#session).
- `EndpointGateMiddleware` — the security gate, ahead of model binding. After authentication so
  it reads the session the pipeline's own gate will read, and before `MapEndpoints` so a caller
  with no permission is refused before a missing body or query member can be. It no-ops unless
  a kit called `AddSecurityEnforcement`; see messaging.md.
- Swagger (development)
- HSTS (production), with `includeSubDomains`; `preload` stays off — it commits every subdomain
  of the domain for good
- `MapEndpoints()` — maps all generated `IEndpointEntry` implementations
- `MapPush()` — the `PushHub` at `PushFeed.Path` and the SSE door at `PushFeed.SsePath`, behind the same tenant wall and
  authentication as every endpoint, so a host that publishes always has the door its clients
  listen on

**The pipeline answers identically in Development and Production.** A framework default keyed
to `IsDevelopment()` is a latent production divergence — a class of shipped defect, not a
hypothetical. Any environment-conditional behavior in the host needs a justifying comment at
its registration site, and the Production smoke probes are the net. That is why the error
handler is registered outside the environment branch: `ErrorMiddleware` is the **only**
exception path, the same in both; a second registration (ASP.NET Core's `UseExceptionHandler`
with a re-execute path) would give production a route Development never exercises.

**A request that dies before render answers a person with a page.** The one exception path
asks `Accept` who is calling: a document navigation gets `NsPageError` under static SSR — the
message, the door home, a Reload anchor and the trace handle a report is filed by — and every
other caller gets the `Problem` JSON (types.md). What draws it is `IProblemDocumentProvider`,
declared in `NSail.Messaging.WebApi` and registered by `AddBaseWebApp`, so a host that composes
no Blazor app resolves none and answers JSON to everybody. `Response.HasStarted` still
rethrows: a render that died mid-stream cannot be rewritten into a page.

**The face renders on a scope of its own, and a face that cannot be drawn is not the request's
fault.** A `NavigationManager` is one per scope and refuses a second `Initialize`, so drawing the
page on the request's own scope works only until the thing that died was a *render* — then the
second one throws `'RemoteNavigationManager' already initialized`, leaves the handler, and the
exception the page exists to report is gone. So `ProblemDocumentProvider` swaps a fresh scope onto
the request for the length of the write, and `ErrorMiddleware` catches whatever the write still
fails at: its own log line, then the `Problem` JSON, which needs no renderer. Pinned by
`ProblemDocumentTests` (`NSail.BaseServices.WebApp.Tests`), whose repro initializes the request's
`NavigationManager` as `EndpointHtmlRenderer` does and then throws.

### Telemetry

**An app has observability by being an NSail app.** `AddBaseWebApi` calls `AddTelemetry`
(`NSail.Telemetry`) and no product wires anything: traces, metrics and logs leave a server
host on one OTLP exporter, over one resource, so a request's logs carry its trace's `traceId`.
Instrumented: ASP.NET Core, EF Core, HttpClient, NSail's own Mediator span, and **Blazor's
own** — .NET 11 ships it on the sources/meters `Microsoft.AspNetCore.Components`,
`.Components.Lifecycle` and `.Components.Server.Circuits`, so there is nothing to install,
only to subscribe.

**The background module's metrics are subscribed by reference, not literal.**
`NSail.Telemetry` references `NSail.Background` and subscribes both of that module's meters —
`BackgroundJobMetrics.MeterName` and `DeferredWorkMetrics.MeterName` — beside the Blazor
meters. A subscription to a meter nobody emits on fails silently in production with a green
build, so the name is derived from the declaring constant; a meter nobody *subscribes* fails
the same way, and counting a dead letter that never leaves the host is the silence a metric was
chosen over a log line to avoid. The reference points this way because the reverse would put
the OTLP exporter packages behind every kit that ships a job. The instruments and why they are
metrics rather than log lines: data-tenancy.md, *Background jobs*.

**A module the telemetry one cannot reference names its meter at the composition.**
`AddTelemetry` takes the extra meter names and `AddBaseWebApi` passes them: the data module's
(`TenantPolicies.MeterName`, the tenant wall's one gauge) and the durable queue's
(`QueueMetrics.MeterName`, the drain's one counter). A reference from telemetry to either would
put EF Core behind every host that exports a span, and a client host has no store. Still the
declaring constant, never a literal — and named whether or not the host composes the queue,
because a meter nobody emits on costs a subscription and nothing else, while naming it inside
`AddQueue` would need the exporter packages in `NSail.Messaging.Queue`.

**The Mediator span is an interceptor**, registered open-generic like `SecurityInterceptor`
and *before* it, so it is the outermost link of `SendPipeline`'s chain and a refusal falls
inside the span. Its name is `{Area}.{Feature}.{Object}` — the permissions rendering, not
`MetadataProvider.KeyFor`, which drops Feature. **It does not wrap the unit of work**:
interceptors are built from the scope `IAmbientSender.Run` opens, so the span is not the
transaction. The one exception is the outermost in-process send: its span claims the commit
watch when it opens (the first span of a unit gets it, so an event the handler publishes never
does) and stays open until the `COMMIT` settles, which tags a failed commit `failed`. A message
marked `[OutsideUnitOfWork]` begins no unit, so its span watches no commit and closes when its
handler returns. A problem of
status 500 or more is `failed`, not `refused`; a client abort is `cancelled` and sets no Error
status. `PublishPipeline` reads the same interceptors, so a publish is a span for free.

**The destination is configuration; the credential is not.**

```json
{
  "Telemetry": {
    "Endpoint": "COLLECTOR_BASE_URL",
    "InstanceId": "INSTANCE_ID",
    "Tenant": "INSTALL_SLUG",
    "SamplingRatio": 1,
    "SearchEndpoint": "STORE_BASE_URL"
  }
}
```

The live values are the operations ledger's (nsail-ops `providers/grafana.md`).

- **`Endpoint`** is a collector's **base**; each signal is posted to `{Endpoint}/v1/traces`,
  `/v1/metrics`, `/v1/logs`, composed by `TelemetryOptions.EndpointFor` — the exporter
  appends a signal path only for an endpoint it read from `OTEL_EXPORTER_OTLP_ENDPOINT`
  itself; one set in code is taken as the whole URL, and every signal would post to the
  gateway's root.
- **`InstanceId`** is for a human debugging the section. Nothing sends it.
- **`ServiceName`** overrides `service.name`; neither shipped host sets it (the product is
  derived from the host assembly). Setting it changes one of the backend's four filters
  (below).
- **`Tenant`** is `nsail.tenant`, the install. A host that names none answers with its
  machine name.
- **`SamplingRatio`** is the whole sampling story: 0 to 1, parent-based, free to differ per
  install and environment. **Never a branch on `IsDevelopment()`** (rule above).
- **The write credential is `Authorization`, the finished header**, scheme included
  (`Basic …`), used verbatim — nothing concatenated, no instance id read to build it. Both
  credentials are keys of the section like any other: nothing in the Stack reads an environment
  variable, and .NET's own order decides between appsettings and the environment
  (`Telemetry__Authorization`). An image build may write the write credential into the published
  appsettings so the image exports with no hand step — then it must be a key that can do
  nothing but ingest (the store's ingestion passcode, which cannot search). A repository's
  appsettings never holds either, and the read credential (`SearchAuthorization`) never ships in
  an image: it reads the store back.
- **Half a pair is a refusal, not a silence.** Exactly one of `Endpoint` and `Authorization`
  set means a cell that meant to export and cannot: outside Development `AddTelemetry` throws
  and the host does not start (a cell without telemetry is not up); in Development a hosted
  service logs a Warning naming the missing key. The exporter's own failures — a rejected key,
  an unreachable collector — are OpenTelemetry's internal events, which nothing reads by
  default; `ExporterWatch` carries them to `ILogger`, at most once a minute.
- **A queued command keeps its trace.** `QueueSender` stores the sender's W3C `traceparent`
  in the row's headers (`QueueMetrics.TraceParent`) and the drain's delivery span, an
  `ActivitySource` named by `QueueMetrics.SourceName` (the meter's name, subscribed by the same
  constant), is its child, so a dead letter is followed back to the request that queued it.
- **With no credential nothing is collected and nothing is exported.** No exporter is
  registered, so the `ActivitySource` has no listener and costs a `HasListeners` check. A
  dev machine and CI are silent by having no credential, never by a branch. The Mediator
  interceptor is registered either way — the pipeline's shape does not move with config.
- **`SearchEndpoint`**, **`SearchOrganization`**, **`SearchStream`**, **`SearchStreamType`**
  and **`SearchAuthorization`** are the read side, below. The endpoint is not `Endpoint`:
  ingest is a gateway and a search is an API, and an install is routinely allowed to post
  where it may not query. The other three are the store's own words for where the spans
  landed and which signal they are — defaulted (`default`, `default`, `traces`), and set only
  by an install that renamed one.

**Resource attributes are the backend's filters, so they are not free to invent**:
`service.name` (the product, derived from the host assembly — `NSail.Optical.Web` binds
Area `Optical`), `service.namespace` = `nsail`, `deployment.environment`, `nsail.tenant`
(the `Tenant` setting, else the machine name).

**The browser reports its own errors, through the same pipeline.** Nothing a person's browser
meets (a render exception under the error splash, an interop throw, a script `error`, an
`unhandledrejection`) reaches a server exporter on its own, so the user reads "Something went
wrong" and the crew reads nothing. The page sends `ReportBrowserErrors`
(`NSail.Telemetry.Sdk`, `[Http] api/telemetry/browser-errors`) and `NSail.Telemetry`'s handler
re-logs each error under category `Browser.{category}`, so it leaves through `LogScrubber` like any
line. The WebAssembly side is wired by `AddHttpClients` with no line of the product's: an
`ILoggerProvider` at Error and above, an `IErrorBoundaryLogger`, and one batching queue, in
`NSail.BaseServices.Wasm`; the circuit host's pages report through `ns.js`'s `error` and
`unhandledrejection` listeners to the same door. A failed WebAssembly boot is one of those
rejections: the splash's failure answer only observes it (intentional-ui.md), so it is reported
like any other and never handled away, except the one failure the document loaded afresh
answers: that boot failure (the failed download, which one function in `ns.js` recognises for the
fresh load and the reporter alike, and Blazor's failed start) is handled, not posted, while every
other error waiting is posted at once, and each after it until the page is gone. A failure after the
fresh load is posted. Four rules keep it a telemetry door and not a second log:

- **The browser sends the type and the frames, never the message or the template.** A message
  quotes what the person typed; the exception's type is carried through `IRemoteException` so the
  record reads as the browser's own. `nsail.browser.page` is the address cut to its route shape
  (`BrowserPage.Shape`), because the address bar holds what the person was looking at.
- **The door is public and says its ceilings.** A page fails before it has a session, so the
  message is admitted by an audience-less built-in policy registered by `AddTelemetry`, and is
  `[Throttled]` per address plus a per-session budget in the handler (`BrowserErrorBudget`).
  `EndpointGateTests` derives its open doors from the registered built-in policies and keeps no list.
- **It reports the code the page loaded, not code injected into it.** A `Window` or `Promise`
  error whose first frame, the one that threw, names no http(s) script URL came from an
  automation's `evaluate` or an extension, so `ns.js` does not send it, nor spend the page's
  allowance on it, and the handler does not log it. A frame below may name the page, because
  injected code that wraps a browser API is called by the page's own code. The rule is the frames', not the tool's; the WebAssembly sources (`Log`,
  `Boundary`) carry .NET frames and are exempt, and an error with no frames at all is still
  reported.
- **Its own failure is not reported again.** The sender's HTTP categories are not exported by the
  provider, and a batch that fails is kept once and then dropped; a client that cannot reach the
  server has nowhere to say so.

**No personal data reaches telemetry — ids, timings and codes only.** What counts as personal
is not judged here: the column that holds one declares it, and the model carries the
declaration to the schema (data.md § Provider). This is shape, not
discipline. NSail's own span never reads a message's members: it carries `nsail.outcome`
(`ok`/`refused`/`failed`/`cancelled`), `nsail.user` (who asked), and, to say how it ended,
`nsail.problem` on any problem — the Problem's **Code**, never its Title — plus `nsail.rule`,
the key that problem's own sentence lives at, or `nsail.failure` on a crash, the exception's
type. **`nsail.rule` exists because the code cannot tell two rules apart**: every rule of the
house refuses under the one Problem code `RuleViolation` and names itself on the issue, so the
tag carries the first issue's code narrowed by its source — `StringManager`'s own two keys for
a refusal, joined, so a reader looks the sentence up without knowing how it was split. Both
halves are written by the source (a rule's name, a field's, an entity's); the issue's
**message**, the one part free to quote the value that caused the refusal, stays out — and so
does the exception's, which opens every rendered stack. No `RecordException` and no status
description either. For code NSail did not write, `Scrubber` is a span
processor and an **allow-list**: only `nsail.*` and the closed list in `Scrubber.cs` survive,
so a tag a new package version adds fails closed. It cuts `url.full` to its origin and sets
`url.path` to the route template, since a literal path carries the values the route was filled
with. A database span keeps its statement, so a slow one can be named: the template EF Core sends
carries the user's values as parameters, which are dropped, and every quoted string literal left
in it is masked to `?` — the OpenTelemetry database conventions' rule for query text. Blazor's spans keep only the component type, method and circuit id. A processor
rather than vendor options on purpose: an instrumentation option can be removed or renamed by
the next package version (`SetDbStatementForText`, which suppressed SQL text, was removed from
the EF Core instrumentation), and then fails open silently.

**The rule binds all three signals, and logs are where it bites**: any `ILogger` in the tree
writes log lines, and the OTLP exporter sends every attribute, the exception's message and a
stack trace rendered from `ToString()` (which opens with that message). `ErrorMiddleware` logs
`"Exception mapped to problem {Code}: {Message}"`, and for a refusal that `{Message}` **is**
the Problem's Title. A user-caused refusal's warning also names the request's method and path
and each refused field with its issue, so it can be traced to its caller; those values stay in the
host's own log, since only the template travels. Level is read off what the exception is: a bug-class exception wearing a 404 or
403 (`KeyNotFoundException`, `UnauthorizedAccessException`) and a `BusinessException` answering
500 or above log at Error with the exception, because a failure the client sees as 500 that
leaves no stack cannot be diagnosed; a cancellation of the request's own token logs nothing. The
client keeps the same rule: a component's `Runner` logs a run that threw anything but a
`BusinessException` at Error with the exception, and its own cancellation not at all
([ui/surfaces.md](ui/surfaces.md)).
`LogScrubber`, the logs-side sibling of `Scrubber`, cuts at the export
seam:

- What travels is what the **source** declares — category, level, event id and the **message
  template** (the record's body, a literal at every call site: CA2254 is an error in this
  repository's `.editorconfig` and, through `NSail.Types`'s `buildTransitive` global config, in
  every product that takes the packages).
- An attribute's value travels only if its **type cannot carry prose**: `Guid`, a number, a
  `bool`, an enum, a date or a duration. Every string attribute is dropped, a code included — a
  Problem's Code and a patient's name are the same type, so the Code rides the span and the
  `traceId` joins the two.
- An exception travels as `exception.type` and its **frames**; the message does not. Its
  inner chain travels likewise, each cause's type and frames (`exception.inner.type`,
  `exception.inner.stacktrace`), because a wrapper hides its cause — Npgsql's "transient
  failure" `InvalidOperationException` says nothing of whether the connection timed out,
  dropped or met a restart. A `DbException`'s SqlState travels too (`db.response.status_code`):
  a code, and one the scrubber takes only in a SQLSTATE's five-character shape. The outer's
  two tags stay exactly what they were, so the watch's fingerprint of a filed error does not
  move when its cause starts travelling.
- The cut is at the exporter, behind every other logging provider, so the console and the
  file a developer reads keep the whole line.

**Corollary: a log line cannot carry an alert.** Whatever the backend has to *name* — which
job died, which entity a sweep skipped — rides a **metric attribute**, which nothing scrubs,
or does not travel. `BackgroundJobMetrics` applies this (data-tenancy.md, *Background jobs*): the
runner's three failure modes are logged for the console and counted for Grafana, and alerts
are written against the counts. Cardinality bound: a metric attribute is a series per
distinct value, so a job name, an outcome and a tenant slug are fine; a person, an item or an
exception message never are.

**`nsail.user` is a span attribute and never a metric's**, and that is the whole of the
no-person-id rule: a metric attribute is one series per distinct value, so a person's id
multiplies the backend's cardinality without bound, while a span is a row that already
exists and carries one more opaque id. What it buys is the only thing it is for — the
question "why did *my* last action fail" has no answer that is only the asker's unless the
store can be searched by who asked.

**The spans can be read back, and `IFailureLog` is the whole of it.** One method, one query
shape: one person's own failures, since a moment, at most N, newest first. What it answers
with is what the span carries — the operation's name, the refusal's code and the rule it
named, or the exception's type, plus the `traceId` and when — so a caller has nothing to
scrub and no way to be handed a value a message carried. `OpenObserveFailureLog` is the one
implementation and the only place the store's vendor is named: its columns are the span's own
tags with the dots flattened, derived from the tag constants rather than written again, so
renaming a tag cannot leave the query reading a column nobody writes.

- **The user is not optional in the query.** A door that could ask for everybody's failures
  is a different read under a different permission; leaving the filter out of the seam is
  what keeps that door from being opened by accident. **Which** user, though, is the
  caller's own business: the seam takes a `Guid` and cannot check whose it is, so a door that
  answers one person about themselves pins it to the acting Session and the seam's shape only
  stops it from being forgotten.
- **Registered only where `TelemetryOptions.CanSearch`** — a `SearchEndpoint` and a
  `SearchAuthorization` credential, independent of the exporter's. An install with neither
  has no `IFailureLog` at all, so **every caller resolves it as optional** and says in its
  own words that it cannot answer. A store that then refuses, times out, answers something
  that is not a search result, or answers rows of which this reader can read **none**, is one
  `FailureLogException`, whose message is never the store's own: there is nothing different a
  caller could do about any of them. One unreadable row among readable ones is dropped instead
  — a single row the store wrote oddly is not an outage — but a response that brought rows and
  yielded none is, because the empty list it would otherwise answer with reads as "you have no
  recent failures" for as long as nobody looks. That is also why the body is read as text and
  deserialized rather than through `ReadFromJsonAsync`, which validates the media type first
  and raises a different exception for a store answering `200 text/html`.
- **The row's time unit is derived, not assumed.** Which unit the stream counts in is the one
  thing about a store no build can check, and assuming it is worse than crashing: a list whose
  order and whose whole bound are by *when* would carry invented dates. The four candidates sit
  three orders of magnitude apart, so any instant this door can be asked about falls inside the
  window in exactly one of them; a value in none is a row this reader cannot read, and it is
  dropped — or, if it was the whole response, raised (above).
- **The search names its signal.** The store's own default is the logs, and a host that
  exports both has a stream of that name under each, so `SearchStreamType` (`traces`) rides
  the query — a missing parameter would read the wrong stream and answer zero rows, which is
  worse than an error because it reads as "you have no recent failures".

### Install verbs: backup and restore

A host answers two verbs before it serves anything. `InstallConsole.Requested(args)` is the
first thing after `builder.Build()` — ahead of `ApplyMigrations`, because a restore replaces
the schema those migrations would run against:

```csharp
if (InstallConsole.Requested(args))
{
    Environment.ExitCode = await InstallConsole.Run<OpticalDbContext>(app, args);

    return;
}
```

```
optical backup [<file or directory>] [--encrypt]
optical restore <archive> --confirm RESTORE
```

The product is read from the context type (`OpticalDbContext` is Optical), so no host repeats
its own name.

- **One archive is the install.** `manifest.json` (product, database, Postgres version, last
  applied migration id, whether keys and their certificate travel), `database.dump`
  (`pg_dump --format=custom`), `keyring/*.xml` and, where one is configured, `keyring.pfx`.
  The key ring lives in `<content root>/data/keyring`
  (`PersistKeysToFileSystem`, wired in `AddBaseWebApi`) rather than the framework default,
  which is machine-dependent and could not travel — without it every sealed secret in a
  restored install is unreadable. That folder is git-ignored. The application name is the
  host's `ApplicationName`, not the content-root path DataProtection would isolate by, so a
  restore elsewhere reads the same secrets. The name is the first link of DataProtection's
  purpose chain, so changing it — an assembly rename included — leaves everything sealed under
  the previous one unreadable, archives and their dumps with it. Each install keeps its own
  keys; what installs of a product share on a box is the name, not the ring.
- **The ring is encrypted at rest with the environment's certificate.**
  `Security:KeyRingCertificate` names a password-less PKCS#12 file, absolute or relative to the
  content root; an install keeps it apart from the ring (an archive of the ring alone, or a
  copy of `data/`, must not carry what opens it). `AddBaseWebApi` hands it to both
  `ProtectKeysWithCertificate` and `UnprotectKeysWithAnyCertificate` — on Linux the decryptor
  otherwise looks the certificate up in a store a file-loaded one is not in, and the host could
  not read its own keys. A ring copied to another environment, which holds another
  certificate, opens nothing. A key written before the certificate sits in clear and keeps
  opening what it sealed: nothing re-encrypts or revokes it. The archive carries the
  certificate as `keyring.pfx`, sealed whenever the keys are, so losing the environment's copy
  does not lose the ring; restore writes it to the target's own `Security:KeyRingCertificate`,
  which need not exist yet (the host builds without it, above), and refuses an install that
  names none. Such an archive is format 3, so a build that would leave the certificate behind
  refuses it.
- **The archive is created `0600` and can be sealed.** `--encrypt` encrypts the dump and keys
  under an operator passphrase (`NSAIL_BACKUP_PASSPHRASE` or a prompt, never an argument); the
  manifest records `Encrypted`, and an unencrypted archive says so. Archives from before this
  restore unchanged.
- **`pg_dump`, not a structured export**: a backup returns an install to its exact state, byte
  for byte; an export that survives a schema change is a different feature. So the runtime
  image carries `postgres-client` at the production server's major.
- **The dump is taken by a role that can step over the tenant policies**, which the app's own
  role deliberately cannot. `pg_dump` copies with `row_security off` and Postgres refuses a
  statement run that way by a role a policy applies to — `FORCE ROW LEVEL SECURITY` subjects
  even the table's owner (data-tenancy.md, The second wall) — so on a cell that has provisioned
  the app a role without `BYPASSRLS`, `backup` is a credential of its own: a superuser or a
  `BYPASSRLS` role on the same database, supplied as `Backup:ConnectionString` (the dump uses it;
  restore keeps the app's; a different host, port or database is refused, since the manifest
  names the app's). The verb asks before it starts the process and refuses
  by name, rather than ending in pg_dump's exit code on the first tenant table. Restore is not
  affected: an archive's data lands before its policies do.
- **Under MultiDb both verbs refuse** (`REFUSED:`, exit `4`): the install has no one database,
  and the tenants' own are not covered.
- **A cancel kills the child.** A Ctrl-C or SIGTERM while a child tool runs kills it and its tree, and the verb exits
  `130`; at a prompt the signal ends the process as usual.
- **A restore refuses before it writes.** `RestorePlan.For` throws `BackupFailure` on an
  archive whose schema this build does not know (newer), whose product is another product,
  whose Postgres major differs, whose archive format this build cannot read, or that carries a
  certificate to an install naming no `Security:KeyRingCertificate`. `Restore` adds refusals it
  raises before it touches the database: for an encrypted archive no passphrase, a wrong one,
  or a truncated entry; for a certificate, a target that is a directory, or one holding other
  bytes that it cannot write. Then the plan says what it will overwrite — database, key ring
  and certificate — and stops unless the operator passes
  `--confirm RESTORE` (and types the word again when stdin is a terminal). Exit codes: `0`
  done, `2` usage, `3` not confirmed, `4` refused, `130` cancelled.
- **Restore is replace, not merge.** The public schema is dropped whole and rebuilt from the
  dump — `pg_restore --clean` would leave behind anything the install grew after the backup —
  in one transaction (`pg_restore` renders the dump to a script, `psql --single-transaction` runs
  drop and rebuild together), so a failed restore leaves the database as it was. The rendered
  script is the whole database as plain SQL in the temp directory, which the README's Temp space
  line names. The archive's
  keys are staged in a folder inside the ring and swapped in after the database restored. The
  audit rows written before the restore are carried across it.
- **Both operations are audited** into `nsail_backup_audit`: who, when, product, both version
  stamps, and which archive. It is created if absent by raw SQL rather than being an entity
  with a migration, because it must be writable into a database whose schema is whatever the
  archive carried.

---

## WebApp bootstrap

Blazor host setup for interactive server rendering. Apps call `AddBaseWebApp` and
`UseBaseWebApp` alongside WebApi setup when serving both API and Blazor from the same host.
Entry component: `NsApp.razor`.

- `AddBaseWebApp` registers `TenancyCircuit`, the `CircuitHandler` that pins the request's
  tenant onto the circuit's scope while the connect request is still on the stack — a circuit
  outlives that request, and every later render runs in its own flow — and enters it on the
  flow of every inbound activity, so an event's send, whose scope is its own, connects and meets
  the tenant-state wall in the circuit's tenant. It no-ops under
  `Tenancy:Mode=None`; see [data-tenancy.md](data-tenancy.md#the-credential-is-stamped-and-checked-on-every-request).
- `AddBaseWebApp` also calls `AddMessagePolicies`, which lets a page's `[Authorize<TMessage>]`
  resolve. It lives here rather than in `AddBaseWebApi` because it serves pages: an API-only
  host has none and should not reference a Razor library. The Wasm client registers the same
  pair — see permissions.md.
- `UseBaseWebApp` marks the antiforgery cookie `Secure` on its way out, whatever the request's
  scheme, outside Development: a request that reaches the app as `http` must not carry it in
  the clear. Not `SecurePolicy.Always`, which refuses to issue a token over `http` and so fails
  the page; Development keeps the framework's `SameAsRequest` for a host on plain `http`.

### MapRazorApp

The Blazor host closes with `app.MapRazorApp<App>()`: it maps the razor components with the
WebAssembly render mode, and the server one (`/_blazor`) only where an assembly of the app —
the host's own, `App`'s, an `IRouteContributor`'s, or one they reference outside the framework —
names `RenderMode.InteractiveServer` or `InteractiveAuto` (what `@rendermode` compiles to): a
render mode is a value a component computes, so the metadata is the one place it can be read,
and a circuit door nobody can open is not mapped. A referenced assembly that cannot be loaded or
read counts as naming it: a doubt maps the circuit rather than breaking one. It adds every `IRouteContributor`'s assemblies, and installs
the 404 fallback. The fallback is the non-obvious half: `MapRazorComponents` maps only each
`@page`'s templates, so without it ASP.NET answers 404 before any component runs and
`NsRouter` never renders its NotFound. The fallback leaves out `/api` and file-looking paths
(`{*path:nonfile}`), so a missing endpoint or asset keeps its own honest 404.

### Request localization

`UseBaseWebApp` configures it. There is no `UseLocalization` to call and no culture list to
keep: a host that renders Blazor supports localization, and the supported set is **every
language some `IStringSource` carries** — embed `strings.pt.json` and Portuguese exists. A
source whose languages are not known at startup (a database one) returns an empty
`Languages`: `UseRequestLocalization` builds its middleware once, so a language added at
runtime could never reach it.

`UseHouseCulture()`, after it, puts `HouseCulture.For(name)` (`NSail.Localization`) on each
request's culture and UI culture: the negotiated language with its short date padded in its own
order (`DateFormatSegments.Pattern`, so English reads `MM/dd/yyyy` and Spanish `dd/MM/yyyy`) and a
24-hour clock (`HH:mm`, `HH:mm:ss`). It is one frozen instance per name, so a request costs a lookup
and a vendor component sees the same reference; a Wasm client adopts the same instance
(`Languages.Adopt(HouseCulture.For(name))`), so server and client print a date alike.

Three things are not in any source's `Languages` and are declared instead:

```json
{
  "Language": { "Base": "en", "Default": "es", "Offered": ["es", "en"] }
}
```

- **`Base`** is the language the base `strings.json` is written in — the one language that
  cannot be derived (the base file carries no code in its name); every source excludes it
  from `Languages` by contract.
- **`Default`** is a *preference*, not the base: the language the install renders in when
  nobody has chosen another and the browser asks for nothing offered. Conflating the two is a
  real defect: with `Default` doubling as the base, an install defaulting to `es` had a
  supported set of exactly `[es]` and could never serve its own English strings.
- **`Offered`** is what the install serves somebody who has chosen nothing — the set the
  browser votes among. **Unset means `Default` alone**, the common case: an óptica argentina
  offers `[es]`; a practice that attends in two languages says so.

Two derivations in `NSail.Localization` read them. **`Languages.Supported`** (called by the
middleware, `GetLanguageSettings` and `StringCatalog`) is every language the catalogs can render, English
included *by construction* (`Base` is `en`); it is the settings picker's list and what a
forced choice is validated against. **`Languages.Offered`** (middleware only) is the
narrower one, and the only one a browser is resolved against — conflating them served
English, beside a Spanish menu, to anyone whose Chrome was in English.

The language is decided **once per page load, on the server**:

1. the **forced choice** — the `.AspNetCore.Culture` cookie, which may name any `Supported` language;
2. else the **browser's `Accept-Language`**, among `Offered`;
3. else the install's **`Default`**.

**The server decides; the client adopts.**
- `UseRequestLanguage` sets `RequestCultureProviders` to `CookieRequestCultureProvider` then
  `OfferedLanguageProvider` — the stock `AcceptLanguageHeaderRequestCultureProvider` narrowed
  to `Offered`, because the middleware resolves an unfiltered header against
  `SupportedCultures`, which always carries English. A query-string culture stays out of the
  chain: it would move the prerender without moving the client that replaces it.
- `GetLanguageSettings` answers with the language **this request is being served in**
  (`IRequestCultureFeature`, so both the cookie and the browser's vote count), and the WASM
  boot runs `Languages.Negotiate(preference, served)` over it. The client never re-derives
  what the server answered — recomputing it from configuration is how the two halves drift.
  The browser is counted **once**, on the server.
- A saved preference is written by `SaveLanguageSettings`, which stores the row **and** writes
  the `.AspNetCore.Culture` cookie on its own response, persistent for a year: the row is
  what the client boots from, the cookie what the server prerenders from, and one handler
  writes both so they cannot drift.
- The cookie is a **carrier, not a preference** — the server must answer the first byte before
  any of our code runs — and it follows the row: an **authenticated** `GetLanguageSettings`
  sets the device's cookie equal to the user's row (planted, corrected, or deleted), so a
  language forced on one machine reaches every machine that account signs in on. An
  **anonymous** read never touches it (the sign-in page reads it signed out, where a delete
  would erase the choice it came to serve). Accepted gap: signing in on a new device, that
  first session reads in the install's language and the next load in the user's — a forced
  reload is not worth its loading screen.
- `Language` **null means "nobody has chosen"**, never "guess".
- The language never moves mid-session — `Languages.Adopt` is the only thing that sets one;
  it moves `CurrentCulture` and `CurrentUICulture` together, and it is a no-op off the
  browser (a thread default on the server would outlive its request). A late write that moved
  the words without the separators is a bug.

---

## Wasm bootstrap

```csharp
builder.AddHttpClients();              // the Wasm extension — builds the WasmUrlResolver from HostEnvironment
builder.Services.AddComponentServices();
builder.Services.AddMessaging();
builder.Services.AddPush(new Uri(builder.HostEnvironment.BaseAddress));  // the transport this host references
builder.Services.AddOpticalWasm();     // app-specific
```

Client hosts need HTTP client configuration for remote `Send` via `ISender`. `AddHttpClients` also
registers the browser's error reporting (`AddBrowserTelemetry`; Telemetry, above).

The push's transport is the host's own line, not a preset's: `NSail.BaseServices.Wasm`
references no transport project, because one referenced there rides in every client's download
whether it opens a feed or not. A host that listens references `NSail.Messaging.Sse` or
`NSail.Messaging.SignalR` and calls that project's `AddPush`; a host that does not calls
nothing and composes the closed `PushFeed` with `AddMessaging` (messaging.md, Pushed to
clients).

**Every Wasm client references `NSail.BaseServices.Wasm`, so what rides into a download is its
reference CLOSURE, not only what it declares** — a transitive reference costs exactly what a
declared one does. The closure is closed, and held closed by a test rather than by this page:
`WasmDownloadClosureTests` (`NSail.BaseServices.Wasm.Tests`) names every project and package in
it with the reason every Wasm client needs that one, and goes red the moment one more arrives.
A reference only some clients need goes on the host or kit that needs it, composed from that
host's own `Program.cs`; adding it here adds it to every client's download at once. The one
exception ever made is `NSail.Telemetry.Sdk` (and the two annotation projects its message is written
with): `AddHttpClients` reports the errors every client meets, because no client ships without
telemetry (Telemetry, above).

---

## HTTP clients configuration

`NSail.Messaging.Http` reads `HttpClients` from configuration:

```json
{
  "HttpClients": {
    "Optical": {
      "BaseUrl": "{scheme}://{host}:{port}",
      "TimeoutSeconds": 30
    }
  }
}
```

Each key must match the Area the clients generator derived for that Sdk — `NSail.Optical`
gives `Optical`. Nothing declares it, and the section is an override, not a required list;
see [generation.md](generation.md).

`BaseUrl` is a template. `AddHttpClients` takes an `IUrlResolver` and fills the three
`UrlTokens` — `{scheme}`, `{host}`, `{port}` — once per named client, at registration. A
`BaseUrl` with no token resolves to itself, so an absolute URL still works.

The Wasm client is served by the host it calls, so `WasmUrlResolver` fills the tokens from
`IWebAssemblyHostEnvironment.BaseAddress`: the client follows whatever port served it, and
no session configures its own. When
the port is the scheme's default the resolver drops the colon with it, because `Uri.Port`
reports 443 rather than nothing.
