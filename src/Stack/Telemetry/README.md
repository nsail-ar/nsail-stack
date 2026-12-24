# Telemetry

Traces, metrics and logs for a server host, on one OTLP exporter and one resource, so a request's
logs carry its trace's `traceId`. An app has observability by being a Stack app: `AddBaseWebApi`
calls `AddTelemetry` and nothing else is wired. The rule underneath is that no personal data
reaches telemetry; ids, timings and codes only, enforced at the export seam rather than by
discipline.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.Telemetry` | `AddTelemetry`, `TelemetryOptions`, the message span and interceptor, the scrubbers, `IFailureLog`, the handler of the browser's error report | `NSail.BaseServices.WebApi`; server hosts only, never a Wasm client |
| `NSail.Telemetry.Sdk` | `ReportBrowserErrors` and its generated client (`AddTelemetryHttpClients`) | `NSail.Telemetry` (the handler), `NSail.BaseServices.Wasm` (the sender) |

## Use it

A host on `NSail.BaseServices.WebApi` needs nothing:

```csharp
builder.AddBaseWebApi();    // calls builder.AddTelemetry(...)
```

To compose it alone, name the meters of modules telemetry does not reference:

```csharp
builder.AddTelemetry("MyModule.Meter");
```

Turn export on with configuration: the endpoint and the credential are keys of the `Telemetry` section like any other, so appsettings, the environment (`Telemetry__Authorization`) or any other .NET source can hold them, in .NET's own order.

```json
{
  "Telemetry": {
    "Endpoint": "https://collector.example.com/otlp",
    "Tenant": "acme",
    "SamplingRatio": 1
  }
}
```

```bash
Telemetry__Authorization="Basic ..."    # the finished Authorization header value, used verbatim
```

Exactly one of `Endpoint` and `Authorization` set is a misconfiguration: outside Development the host
refuses to start, in Development it logs a Warning. The exporter's failures (a rejected key, an
unreachable collector) are logged through `ILogger`, at most once a minute.

With no credential nothing is exported and nothing is collected: no exporter is registered, so a
dev machine and CI are silent without any environment branch.

## Configuration

`TelemetryOptions`, bound from the `Telemetry` section:

| Key | Default | Meaning |
|---|---|---|
| `Endpoint` | none | The collector's base URL; each signal posts to `{Endpoint}/v1/traces`, `/v1/metrics`, `/v1/logs` (protocol HTTP/protobuf). Export needs this and the credential; one without the other refuses the start outside Development. |
| `Tenant` | machine name | Resource attribute `nsail.tenant`, the install. |
| `SamplingRatio` | `1` | 0 to 1, parent-based. Never a branch on the environment. |
| `ServiceName` | derived | Overrides `service.name`; by default the product, taken from the host assembly's Area. |
| `InstanceId` | none | For a human reading the section; nothing sends it. |
| `SearchEndpoint` | none | Base URL of the store's search API, where spans are read back. Not the same address as `Endpoint`. |
| `SearchOrganization` | `default` | The store's organization. |
| `SearchStream` | `default` | The store's stream name. |
| `SearchStreamType` | `traces` | Which signal is searched. |
| `Authorization` | none | The write credential, the finished header value. An image build may write it into the published appsettings so every install of the image exports with no hand step: then it must be a key that can do nothing but ingest. Never in a repository's appsettings, or a dev machine and CI would export. |
| `SearchAuthorization` | none | The read credential for the search, independent of the write one. A key that reads the store back never ships inside an image: the install's environment holds it. |

Resource attributes are the backend's filters: `service.name`, `service.namespace` (`nsail`),
`deployment.environment`, `nsail.tenant`.

**Instrumented:** ASP.NET Core, HttpClient, EF Core, Blazor's own sources and meters, the
background module's two meters (`BackgroundJobMetrics.MeterName`, `DeferredWorkMetrics.MeterName`)
and any meter names passed to `AddTelemetry`. `AddBaseWebApi` passes `TenantPolicies.MeterName` and
`QueueMetrics.MeterName`.

**The message span.** `TelemetryInterceptor<>` registers open-generic and wraps every send as a
span named `{Area}.{Feature}.{Object}` (source `NSail.Messaging`), registered whatever the
configuration. It carries only `nsail.outcome` (`ok`, `refused`, `failed`, `cancelled` when the caller's token
was cancelled, which sets no Error status), `nsail.user`, and, by how it ended, `nsail.problem` (the
Problem's code) and `nsail.rule` on any problem, or `nsail.failure` (the exception type) on a crash.
A problem of status 500 or more is `failed`, not `refused`. The outermost send's span stays open until
the unit of work's COMMIT settles, and a failed COMMIT fails it. It never reads a message's members.

**The browser's errors.** A server-side exporter sees nothing of what breaks in the page, so the
browser reports its own through one message, `ReportBrowserErrors` (`POST api/telemetry/browser-errors`),
and the host re-logs each error through the pipeline above. No registration is needed on either
side: `AddTelemetry` registers the handler, the endpoint and an audience-less built-in policy
(`Telemetry.Policies.BrowserErrors`), because the error splash and the sign-in page fail before a
session exists; `AddHttpClients` on the Wasm builder registers the sender.

- **Sources.** The WebAssembly client's `ILoggerProvider` takes every call at Error or above
  and an `IErrorBoundaryLogger` takes what an `ErrorBoundary` catches (`BrowserErrorSource.Log`,
  `Boundary`); `ns.js` forwards `error` and `unhandledrejection` (`Window`, `Promise`), so a
  script failure reaches the same door from a circuit host too. A `Window` or `Promise` error
  whose first frame, the one that threw, names no http(s) script URL is a script injected into
  the page (an automation's `evaluate`, an extension's), even when a frame below names the page
  that called the browser API it wrapped, so neither `ns.js` nor the handler passes it on, and
  `ns.js` spends none of the page's allowance on it; one with no frames still is. A batch leaves
  after two seconds (ten at most), is kept once on a failure and then dropped; the export's own
  HTTP failures are never reported again.
- **What travels.** The logger's category, the exception's type and its frames, the source and a
  per-page-load session id. Never the message or the template, which are free to quote what was
  typed: `LogScrubber` would cut them again at the exporter, and the browser does not send them.
  The record's `exception.type` is the browser's own, through `IRemoteException`.
- **Where it is attached.** The message's span carries `nsail.browser.page` (the address cut to its
  route shape: query and fragment dropped, any segment that reads as a value becomes `{id}`),
  `nsail.browser.session` and `nsail.browser.tenant`; the records join it by `traceId`.
- **Ceilings.** `[Throttled(60)]` per address on the message, and `BrowserErrorBudget` per session
  id: 60 errors a minute, past which the send is refused `TooManyRequests`. The browser's session id
  is its own, minted per page load, so the ns.js reporter and the WebAssembly one count separately.
  The distinct logger categories a browser may mint are capped (256, then `Browser.Other`): the
  host's logger factory keeps every category for the life of the process.

**Scrubbing.**

- `Scrubber` (span processor) is an allow-list: only `nsail.*` and a closed list of HTTP and
  database tags and Blazor's component type, method and circuit id survive (the list is in
  `Scrubber.cs`); any other tag is dropped. It cuts `url.full` to its origin and sets `url.path`
  to the route template (`http.route`), dropping it where there is none. A database span keeps
  its statement (`db.query.text`, `db.statement`) with every quoted string literal masked to
  `?`, and drops its parameters (`db.query.parameter.*`).
- `LogScrubber` (log processor, at the exporter only, so console and file keep the full line)
  keeps the category, level, event id and message template. An attribute travels only if its type
  cannot carry prose (`Guid`, numbers, `bool`, enums, dates, durations); every string is dropped.
  An exception travels as `exception.type` and `exception.stacktrace` (its frames), never its
  message. Its inner chain (every `InnerException`, and each of an `AggregateException`'s) travels
  the same way, outermost first: `exception.inner.type` (one type per line) and
  `exception.inner.stacktrace` (each one's frames under a ` ---> {type}` line). The first
  `DbException` in the chain with a SqlState carries it as `db.response.status_code`.
- A log line therefore cannot carry an alert. What the backend must name rides a metric attribute.

**Reading failures back.** `IFailureLog.Read(FailureLogQuery(UserId, Since, Max), ct)` answers one
person's own recent failures, newest first, as `LoggedFailure` (time, operation, problem code, rule,
failure type, trace id). It is registered (as `OpenObserveFailureLog`) only when both
`SearchEndpoint` and `SearchAuthorization` are set, so resolve it as optional. A store that cannot be
read throws `FailureLogException`.

## How it fits

- [BaseServices](../BaseServices/README.md): composes it, and passes the meters of modules this one
  cannot reference.
- [Background](../Background/README.md): its job and deferred-work metrics are subscribed here.
- [Messaging](../Messaging/README.md): the interceptor sits in the send pipeline, outside the security
  interceptor.
- [Security](../Security/README.md): the acting user on the span.
- [Metadata](../Metadata/README.md): span names and the product derive from `MetadataProvider`.
- [Configuration](../Configuration/README.md): `Load<TelemetryOptions>`.

## Going deeper

- Doctrine: [baseservices.md, Telemetry](../../../plugins/nsail-stack/doctrine/baseservices.md#telemetry)
- Tests: [test/Stack/Telemetry](../../../test/Stack/Telemetry)
