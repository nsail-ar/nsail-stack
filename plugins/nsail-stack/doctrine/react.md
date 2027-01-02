# React clients

How an NSail host ships a React client instead of (or beside) a Blazor one, and keeps the
Stack's promise that the API is declared once. The example is the Stack's Sample
(sample.md (`src/Stack/Sample/docs/sample.md`, in the Stack's own repository)), whose host serves a Blazor and a React client over one API; this page is the mechanism.

---

## Why React

React is the Stack's client for **public sites**; Blazor stays the client for the
back office. A public page cannot open behind a loading bar — a visitor leaves before a
runtime downloads — and it needs what an ERP never asks for: showcase pieces (a carousel,
a hero, a gallery) beside forms that talk to the Sdk, and sometimes a cart. A cart is domain —
a kit's, never the Stack's; the Stack owns the pieces and the contract.

**The pieces wrap a vendor, as the Blazor ones do.** `@nsail/ui` is to MUI what
`NSail.Components.Mud` is to MudBlazor: the same `Ns*` names, the vendor behind them, and the
look an install picked arriving as a `Brand`. A family of hand-made CSS would be a second
toolkit to keep accessible, keyboard-complete and themed; MUI already is one, so the Stack's
work is the contract underneath and the mapping on top.

---

## The contract is still the Sdk

The browser speaks to the host through **`sdk.ts`, which the Sdk writes on every build of
its own**, through `NSail.TypeScriptGenerator` (`src/Stack/Generation/`). Nothing on the
TypeScript side declares a route, a binding, a bound or a label key: a route string, a
query name or a `maxLength` typed in a `.tsx` is a second copy of the message, and the
generator exists so there is none.

For every `[Http]` message the file carries two declarations under one name — TypeScript
keeps types and values apart, so they coexist:

```ts
export interface CreateContact { id: string; name: string; email?: string | null; … }
export const CreateContact = defineMessage<CreateContact, void>({ method: "POST", path: "api/sample/contacts", fields: { … } });

await mediator.send(CreateContact, { id, name });   // reads like the C# send
```

- **The interface is the request.** A member is mandatory only when the message cannot do
  without it — `required`, `[Required]`, or a route token; every other member is optional,
  because absent means "keep the message's own default" (generation.md, The message owns
  its defaults). A nullable member is `| null`.
- **Exact numbers are strings.** `long`, `ulong` and `decimal` are `string` in the request and
  the result, with kind `bigint` (the integers) or `decimal`: a JSON number is a double in
  the browser and rounds past 2^53 or about 15 digits. `JsonOptions.Wire` writes them as
  strings and reads either form, so a client still writing numbers works. `int`, `double`
  and `float` stay `number`. A form field for them holds the typed text, never a `Number`;
  emptied, the member is absent, as a number's is. It refuses `InvalidFormat` a text the
  server's invariant parse would not read (`1234,56`); a value past the type's range passes
  it and is the server's `400`. A table aligns them right like any figure.
- **The descriptor is what the runtime reads**: per member its wire kind, its localization
  key (`MetadataProvider.KeyFor`, so `Sample.CreateContact.Name` is the key Blazor would
  use), its binding (HttpModelFactory's rules, rule for rule) and the message's
  DataAnnotations (`required`, `maxLength`, `minLength`, `min`/`max`, `format`, `pattern`;
  the client compiles each pattern once, with the `u` flag, retries without it only when
  the pattern has no `\p{}`, `\P{}` or `\u{}`, and leaves one JavaScript still refuses to
  the server).
  An attribute is read by constructing it from the arguments the source wrote, so a Stack
  subclass that fixes its own bound (`[SearchTerm]`) answers that bound. A rule that names
  its own code (`ICodedValidation`), one the tool cannot construct (a kit's own
  attribute), or a `[RegularExpression]` using a .NET-only construct (`(?i)`, `\A`, atomic
  groups, class subtraction; the build warns `NSTS002`), is listed in `serverRules` and
  left to the server: drawing it locally under
  the BCL rule it may subclass would show a sentence the server never answers.
- **Models and enums travel too.** Every type a message reaches is emitted: a model as an
  interface plus a `defineModel` descriptor (keys and kinds for a table header and a cell),
  a generic definition (`DataPage<T>`) as a generic interface, an enum as a union of its
  names (the wire's shape, generation.md) plus a `defineEnum` with its key. An enum with
  no members is `never`; a `[Flags]` enum is `string` (the wire writes the names joined) and
  its fields carry kind `string`, so `display()` shows the combination as it came. `Uri` and
  `Version` are `string`; `JsonElement`, `JsonNode` and kin are `unknown`, since the wire
  writes them as free JSON; `BigInteger`, `Int128` and `UInt128` are `unknown` too, since no
  converter in `JsonOptions` pins them as text and a JSON number that wide loses digits in a
  `number`. A property renamed with `[JsonPropertyName]` keeps that name in the body, quoted
  when it is not an identifier; in a route, query or header member the name is the lowered
  property name, as the endpoint reads it.
- **One namespace.** Two reachable types sharing a simple name fail the build
  (`NSTS001`), as does a route token no member binds (NSG001's twin) — a generator that
  guessed would emit a client that compiles and calls the wrong thing.

### Where it comes from: the Sdk's own compile, read with the C# generator's model

The TypeScript client is the twin of the C# one. An Sdk that ships it imports the
generator's targets beside its `[Generated(Http.Clients)]` holder; after the Sdk compiles,
its own sources and references are handed to the tool, which rebuilds the compilation and
asks **`HttpModelFactory`** — the model the C# client is rendered from — which messages the
holder carries and where each member binds. So the two clients cannot disagree about a
message, a route or a binding; the tool adds only what C# never needed spelled out (wire
types, keys, client-side rules). No host is started and no assembly is loaded.

```xml
<PropertyGroup><TypeScriptOutput>../NSail.Sample.React/src/sdk.ts</TypeScriptOutput></PropertyGroup>
<Import Project="…/NSail.TypeScriptGenerator/NSail.TypeScriptGenerator.targets" />
```

An Sdk outside this repository takes the same generation from the package, which is a
build-time tool and nothing else: the published tool with every assembly it loads under
`tools/`, the target under `build/` (NuGet imports it), no `lib/` and no dependencies.

```xml
<PropertyGroup><TypeScriptOutput>../Acme.React/src/sdk.ts</TypeScriptOutput></PropertyGroup>
<PackageReference Include="NSail.TypeScriptGenerator" Version="…" PrivateAssets="all" />
```

One target serves both: `build/NSail.TypeScriptGenerator.targets` runs the tool from
`$(_TypeScriptTool)`, which the in-repo `.targets` points at the project's own build output
before importing it, and which otherwise defaults to the package's `tools/` folder.

- **A compile that does not resolve is refused** (`NSTS001`, naming the first errors),
  never read as an Sdk with no messages — an empty client that builds is a failure nobody
  sees until a page calls nothing. The one error ignored is `CS8795`: a `[Generated]`
  holder's body is the C# generators' output, which the sources handed over do not carry.
- **Keys follow `MetadataProvider`'s convention** (its own `Parse`/`Bind` over the declaring
  assembly's `[assembly: MetadataTemplate]`), so they match runtime keys exactly as long as
  no host overrides `MetadataProvider.Get` — the same compile-time asymmetry metadata.md
  accepts for `HttpClient` names.
- **The target is incremental** over the Sdk's sources, references, project file and the
  tool itself, and an unchanged `sdk.ts` is never rewritten, so a dev server is not
  reloaded by a build that changed no contract.

`sdk.ts` is gitignored, like every other generated file.

---

## The packages

One npm workspace at the repository root (`package.json` lists its members). The Stack's two
packages live in `src/Stack/React/`, split where the vendor starts — the line
`NSail.Components` / `NSail.Components.Mud` draws in C#:

| Package | Folder | Holds |
|---|---|---|
| `@nsail/stack` | `src/Stack/React/NSail.React.Stack` | Vendor-free: the descriptors, `Mediator.send`, `Problem`, the client half of `MessageValidator`, `Strings`, `Brand` with `brandScheme` (a scheme's checked picks and its derived ladder), and the hooks a page reads with (`useMediator`, `useStrings`, `useCatalog`, `useLoad`, `useForm`, `useSession`) |
| `@nsail/ui` | `src/Stack/React/NSail.React.Ui` | The `Ns*` components, drawn with MUI (`@mui/material` and Emotion are its dependencies, never a client's), and the theme a `Brand` lays |

**Only `@nsail/ui` imports the vendor.** A screen, a kit's or an app's package names no
`@mui/*` or `@emotion/*` module and no MUI type crosses the package's exports — the React twin of
"no vendor types in a public NSail API": a vendor change is then one package's, and a screen
reads the same whichever toolkit draws it. `package.test.ts` walks every workspace for an
import. The package ships no stylesheet and no `--ns-*` variable either: the pieces are
styled by the theme alone, so a client restyles them by its `Brand`, not by overriding CSS.

**The Brand is the C# one.** `Brand` is `NSail.Components.Brand` as the wire carries it; a
scheme names only the slots it picks and every other slot, or one that is not a hex, is that
scheme's default, as `Brand.Checked()` does. The surfaces and inks are derived from the chrome
by `BrandTone.Tint`'s own arithmetic. The defaults, the typeface catalog, `BrandTone`'s weights and
samples of that derivation live in `brand.json`, which `ReactBrandDefaultsTests` holds to the C# classes and
`brand.test.ts` holds the TypeScript derivation to. The theme maps it the way
`BrandMudTheme` does: the accent and its stored states, the ladder, each severity and the ink
read on it, the typeface on the heading ranks only, and `BuildElevations`' shadows with the scheme's
ring. The accent is a ground and never a word
([branding.md](ui/branding.md)): wherever the vendor would word or outline in it (a text or
outlined button, a chosen segment, a focused field's label and edge, a link) the theme hands it
`AccentInk` instead, the navigation entry the reader is on wears `AccentOnChrome` over the
rail's wash, and a state's word leans its severity into the scheme's ink by `ToneLean`; all three
are derived from the same picks as on the Blazor side and pinned by the same samples. The font
files are the client's to serve.

**Two ways in, one source.** Each package's `exports` answers the `@nsail/source` condition with
its `src/`, and everything else with `dist/`. This workspace asks for the condition
(`customConditions` in `tsconfig.base.json`, `resolve.conditions` in a client's Vite config), so
nothing here builds a package before using it; an app outside the repository gets `dist/` from
npm. `npm run build` writes `dist/` — `@nsail/stack`'s `build.mjs` also copies the Stack's own
catalog from `NSail.Components.Mud` into it, so the tarball needs nothing outside itself.
A release packs both at the NuGet version and attaches them to its page, and `publish.yml` puts
a version on npm once a product has released on it, by npm's Trusted Publishing; the checkout's
own `0.1.0` never reaches npm. A client that takes them from npm is not moved by the Stack's pin,
which moves the NuGet packages alone: after its `publish` job, `publish.yml` opens a story in the
monorepo when its Site has fallen behind (`.github/react-packages-behind.sh` says when).

A kit or app package imports both; nothing below `@nsail/ui` names a component.

**`Mediator.send(message, request)`** builds the request exactly as `HttpSender` does
(route tokens, query members with an unset filter left out and a collection repeated, body
members as JSON, header members as headers), and refuses an invalid request **before**
anything leaves, with `MessageValidator`'s own codes, sources and arguments — so the
sentence under a field is the same whether the browser or the server refused it. A failure
is always a `BusinessError` carrying a `Problem`: the server's own when it sent one,
`RequestFailed` with `NetworkProblem`'s issue codes when it did not — the contract `HttpSender`
keeps ([types.md](types.md)). A request is abandoned after
`SendOptions.timeout` (30 s by default; `0` abandons at once, `Infinity` is no limit), combined with the
caller's `signal`, whose abort stays an `AbortError`.

| Piece | Package | Does |
|---|---|---|
| `NsApp` | ui | `StackProvider` plus the catalog read before the first paint (`useCatalog`) (a regional `language` such as `es-AR` uses its base language's Stack strings), the theme from `brand` in the scheme `dark` names (unset wears `brand.defaultDark`, and with that unset the device's, as `NsTheme` does; no `brand` is the Stack's own) and the one confirmation surface |
| `Strings` | stack | `StringManager`'s resolution: a miss renders the key; `Problems.{Code}.{Source}` → `Problems.{Code}Between` (both `from` and `to` travel) → `Problems.{Code}` → the message; the `entity` argument is a key, `at` an ISO instant shown in the reader's zone and `dates` ISO dates shown in the language's padded short date, an invariant decimal with the language's separator |
| `useLoad` + `NsLoad` | stack + ui | A region owns its read (convert-to-nsload's contract): a spinner the first time, the last answer dimmed while it re-reads, a failure in place with a retry where a second try can pass (`isRetryable`) — never a toast |
| `useSession` + `NsSignedIn` | stack + ui | Who is signed in, read once for the client from its session message; a region that draws its content only once the session is read and signed in, and the failure of the read, with its retry, when it failed |
| `useForm` + `NsForm` + `NsField` | stack + ui | A form over one message, one send at a time (a call while one is in flight returns `false`), `saved` only while nothing changed since the send, `reset` clearing it unless `keepSaved` marks the re-read of what was just sent: `NsField name="…"` picks its input from the member's kind, its label from the member's key, its bounds from the message; refusals are checked as the user types and the server's land under the field they name; anything no field can show is drawn above the fields; `onReload` is offered only for a `Conflict` |
| `NsTable`, `NsPager`, `NsSearch`, `NsEnumSelect` | ui | A projection's rows with headers from keys and cells formatted by kind (`ungrouped` columns skip digit grouping), rows that open by click also open from the keyboard; a `DataPage`'s pager; a debounced search bound by its member; an enum pick whose options come from the descriptor |
| `NsPage`, `NsButton`, `useConfirm` | ui | A titled page; a button whose `text` is a key, never a sentence, wearing an optional `icon` (a node the client brings) before its word, which the progress replaces while it is busy, and an async `onPress` that tracks its own busy, ignores a second press and draws a throw under the button as `NsLoad` draws a failed read — an act that sends never `try/finally`s or `void`s its send; one native `<dialog>` for confirmations, worn in the theme rather than MUI's `Dialog` so the focus trap stays the browser's (a second `confirm()` resolves the first `false`, as does an unmount), opening on the act it offers and on the way out when `danger` says the act destroys ([ui/forms.md](ui/forms.md), *Focus on open*) |
| `NsNavMenu` | ui | The side navigation, in the brand's chrome: entries whose `text` is a key and whose `href` comes from the route table, the one the reader is on marked `aria-current`, a plain click handed to the client's router |
| `NsCard`, `NsToolbar` | ui | A section with an optional heading (`title`, `subtitle` keys), an `aside` and its `actions`; a row of controls that wraps instead of overflowing |
| `NsList`, `NsListItem` | ui | Rows of data in hand (a device, an address — never a sentence typed in a page), opening by `href` or `onClick`, from the keyboard too, with an `aside` at the row's end |
| `NsAlert`, `NsChip` | ui | A message that sits on the screen, its `text` a key, read out as it arrives only for an `error` or a `warning`; a state named by a key, its `severity` worn as an outline and as the fill when `solid` |
| `NsSelect` | ui | A pick inside an `NsForm` over options the page hands it, as `{ value, text }` pairs — the text is data in hand (a product's name), never a sentence typed in a page — drawn in `NsField`'s box, labelled by the member's key (or `label`), with an empty first option while the member is nullable or unset and its refusals under it; a pick over an enum is `NsField`'s own |
| `NsPasswordField` | ui | A string member typed masked in `NsField`'s box, labelled and bounded as `NsField` is, its refusals under it; a control at its end comes with the first character and shows and hides what was typed, named by `Components.NsPasswordField.Show` / `.Hide`; `autoComplete` is the screen's (`current-password` on a sign-in, `new-password` where one is set) — the strength bar and the stored mark are the Blazor twin's alone |
| `NsLink`, `NsIcon` | ui | A link whose `text` is a key, its `icon` a glyph beside the word, an anchor in every face (`inline`, or `NsButton`'s `default` and `primary`) so it is followed from the keyboard and a plain click goes to `onNavigate` (a modified one stays the browser's); an empty `href`, a scheme other than `http`, `https`, `mailto`, `tel` or `otpauth`, or one the browser reads as another host or scheme, draws it disabled with no `href`, as the Blazor twin does ([ui/actions.md](ui/actions.md)); a glyph is a path on the 960 grid drawn in the ink of what it names, or a mark — `{ viewBox, paths }` in the space it was drawn in (a brand's `0 0 24 24`), each path keeping its own fill |
| `NsRadioGroup`, `NsEmpty` | ui | A choice over an enum member of a form, every value in sight and one always the answer; a region that arrived empty, said by a key with the act that fills it (`NsTable`'s empty answer) — never a read that failed, which is `NsLoad`'s |

**The Stack's sentences are the Blazor catalog's.** `Strings` reads `Common.*`,
`Actions.*` and `Problems.*` from the very `strings*.json` that
`NSail.Components.Mud` embeds — imported, never copied, so one sentence lives in one file
whichever renderer draws it. The app's own catalog arrives from its host (the Sample's
`GetStrings`) and is merged over it, as an app's strings registered last win on the
server. Every label a component draws is a key; a literal sentence in a `.tsx` is the
same defect it is in Razor.

**Routes are a table.** The client declares each address once (`src/routes.ts`) and a link
asks it by name; a path literal in a screen is a defect, as in Razor.

---

## Sign-in

A client of a host that composes Iam declares two things, and the Stack carries no more of Iam
than that: the Stack names no kit's message.

```tsx
const mediator = new Mediator({ signIn: routes.signIn.href() });

<NsApp mediator={mediator} language={language} strings={strings} session={GetSession}>
```

- **The session is the host's cookie.** Every send leaves `credentials` at `same-origin`, so the
  HttpOnly cookie Iam issued travels to the host that served the page and no script reads it or
  holds a token in its place. A client whose API lives on another origin is not covered.
- **The session message** (`session`, on `NsApp` or `StackProvider`) is the client's own Sdk
  message that answers `NSail.Security.Session` — the house's is Iam's `GetSession`. It is read
  once for the whole client; `useSession()` answers it as a `Load`, and its `reload()` is how the
  client reports a sign-in or a sign-out it made. `NsSignedIn` draws its content only once the
  session is read and signed in — never while it is read, never from a read that failed — and
  `anonymous` when nobody is signed in. A failed read draws its failure alert in place, with a retry where a
  second try can pass.
- **The sign-in address** (`signIn`, on `Mediator`) is a route of the client's table, never a
  literal, and it is an address on the page's host: `location.assign` does not read the router's
  `basename`, so a sign-in page that is a route of a client served under a base is declared with
  that base on it. A send answered 401 turns the page to it with `location.assign`, carrying where the
  visitor was (path, query and fragment on the host) on `returnUrl` — the spelling of
  `SignInRoutes.ReturnUrlParameter`, which Iam's sign-in page honours — and still throws its
  refusal. It turns once per page however many sends answer 401 together, and carries nothing
  from the root or from the sign-in address itself, as `NsNotAuthorized` does: a second turn
  would write the sign-in page in as the way back.
- **The turn says why.** A 401 that meets a signed-in session is a credential the server refused,
  and the cookie went out with it, so the turn adds `SignInRoutes.StaleParameter` and the sign-in
  page draws its sentence ([permissions.md](permissions.md), the refusal says why). The client
  that declares `session` gets this: `StackProvider` reports each read to the `Mediator`
  (`reportSession`); one that declares none turns unmarked.
- **Only a 401 turns.** A 403 is a signed-in refusal: it stays a `BusinessError` drawn where the
  send was made, because turning it to sign-in would loop. A client that declares no `signIn`
  meets a 401 as any refusal.

---

## Building and serving

The Sdk's build writes `sdk.ts`; the host's build then — when the root `node_modules`
exists — runs the client's `npm run build` (`tsc --noEmit && vite build`) into a folder beside
the host, which is gitignored — never `wwwroot`, which a host that also serves Blazor gives to
that client's static assets. Without `node_modules` (a CI runner) the host still builds and its React address says
the client is missing; nothing else in the solution depends on the client. The host
serves the files under the client's own path and answers `index.html` for every other address under it, so the client
router owns the paths and an unknown message keeps its bare 404.

`npm test` and `npm run typecheck` at the root run every workspace's suite. Proof of the
generator: `NSail.TypeScriptGenerator.Tests`, which compiles fixture Sdks from source the
way the targets hand a real one over.

A spec sits beside the source it proves, and a **spec that renders a piece asks for a DOM in its
own docblock** (`// @vitest-environment happy-dom`, from the workspace's own devDependency) rather
than in the workspace's config: a pure spec stays pure and pays nothing for one. The DOM is
happy-dom because jsdom implements no `showModal()`, which the one confirmation surface is built
on, and `react`'s own `act` is the only door left to drive a render (`react-dom/test-utils` is
gone in 19).

---

## Not yet

- **Publish.** The client is built beside the host by `Build`, and nothing copies it into a publish yet; a `dotnet publish` that
  should carry it has to run after that build on a machine with the workspace installed.
- **Coded rules** are judged by the server only (above).
- **Public-site pieces.** The showcase pieces a public site needs (carousel, hero, gallery)
  and server-rendered pages are not there yet.
- **One SDK package per kit.** An Sdk writes one `sdk.ts` where it is told; a kit
  composed by several apps would publish `@nsail/{kit}-sdk` instead, and two such files
  each carrying a shared model (`DataPage<T>`) still declare it once apiece.
