# Generation

How NSail uses Roslyn source generation. If the compiler can infer structure from
attributes and conventions, generate the wiring — prefer it over manual wiring when the
pattern is stable.

The developer writes message types, handler classes, and partial setup methods with
`[Generated]`. The generator produces DI registration, minimal API endpoint mapping,
HTTP client senders, the two ends of the push, and the entity mappers.

---

## Projects

| Project | Role |
|---|---|
| `NSail.SourceGenerator` | Roslyn incremental generators |
| `NSail.SourceGeneration.Annotations` | `[Generated]`, `[Source]` attributes and enums |
| `NSail.SourceGeneration.Testing` | Test helpers for compilation-based generator tests |
| `NSail.Injection.Annotations` | `[Injectable]` attribute |
| `NSail.TypeScriptGenerator` | Build-time tool, not an analyzer: an Sdk runs it over its own sources to write a React client's `sdk.ts`, with `HttpModelFactory`'s model — [react.md](react.md) |

---

## The setup pattern

Kit and App projects compose in a plain static entry and declare each generated method in a
**partial static holder** of its own, every file named by what it contributes
([naming.md](naming.md): a kit WebApi's entry is `Api.cs`, an app host's `Web.cs`). The Sample's
`Web.cs`, `Dependencies.cs` and `Endpoints.cs`:

```csharp
public static class Web
{
    public static void AddSampleWebApi(this IServiceCollection services, IConfiguration configuration)
    {
        // … data, authentication
        services.AddSampleServices();           // generated
        services.AddSampleEndpoints();          // generated
        services.AddSampleInProcessClients();   // generated
        services.AddSampleSecurity();           // manual
    }
}

internal static partial class Dependencies
{
    [Generated(Services.Registration)]
    internal static partial void AddSampleServices(this IServiceCollection services);
}

internal static partial class Endpoints
{
    [Generated(Http.Endpoints)]
    internal static partial void AddSampleEndpoints(this IServiceCollection services);
}
```

Sdk projects generate HTTP clients:

```csharp
[Generated(Http.Clients)]
public static partial void AddOpticalHttpClients(this IServiceCollection services);
```

---

## Generation targets

Defined in `NSail.SourceGeneration.Annotations`:

| Attribute | Enum value | Output |
|---|---|---|
| `[Generated(Services.Registration)]` | `Services.Registration` | `services.AddScoped<Handler>()` for `[Injectable]` types |
| `[Generated(Http.Endpoints)]` | `Http.Endpoints` | `IEndpointEntry` implementations for `[Http]` messages |
| `[Generated(Http.Clients)]` | `Http.Clients` | `HttpSender<TMessage>` subclasses registered as `ISender<TMessage[, TResult]>` |
| `[Generated(Http.InProcess)]` | `Http.InProcess` | `ISender<TMessage[, TResult]> → InProcessSender<...>` for `[Http]` messages |
| `[Generated(Push.Publishers)]` | `Push.Publishers` | `IPublisher<TMessage> → PushPublisher<TMessage>` for `[Pushed]` messages |
| `[Generated(Push.Clients)]` | `Push.Clients` | a `PushedMessage<TMessage>` entry per `[Pushed]` message, the closed list a client's feed publishes from |
| `[Generated(Queue.Producers)]` | `Queue.Producers` | `ISender<TMessage> → QueueSender<TMessage>` for `[Queue]` messages (the durable send side) |
| `[Generated(Queue.Consumers)]` | `Queue.Consumers` | a `QueueConsumer<TMessage>` entry per `[Queue]` message, the closed list the drain delivers from |
| `[Generated(Policies.Handlers)]` | `Policies.Handlers` | a `PolicyHandler` per `IMessage` in scope, plus their DI factories |
| `[Generated(Mappers.Entities)]` | `Mappers.Entities` | an `IEntityMapper<TSource, TEntity>` per `[MapFrom]` and an `IProjection<TEntity, TRow>` per `[MapTo]` in scope |

Each transport groups its artifacts in one enum. For HTTP: `Clients` is the remote send side, `Endpoints` the receive side, and `InProcess` the local counterpart of `Clients` — same `[Http]` contract, dispatched directly to the handler in the host that exposes the endpoints.

A sender writes each route value through `HttpRequestMessageBuilder.Segment` (one escaped segment, invariant culture) and each query and header value invariantly, dates and times round-trip (`O`): the server parses invariantly, and a value must not change the path.

`Http.InProcess` is declared in the kit's WebApi setup (same assembly as the handlers) and called from `Add{Kit}WebApi()`. It makes `Mediator.Send` dispatch locally in the host that owns the handlers — required for server-side prerendering of components that send messages. There is no implicit sender fallback and `[Http]` is the gate — the sender-registration semantics live in [messaging.md](messaging.md) (In-process vs remote).

For the push, the same pair over `[Pushed]` instead of `[Http]`, both from one walk so what the
server sends is exactly what a client can name: `Publishers` is the server side and `Clients`
the client side. One pair for every transport — nothing generated names one, because which
transport a client listens over is its own composition's and the server serves them all
(messaging.md, Pushed to clients). `Push.Clients` sits beside `Http.Clients` in the kit's Sdk
`Clients.cs` (`Add{Kit}PushClients`, called from each app's `Browser.cs`); `Push.Publishers`
sits beside `Http.Endpoints` in the WebApi `Endpoints.cs` (`Add{Kit}PushPublishers`, called from
`Add{Kit}WebApi`) with `[Source(Assembly = "NSail.{Kit}.Sdk")]` — a pushed event is published
from the WebApi but declared in the Sdk, and no handler there names it for the default scan to
find. The generated `Add{Kit}PushPublishers` composes the push's own services first (`AddPush`:
both transports' server halves and the install's `PushAudience`), so a composition that mounts
the kit alone — a handler harness — resolves every publisher it registers; a host that composed
the push earlier keeps its own.
`PushMountTests` (`NSail.Architecture.Tests`, enforced in the products' repository) holds both roots of every product to the
`[Pushed]` messages its host carries, so a forgotten holder fails the build instead of leaving
a screen stale. Runtime semantics: [messaging.md](messaging.md) (Pushed to clients).

`Mappers.Entities` sits in the kit's Data project `Mappings.cs` (`Add{Kit}Mappings`, called from
`Add{Kit}Data`), beside the entities that declare `[MapFrom]`/`[MapTo]`. Only keys, construction
and member copying are generated; every graph decision is the runtime's `EntityPair`, so the
emitted file stays a list of assignments a reader can follow. What a mapper does and when a
handler reaches for it: [data.md](data.md#mapping).

A TypeScript client is not a Roslyn target — a source generator can only add C# to the
compilation — so it is a tool an Sdk's build runs after its compile: the same sources, read
with `HttpModelFactory`, beside the `[Generated(Http.Clients)]` holder whose messages it
carries ([react.md](react.md)).

For the durable queue, the same pair over `[Queue]`, from one walk so what one host stored the
other can name: `Producers` is the send side and `Consumers` the receive side. The producer
writes a row through the operation's own `DbContext`, so a queued send commits with the
operation that made it; the consumer entry is what turns the stored type name back into a
message, which is why the list is closed. `Queue.Producers` sits beside `Http.Endpoints` in the
WebApi `Endpoints.cs`, `Queue.Consumers` beside it in the host that drains, both with
`[Source(Assembly = "NSail.{Kit}.Sdk")]` where the messages are declared. Both holders compose
the queue's own services first, the shape `Add{Kit}PushPublishers` already uses, so a
composition that mounts the kit alone resolves what it registers — which is why **the project
declaring either holder takes a `PackageReference` to `NSail.Messaging.Queue`**: the emitted
line names `AddQueue` / `AddQueueDelivery`, so without it the first adoption fails to compile
before it reaches this page. Two refusals are build errors: **NSG014** for `[Queue]` on a
message that returns a result, **NSG015** for `[Queue]` beside `[Http]`; both are reported from
the `Producers` end alone, so an assembly holding both holders is told once.
Runtime semantics: [messaging.md](messaging.md) (The durable queue).

---

## Injectable

Mark handler and service classes:

```csharp
[Injectable]
public class PrescriptionHandler : IHandler<CreatePrescription> { ... }
```

Optional parameters:

```csharp
[Injectable(Lifetime = ServiceLifetime.Singleton)]
[Injectable(As = [typeof(IMyService)])]
```

The `Services.Registration` generator scans the compilation for `[Injectable]` types and emits registration code.

---

## HTTP messages

Messages define their HTTP surface with attributes from `NSail.Messaging.Annotations`:

```csharp
[Http(Post, "api/prescriptions")]
public class CreatePrescription : IMessage
{
    [Required]
    public string? PatientName { get; set; }
}

[Http(Get, "api/prescriptions/{id}")]
public class GetPrescription : IMessage<Prescription>
{
    [AsRoute]
    public Guid Id { get; set; }
}
```

### Binding attributes

| Attribute | Binding |
|---|---|
| `[AsRoute]` | Path segment |
| `[AsQuery]` | Query string |
| `[AsHeader]` | Request header (one value; a collection is `NSG024`) |
| (default on Post/Put/Patch) | JSON body |

Only public, instance, non-indexer properties with a public `set` or `init` (an optional `init` is `NSG026`) and no `[JsonIgnore]` enter the model, read once as the most derived declaration; any other member is not on the wire.

Use `Method` enum (Get, Post, Put, Delete, Patch, Head, Options) — not ASP.NET `[HttpGet]` etc. Members bind from the query string on Get, Delete, Head and Options and from the JSON body on Post, Put and Patch. Head and Options are mapped with `MapMethods` (route tokens and `[AsRoute]`/`[AsHeader]` still win).

Sdk projects import `static NSail.Messaging.Annotations.Method` via global usings.

### The message owns its defaults, the binding respects them

A query or header property that is not `required` binds as an **optional** parameter: the
generated endpoint widens it to carry "absent" and assigns it only when the request
supplied it, so an omitted parameter leaves whatever the message's own declaration gives
the property.

```csharp
public required Guid PartyId { get; set; }   // required in the query string
public int PageIndex { get; set; }           // optional; absent leaves 0
public int PageSize { get; set; } = 10;      // optional; absent leaves 10
```

The default itself is never copied into the generated code — it cannot be, since the
message usually lives in a referenced assembly whose symbols carry no syntax. The
generator emits *no assignment* and lets the initializer run.

**A body member follows the same rule.** A non-`required` member of a generated `*Body`
DTO can hold "absent", and is assigned onto the message only when the JSON supplied it:

| Message declares | The DTO declares | Omitted from the JSON |
|---|---|---|
| `required int Sequence` | `required int Sequence` | binds as required |
| `int Retries { get; set; } = 3` | `int? Retries` | leaves 3 |
| `DateTime? ExpiresOn` | `DateTime? ExpiresOn` | leaves the declared value |
| `string? Notes { get; set; } = "n/a"` | `string? Notes` | leaves `"n/a"` |
| `List<string> Tags { get; set; } = []` | `List<string> Tags = default!` | leaves the list |

**Every** non-`required` body member is optional, whatever its type, as on the query side.
A value type is widened because, declared non-nullable, an omitted member arrives as `0` or
`false` — indistinguishable from a caller who sent them; on the wire such a member is
`nullable: true` in the OpenAPI body schema.

Consequence: an omitted member and an explicit `null` are the same request, so a nullable
member with a non-null default cannot be cleared through the body. A member that must be
clearable needs a default of `null`.

**`required` carries through** to the generated DTO, so the deserializer enforces it and the
OpenAPI body schema lists it. Mark a member `required` when the operation genuinely has no
default for it.

### Enums cross the wire as names

`NSail.Serialization.JsonOptions` is the wire contract. The generated client serializes
with `JsonOptions.Wire`; the host copies `JsonOptions.Converters` into its own pipeline via
`AddMessagingJson()` (called by `AddBaseWebApi`). Enums are **written as names** in both
directions, and numbers are still accepted on read. A query-string enum was always a name,
so the two edges agree. `long`, `ulong` and `decimal` are **written as strings** the same
way and read from either form, because a JavaScript reader would round them (react.md).

### The client name is derived, never declared

There is no `[ServiceEndpoint]` attribute — no such type exists. The name of the
`HttpClient` a generated sender asks for is **the Area of the class that declares the
`[Generated(Http.Clients)]` partial method**, resolved from that class's full name:

1. If the compilation declares `[assembly: MetadataTemplate("…")]`, the Area is whatever
   segment that template binds to `{Area}` (see [metadata.md](metadata.md)).
2. Otherwise — no template, an unparseable one, or one that binds no `{Area}` — the Area is
   the **second segment of the namespace**, which is what the default template
   `{Root}.{Area}.{Feature}.*.{Object}` yields anyway.

So `Clients` in `namespace NSail.Optical` produces senders whose name is `Optical`, and
nothing in the Sdk says the word:

```csharp
namespace NSail.Optical;

public static partial class Clients
{
    [Generated(Http.Clients)]
    public static partial void AddOpticalHttpClients(this IServiceCollection services);
}
```

The derived name is emitted as the sender's `Name`, which `HttpSender` passes to
`IHttpClientFactory.CreateClient`.

**The base URL is derived too.** `AddHttpClients` gives every named client the host's own
origin, so a kit served by the host that serves the app needs no configuration. The
`HttpClients` section is an **override** for a kit that lives elsewhere (URL tokens and
`TimeoutSeconds`: [baseservices.md](baseservices.md)):

```json
{
  "HttpClients": {
    "Optical": {
      "BaseUrl": "https://localhost:5001"
    }
  }
}
```

The key must equal the Area for an override to land; nothing has to be listed to work. If a
client still ends up with no base address, `HttpSender` throws
`MessagingProblem.ClientNotConfigured` naming the client and the message — a sender always
builds a relative URI, so that state can never reach the network and must not be quiet.

---

## Diagnostics

A generator that cannot honour what the code declares reports a build error rather than
generating something else; what it can honour, and loses data doing, is a warning. Ids are
`NSG` + three digits, allocated sequentially in `GeneratorDiagnostics` and tracked in
`AnalyzerReleases.Unshipped.md`; an id is never reused, so a suppression keeps meaning the
same thing.

| Id | Severity | Meaning |
|---|---|---|
| `NSG001` | Error | An `[Http]` route token has no route-bound property on the message. |
| `NSG002` | Error | A `[Pushed]` type does not implement `IMessage` — only an event can be published, so nothing would ever be pushed. |
| `NSG003` | Error | A `[Pushed]` event declares or inherits a public property — the body reaches every seat of the tenant, so a property is a row crossing the org wall. |
| `NSG004` | Error | A `[MapFrom]` would write `OrganizationId` by name alone — moving a row between branches is a decision (nsail's `plugins/nsail-kits/doctrine/org-map.md`), so it is named on the member or `[MapIgnore]`d. |
| `NSG005` | Error | A `[Primitive]` member's type differs from its source's — copied whole, it cannot be converted. |
| `NSG006` | Error | A mapped member has no conversion from its source; for a projection, none a query can translate (no parsing). |
| `NSG007` | Error | A mapped type cannot be built: no parameterless constructor, or abstract with no discriminator to pick a derived type. |
| `NSG008` | Error | `[MapFrom]` names a type that is not a class. |
| `NSG009` | Error | A projection cannot carry one of its source's derived types: the row's base declares another discriminator, or no derived type for that value. |
| `NSG010` | Error | `[MapFrom]` or `[MapTo]` sits on an open generic type — generated code names one closed type. |
| `NSG011` | Warning | A `[MapFrom]` source member is written to no member of the entity — the caller sends it and every save drops it (data.md, Mapping). |
| `NSG012` | Warning | A settable `[MapTo]` target member is read from no member of the entity — every row reaches the caller with it empty. |
| `NSG013` | Error | An `Ignore` entry on a `[MapFrom]` or `[MapTo]` names a member the type does not declare, so it silences nothing. |
| `NSG014` | Error | A `[Queue]` message implements `IMessage<T>` — a durable send answers "accepted" and never the outcome, so there is no result to hand back. |
| `NSG015` | Error | A `[Queue]` message also carries `[Http]` — each registers an `ISender`, so every send would meet `MultipleSenders` at runtime. |
| `NSG016` | Error | A `[Throttled]` `Identity` names no public string property bound from the body under its own name (no `[JsonPropertyName]`) — it would cap no account, silently, and go on doing so after a rename. |
| `NSG017` | Error | An `[Http]` route segment mixes a token with literal text. |
| `NSG018` | Error | A route-bound member (`[AsRoute]`) has no token in the route — it would be required from a value the template never carries. |
| `NSG019` | Error | Two `[Http]` messages in one scope share a verb and a path once token names are ignored (a constraint still tells routes apart) — the endpoints would meet `AmbiguousMatchException` at request time. |
| `NSG020` | Error | `[Source(Assembly = ...)]` names an assembly the compilation does not reference — the holder would register nothing and look finished. |
| `NSG021` | Error | A holder's class is nested, generic, not `partial` or in the global namespace — the generated half re-declares the class and cannot match it. |
| `NSG022` | Error | A holder has no `IServiceCollection` parameter — the registrations have no receiver; the generated body uses the parameter's own name. |
| `NSG023` | Error | An `[Http]` message declares no path — it has no route to map or call. |
| `NSG024` | Error | A header-bound member (`[AsHeader]`) is a collection — HTTP joins a repeated header into one line, which the endpoint binds as one element. |
| `NSG025` | Error | A `[MapFrom]` member reads a nullable value into a non-nullable member that is not the target's key — nothing says what "no value" becomes. A `[MapTo]` row reads it as the default, since a query provider translates the projection; a null or empty text reads the target's default. `Ignore` on the `[MapFrom]` withdraws the member from that pairing. |
| `NSG026` | Error | An `[Http]` message has an `init`-only member that is not `required` — the endpoint assigns an optional member after building the message (CS8852). |
| `NSG027` | Error | An `[Http]` message has no public parameterless constructor (a positional record, a constructor with parameters) — the endpoint builds it with `new T { … }` (CS7036). |

`NSG001` is an error, not a warning: an unbound token is dropped from the mapped route, so
the endpoint would answer at a URL the message never declared and the mismatch would only
surface as a 404 at runtime.

A route token is a whole segment, with an optional constraint, `?`, default or `*` (`{id:guid}`,
`{id?}`, `{*rest}`): the member is bound by the name alone. Text beside a token in one segment
(`v{version}`, `{a}.{b}`) is `NSG017`, because the client writes a token as one escaped segment.

`NSG011` and `NSG012` are warnings: the mapping works, it just loses the data, and a partial
message or a narrow row is often exactly what was meant. An app that wants them refused raises
them in its own `.editorconfig` or `WarningsAsErrors`.

---

## Source scope

By default, generators scan the current compilation assembly. To scan another assembly,
use `[Source]` on the partial method:

```csharp
[Generated(Services.Registration)]
[Source(Assembly = "NSail.Optical.WebApi")]
private static partial void AddOpticalServices(this IServiceCollection services);
```

Use when registration must pull types from a referenced assembly.

---

## Incremental pipelines

An edit must not re-read the project. A generator's pipeline holds only value-equal data:

- **Models are records of equatable data** — names, declarations, spans, arguments; lists are
  `EquatableList<T>`. A model never holds a symbol, a `Diagnostic` or a `Location`: findings
  travel as `DiagnosticInfo` (descriptor, tree, span, arguments) and become diagnostics in the
  renderer.
- **The holder comes from the attribute provider** (`FindGeneratedTargets`), and the types in
  scope are inspected from their own declarations (`GatherInScope`), so an edit re-reads the
  types of the edited file only. Only a declaration that carries an attribute, or a base type,
  other than the store's own (`Migration`, `ModelSnapshot`, `[DbContext]`, `[Migration]`) reaches
  the semantic step (the mappers' context scan accepts only a base) — a migration is the bulk of a Data project — so an inspection reads an
  attribute or a base, never the name or the members of an unmarked type. A partial type is
  inspected once, on its first declaration that qualifies.
- **A step reads the compilation in two cases only**: a holder with `[Source]`, whose scopes are
  referenced assemblies reachable no other way, and the mapper emission, which walks the types
  reachable from the declarations. Either step's output is an equatable model, so nothing after
  it reruns.
- **Mappers** emit inside a pipeline step and register only the text and findings; the entities
  the store's model declares (`Entity<T>()`, `DbSet<T>`) are gathered from the syntax.
- **Caching skips work, never changes the result**: an edit to a fact another file's type reads
  (a base class in `A.cs` under a `[Pushed]` or `[MapFrom]` type in `B.cs`) regenerates `B`'s
  output on that edit.
- **A finding is reported inside its file's tree**, so the compiler applies that file's
  `#pragma warning` and `.editorconfig` severity to it as it does to its own warnings. The tree
  compares by reference: an unedited file keeps its tree and the finding stays equal; a location
  rebuilt from a path is outside every tree, and neither reaches it.
- **A new generator owes the proof**: `IncrementalityTests` runs it twice over an unrelated edit
  and every step but the compiler's own inputs, and every output, must be `Cached` or
  `Unchanged`; the scan steps (`LocalTypes`, `ContextSets`) must be `Cached`,
  since `Unchanged` there means an unrelated type was inspected again.

---

## What gets generated

- **Endpoints** — for each `[Http]` message in scope (the handler is resolved at send time), an
  `IEndpointEntry` that maps the route to `Mediator.Send`. Every emitted entry carries two
  things the runtime reads off the route table, never a per-endpoint decision:
  `MessageEndpointMetadata`, which names the message before ASP.NET binds anything (so the
  security gate answers ahead of a binding failure — messaging.md), and `[GeneratedCode]`,
  which lets a sweep tell these apart from the hand-mapped `IEndpointEntry` classes a kit
  writes for a PDF, an asset's bytes or a capability-token feed. The entry also binds the
  request and hands the pipeline the delivery's headers (`X-NSail-*` — messaging.md).
- **HTTP clients** — for each `[Http]` message in an Sdk project with
  `[Generated(Http.Clients)]`, a typed `HttpSender` registered as `ISender<TMessage>`.
- **In-process senders** — for each `[Http]` message in scope of
  `[Generated(Http.InProcess)]`, `services.AddScoped<ISender<...>, InProcessSender<...>>()`.
- **Service registration** — for each `[Injectable]` class, the appropriate
  `IServiceCollection` calls.

---

## Testing generators

```
test/Stack/Generation/
  NSail.SourceGenerator.TestAssets/   # fixture types
  NSail.SourceGenerator.Tests/        # compilation-based tests
```

Use `NSail.SourceGeneration.Testing.CompilationUnitBuilder` to build Roslyn compilations in tests.

---

## Agent rules

- Follow existing generator patterns before inventing new ones; do not implement new
  generators unless explicitly requested.
- Handlers use `[Injectable]` — no hand-written `services.AddScoped<Handler>()` in kit/app
  setup where `[Generated(Services.Registration)]` exists.
- API operations are messages with `[Http]` — no ASP.NET controllers. Route strings are
  defined once, on the message, never duplicated in handlers or clients.
- Client calls: the Sdk has `[Generated(Http.Clients)]` and the client host calls
  `Add{Kit}HttpClients`.
- Server hosts that render components (prerender) need `Http.InProcess` wired via
  `Add{Kit}WebApi` — without it `Mediator.Send` fails with `SenderNotFound`.
- Kits and apps compose through setup chains.
