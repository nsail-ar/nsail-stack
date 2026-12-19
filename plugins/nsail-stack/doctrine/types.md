# Types

Shared types in `NSail.Types`, `NSail.BclExtensions` and `NSail.Configuration`.

---

## NSail.Types

Namespaces use capability names, not the project name:

| Namespace | Contents |
|---|---|
| `NSail.Problems` | Error model (RFC 7807-inspired) |
| `NSail.Paging` | Pagination primitives |
| `NSail.Serialization` | The wire's JSON contract (`JsonOptions`) |
| `NSail.Tones` | `BrandTone` — the one derivation of an ink or a state from a picked colour. Down here because both the API edge (a kit, at save) and the palette (the Stack, at paint) have to reach it; see [ui/branding.md](ui/branding.md) |
| `NSail.Text` | Text somebody WROTE, which the app renders instead of deriving: `Markdown` (a guide chapter, a manual, a note), `NamedTokens` (the `{name}` a template travels as) and `WebAddress` — whether a written address may become an `href`, asked by every surface that draws one it did not derive; see [ui/navigation.md](ui/navigation.md) and [ui/guide.md](ui/guide.md) |
| `NSail.Privacy` | `PersonalData` — what kind of person's datum a column holds — and `PersonalDataComment`, the words it is written with in the column's comment. Down here because both ends of that carriage read them and neither may own them: the model pass that writes the comment, and whatever reads the catalog back without knowing any product; see [data.md](data.md#provider) |
| `NSail.Builds` | `BuildVersion.Current` — the build this process runs, the one word the menu prints, the server stamps on every answer to a signed-in caller and the client compares against — and `ServerBuild`, what the transport heard the far side answer. Down here for the same reason `Tones` is: the transport writes it and the chrome reads it; see [messaging.md](messaging.md) |

---

## Problems

NSail uses a structured error model for expected failures.

| Type | Role |
|---|---|
| `Problem` | Error payload (code, title, issues, status); `IsRetryable()` says whether a second try can pass — no response, a 5xx, 408 or 429, never `TenancyProblem.Suspended` — and `isRetryable` in `@nsail/stack` answers alike |
| `Issue` | Individual validation or business issue |
| `BusinessException` | Thrown by handlers; converted to `Problem` in HTTP layer |
| `BusinessProblem` | Factory helpers for common business errors |
| `MessagingProblem` | Messaging-specific problems |
| `NetworkProblem` | HTTP client failures |
| `SecurityProblem`, `SystemProblem`, `ExternalProblem`, `InputProblem`, `TenancyProblem` | Ready factories per family — authorization, internal failures, external dependencies, input validation (`InputProblem.For<T>()` builds through `InputProblemBuilder`, implicitly convertible to `Problem` and to `Exception`); `TenancyProblem.Suspended` is the 503 a tenant the install has suspended is answered (data-tenancy.md) |

Handlers throw `BusinessException`, usually via implicit conversion from `Problem`:

```csharp
throw new BusinessException(BusinessProblem.NotFound(typeof(Prescription), id));
```

**The entity a refusal is about is a `Type`, never a name.** `NotFound`, `Conflict`,
`AlreadyExists` (the one naming no member) and `InUse` derive the concept's key through `MetadataProvider.KeyFor` and put
that key in `Issue.Arguments["entity"]`; `StringManager` resolves it to the label when it fills
`{entity}`, so a Spanish counter reads *Depósito* and not *Store*. The English `message` and
`Issue.Source` keep the bare type name, for the untranslated fallback and `Problems.{Code}.{Source}`
scoping. The key is derived at the throw site because it is the last place holding
the type: the browser carries the catalogs and none of the `*.Data` assemblies. That is why
`NSail.Types` names `NSail.Metadata`, which itself depends on nothing, and why the provider there
is constructed rather than injected — a static factory has no container, so a company's
`MetadataProvider` override does not reach this one derivation. The **string** overload exists
for the caller with no type in scope (one kit refusing on another's row, a failure with no entity
behind it) and its argument is the concept KEY, not a name; `ProblemEntityStringTests` names
every such site and refuses a new one.

HTTP layer: `NSail.Messaging.WebApi.ErrorMiddleware` catches `BusinessException` and
returns JSON `Problem` responses; `NSail.Messaging.Http.HttpSender` deserializes `Problem`
from failed HTTP responses and throws `BusinessException`.

**A failed send is always a `Problem`**, in C# as in React ([react.md](react.md)): the server's
own when it sent one; `NetworkProblem.RequestFailed` carrying the status when a response came
and its body is empty, cut off mid-read or not the JSON it should be (a proxy's HTML page on a
200 included); and `NetworkProblem.NoResponse()` — `RequestFailed` with no status and the
`NoResponse` issue alone — when none came (the fetch rejected, the connection dropped, the
client's timeout ran out), retryable, with its own words. No transport, timeout or
deserialization exception leaves `HttpSender`, so a screen's `Runner` draws the failure by name
instead of logging it as a fault. A send cancelled by its caller's own token stays a
cancellation.

**Who is asking is read off `Accept`, and off nothing else.** A caller that ranks `text/html`
above `application/json` — a document navigation, and only that — gets the error page instead
of the payload, rendered by whatever registered `IProblemDocumentProvider`; every other caller
gets the JSON, byte for byte. The one exception is not a preference at all: a page that cannot
be *drawn* falls back to the JSON too, because the alternative is the renderer's own failure
masking the exception the page exists to report (baseservices.md). `HttpRequestMessageBuilder` sets no `Accept`, so the generated
client asks with `*/*` and lands on the JSON arm: **the default where the preference is not
explicit is the machine's answer.** See [baseservices.md](baseservices.md).

---

## Serialization

`JsonOptions.Wire` is the JSON shape of every NSail wire payload — web defaults plus
enums as names, and `long`, `ulong` and `decimal` as strings: a JavaScript reader parses a
JSON number as a double and drops digits past 2^53 or about 15 (react.md). Reading accepts a
number too, so a client that still writes one keeps working; a text that does not parse is
a `JsonException`, so the endpoint answers it `400` like any malformed body. The generated
HTTP client serializes with it directly; a host owns its own options instance and copies
`JsonOptions.Converters` instead. Nothing else should construct `JsonSerializerOptions` for
message traffic — and a vendor's API is not message traffic: its client keeps its own
options, or its numbers go out as strings.

`WireSchema.For(type)` renders that contract as a JSON Schema for whoever authors a body
from outside C# — a pack step, a tool call composed off the `MessageRegistry`
(messaging.md, Naming a message). It speaks the wire (enum names, wire casing) and lists as
`required` what a send would reject when absent: the C# `required` modifier and
`[Required]` alike, since every send validates the message's DataAnnotations. It describes
a well-formed body, not the reader's tolerance: an `int` is `integer`, never the
`["string", "integer"]` the lenient read admits, and `long`, `ulong` and `decimal` are
`string`. `MessageSchemaTests` (enforced in the products' repository) renders every registered message's schema;
the Stack's own messages are swept by
`test/Stack/Messaging/NSail.Messaging.Declarations.Tests/MessageSchemaTests.cs`.

---

## Paging

`DataPage<T>` — page of items with total count. Use for list/query results. Table
components may raise query events that map to paging parameters.

`PagedMessage` — what a message ASKING for one declares: `PageIndex`/`PageSize` and their
bounds, once, for every list in the tree (`public class ListProducts : PagedMessage,
IMessage<DataPage<ProductRow>>`). `PageSize = 0` means "the caller did not choose" and the
seam reads `DefaultPageSize`; `MaxPageSize` is where a page stops being a page and
becomes an export; `MaxPageIndex` keeps `PageIndex * PageSize` inside an int for the
`Skip(PageIndex * PageSize)` the seam computes.

`PagedMessage.KnownTotal` is the total the client already holds for the same filter. A grid
sends it with every page after the first and drops it on any reload, filter or search change;
the handler never reads it — see Paged lists in [data.md](data.md).

---

## NSail.BclExtensions

Low-level BCL helpers (`DelegateDisposable` — used by `Mediator.Subscribe` for cleanup;
other small extensions). Keep this project minimal. Do not add domain types here.

---

## NSail.Configuration

Host configuration helpers:

- `ConfigurationExtensions.Load<T>()` — bind + DataAnnotations validation; throws at startup if `[Required]` (or other annotations) fail. The section name is derived, never written: `typeof(T).Name` minus a trailing `Options` — `Load<OpticalOptions>()` reads section `"Optical"`; a type with no `Options` suffix reads a section named after its own name. The explicit-string overload (`Load<T>(section)`) stays for genuine mismatches

App and kit options types (e.g. `OpticalOptions`, `IamOptions`) live in their own assemblies — not here.

---

## Rules

- Domain models belong in Kit/App Sdk projects, not in `NSail.Types`
- `NSail.Types` is for cross-cutting primitives only
- Do not create DTOs in Types unless they are truly shared infrastructure
- Problems are the standard error path — do not invent parallel exception hierarchies
