# Surface seams (Stack-internal)

How the surface machinery is wired: what a host translates, how the hosts stack, what a
component announces, and the seams a Stack component is allowed to ride.

**A page needs none of this.** The page-facing rules — open with a `Target`, close with
`Surface.Close()`, declare the size you need, read the query with `GetQuery` — live in
[intentional-ui.md](../intentional-ui.md). Read this page when you are building or changing a
Stack component that touches the surface. The record is
[intentional-ui-cases-surfaces.md](../intentional-ui-cases-surfaces.md); a rule marked *(cases)*
has its story there.

---

## The base chain

`NsPage` → `NsPartial` → `NsComponent` → `ComponentBase`.

- `NsComponent`: async and surface plumbing (`Runner`, `CancellationToken`,
  `Using(IDisposable)`).
- `NsPartial`: application services (`Mediator`, `Dialogs`, `Strings`, `Metadata`, `Routes`) and
  helpers (`Translate`, `Subscribe`, `GetUrl`, `Confirm`, `ConfirmSend`) — the base for kit
  components that are a *piece* of a page.
- `NsPage`: routed-page wiring (`[Authorize]`, `NavigationManager`, surface reset, `Navigate`), and
  the one that listens to its surface's problems (*Who answers a problem*).
- `NsPickerBase`: the other branch off `NsPartial` — a kit control that stands where a field
  stands (`*Lookup`, a hand-rolled `*Select`) and answers to the form's writability the way a
  field does ([fields.md](fields.md)).
- `NsActBase`: the branch off `NsComponent` everything that draws a way IN takes, and the one
  place the form's writability cascade is named for that chain (`NsAction`, `NsActionToolbar`,
  and `NsCollectionBase` under it) — an act under a form that refuses writes is withheld unless
  its own `ActionItem` declares it writes nothing ([actions.md](actions.md)).
- `NsCollectionBase`: `NsActBase`'s own branch, taken by the Stack's collection chrome
  (`NsTable`, `NsListEditor`) — the hosts that draw a way IN to a collection and therefore
  answer that word once, for every way in drawn through their own chrome
  ([hosts.md](hosts.md)).

**`OnCreatedAsync` runs through a `Runner` of the load's own**, so a read that throws there is a
reported `Problem` and never an exception the layout's `NsErrorBoundary` turns into the
app-wide splash. Of its *own*, not the page's: the page's `Runner` is what every click runs on,
and a `Run` that starts while another is in flight throws — a load that held it would fault the
first click landing on a slow backend, which is the splash again. That is the *floor*, not the
answer: what it buys is a toast, which fades and carries no retry. A page whose content is
worth a failure surface of its own declares one — `NsLoad`, [hosts.md](hosts.md). In the
prerender it runs up to its first `Send` and no further, a region's read like any other
([hosts.md](hosts.md), *NsLoad*): what a page needs to draw is set before that send.

**A `Runner` whose component has ended runs nothing**, and says nothing. The component's own
disposal cancels what it had in flight, and an act in flight routinely keeps going for a line
past that — a save's refetch, after the refusal that tore the page out from under it. A `Run`
asked for there gets the same answer a cancelled one gets: no act, no `Problem`, because there
is no screen left to put either on. So does a run whose component ends while it starts: going
running and entering the surface call back into the component synchronously, and either can end
it before the act is called. Thrown instead, it escapes the continuation into
`NsErrorBoundary` and the person reads an error page about a screen that is already gone.

What was already in flight is another matter: an act its component's end cancelled says nothing,
and one that ran on and came back refused is reported like any other, because the person asked for
it and has to know it did not happen.

**Who answers a problem.** A problem a `Runner` reports is offered in this order, and whoever
answers sets `Handled`, which ends it:

1. The component that raised it: its own drawing (a form, an open row, an `NsLoad`), then its
   `OnProblem`.
2. Whoever listens to its surface (`SurfaceContext.OnProblem`). `NsPage` does, and its
   `OnProblemReported` is the page's own word.
3. The form holding the act that raised it ([forms.md](forms.md), *Placing a refusal*).
4. The error toast (`ProblemManager`), with the refusal's reason or, for a failure nobody foresaw,
   the generic "Something went wrong".

**The last two need no page.** The surface answers with them itself when nobody listens to it — a
component opened with `DialogManager.Open`, a menu row on the root surface, a dialog already closed
— and a component that stands on no surface goes straight to the toast. So no host has to catch a
refusal to keep it from being lost; one that catches does it to answer where the person is looking.
**A listener takes the surface's whole answer on itself**: the surface adds nothing after it, so one
that is not a page says every problem it hears.

**A run that throws anything but a refusal is logged at Error with its exception**, under the
category `NSail.Components.Runner` and naming the component it ran for — the server log on an
interactive circuit, and on WebAssembly the browser console and, through the browser's error report,
the server's telemetry ([baseservices.md](../baseservices.md#telemetry)). The person reads only the generic
"Something went wrong", so the log is the one place the cause survives: a submit that reloads
its own form earns `InvalidOperationException: Runner is already running.` there, and nowhere on
screen. A `BusinessException` is drawn by name and logs nothing at Error — a send no response
answered included, which `HttpSender` fails as `RequestFailed` ([types.md](../types.md)) — and neither does a run
cancelled by its own token or one asked after its component ended. A `Runner` built by hand
takes an `ILogger<Runner>` as its second argument (the `RunLog` an `NsComponent` or an async
field is injected with); one built without it logs nothing. A component that catches its own
act's failure and reports `SystemProblem.Unhandled()` itself — `NsTable`'s export — logs the
exception through that same `RunLog` before it reports, since the `Runner`'s catch never sees it.
A failure that holds no cause logs nothing: an export page that answered nothing was either
logged by the `Runner` that read it or cut short by the component ending.

---

## Opening and matching

`NsSurface` renders the route carried in its `?<name>=<route>` query parameter, resolved through
`RouteTable.Match`. The three ways in, all equivalent:

```razor
<NsLink Href="@(GetUrl<UpdatePartyPage>(new { id = row.Id }))" Target="@Surfaces.Aside">
Surface.Open(Surfaces.Aside, route)
Surface.Open<UpdatePartyPage>(Surfaces.Aside, new { Id = id })
```

**Every one of them lands in browser history through `SurfaceContext.Follow`, which is the only
door.** Four transitions, and the caller influences one:

- **closed → open** (the name's key absent, now present) **pushes** — a surface is a place, so
  Back closes it — unless the opener passes `NoHistory`, which replaces. `NoHistory` is a
  parameter on **`NsLink`** and is set inside the two Stack components that compose the satellite
  create — `NsAutocomplete`'s inline create entry and `NsNoOptions`'s empty-picker door — and
  nowhere else; `NsPageLink` does not forward it and no lookup wrapper sees it. It also marks the
  open a **satellite** (`SurfaceHistory.IsSatellite`): its save closes it and carries nothing.
- **open → open** (a link pointing an already-open name at another route) **always replaces.** No
  flag changes it, or a back-stack would grow by one per click inside one open surface.
- **open → closed** (`Close()`: the X, Escape, the backdrop, a successful save with nothing to
  carry) **pops** the entry the matching open pushed, and **replaces** when it pushed none. A save
  whose create page navigated (`CloseFinished`) **replaces** the overlay's entry with that
  destination instead — never popping — unless the open was a satellite, another overlay stands
  under it, or the page below has unsaved work: then it is `Close()`.
- **a same-page link** (same path, no surface addressed — only `#slug` or the page's own query
  differs, the surface keys set aside) **pushes**: a section of a document, or a door on one tab
  to its sibling (`?tab=`), is a place the reader came from, so Back returns them to the one
  before it. The question is asked of the **destination**, not of the context — a link that
  addresses an open surface is a move inside one place and replaces, like every other move in
  there, which is what keeps one X enough to close it. Asking `IsMain` instead would push for a
  link rendered on main that points at an already-open aside. The manual's sections
  ([guide.md](guide.md), Anchors) and the tab doors (`NsTabs BindQuery`, [hosts.md](hosts.md))
  are its readers.

**A page marked `[ExcludeFromInteractiveRouting]` keeps its URL.** The server alone serves it, so
`RouteTable.Match` and the interactive router never see it; `GetUrl` and `GetLink` still resolve
it, so a link can point at it. What the link does follows the address `GetHref` produces: the
rooted one (`Surfaces.Blank`, `Surfaces.Main`, a null target on main) reaches the page by a full
document load, which the server serves; the surface-query one (`Aside`, `Modal`, `Auto`, a null
target inside an overlay) matches nothing, and `NsSurface` draws nothing, silently. `Blank` is
the one that keeps the session's open surfaces; `Main` replaces the document.

**Which open pushed is `SurfaceHistory`'s** — it also holds which open is a satellite (sealed on
any open a `NoHistory` link makes, cleared when the surface closes) and a seam to the main page's
unsaved state (`PageChanges`), the two a save's carried navigation asks. A scoped service,
registered beside `RootSurface` in `AddRouteTable` and handed to every `SurfaceContext`. It cannot
be a field on the context: the open is written by the surface UNDERNEATH, and the overlay's own
context is keyed by the route inside it (`NsSurface`) and rebuilt whenever that route moves, so
the object that opens and the one that closes are never the same. **That store starting empty IS
the deep-link and reload fallback** — nothing recorded, so the close rewrites the address and Back
never leaves the app; there is no separate detector and none is needed.

**The destination surface is named by the caller, never diffed out of the address.** `Follow`
takes the `Target` its href was resolved against (`GetHref`), because a query key appearing on the
same path is not enough to say a surface opened — a filter or a tab written by a link reads
identically. `Surfaces.Auto` is resolved through the same escalation `GetHref` uses, so an
aside→modal escalation is a closed→open on `modal` and pushes.

**The pop is `history.back` over JS interop, and it stays guarded.** Blazor restores the history
position before it asks the location-changing handlers and leaves it restored if one refuses
(`blazor.web.js`, `onBrowserInitiatedPopState`), so the `NavigationLock` the surface owns protests
over a dirty form exactly as it does when the close is a navigation. `Departs()` reads the address
it is handed and nothing about stacking, so it is unchanged by any of this.

**One gesture spends one entry**, so `Close()` suppresses a second pop while the first is in
flight — `history.back` is a round trip (interop, popstate, circuit, the handlers, unmount) and
the X, Escape and the backdrop are three un-debounced handlers on the same surface, so a
double-click spending two entries would land one screen past the one the surface was opened from.
`SurfaceHistory` cannot answer that: it describes the browser's stack rather than the gesture, and
is deliberately never cleared on close so a surface returned to by Forward still pops. **The
suppression ends with the gesture, whichever way it ends** — `LocationChanged` for a pop that
committed, and `NsSurfaceContext`'s own guard for one it refused, which raises nothing. A latch
released by neither would trade the over-pop for a dead X: a refused pop leaves the surface open,
and it has to stay closable.

**One surface per name.** `?<name>=` carries one route, so a name IS a surface: pointing a name
that is already rendering at another route replaces what it holds — legal navigation, and
guarded rather than silent (below, *The form seam*). **A second simultaneous modal is therefore
a second surface the LAYOUT declares**, with a name of its own, never something a link can ask
for: `Surfaces.Auto` reaching the Chain's last rung self-targets and replaces (`Escalated()`).
The mechanics such a stack would need — its own rung in the Chain, its own chrome, a `Close()`
that restores what the key held instead of removing it — **wait for the first layout that
declares one**; none of it is built ahead of that layout.

---

## The query seam

Query values come from the surface, never from `[SupplyParameterFromQuery]` — a page in a named
surface is not routed by the browser's query. `NsPage.GetQuery<T>("Name")` delegates to
`SurfaceContext`; the raw forms are `TryGetQuery` and `GetQueryValues`. **Conversion is
invariant** and covers nullables, enums and arrays; an absent or unreadable value is the
default, never a throw. **Nothing is cached** (cases).

Writing goes back through the same door, `SetQuery("Name", value)`: onto the route the page is
*routed by*, always **replacing** the history entry — a tab or a filter the user switches is a
view of the place they are at, not a place Back owes them. A *link* that names another tab is a
door, and pushes (the same-page link above). Null removes the key; on a dialog it is a documented
no-op.

**A component may ride this seam, and exactly one does: `NsTabs BindQuery`.** The shape to copy
if another earns it: opt-in from the call site, a fixed key rather than one derived per
instance, an invariant name the caller declares, both ends through the surface, and the read
answered again on every `LocationChanged` — a same-page navigation remounts nothing, so a rider
that reads only while it renders misses it.

---

## The size seam

`SurfaceContext.Size` carries an axis-agnostic token (`NsSize`, default `Md`) and **each host
translates it** — `NsContainer` to a max-width, `NsDrawer` to a pixel width, `NsDialog` to a
**fixed width and height**, both read against the viewport and never against the content (hence
`Size`, not `Width`). That is what makes the same page render at a consistent size as main
content or inside a surface. A dialog's top step, `Xxl`, has no fixed box: it is the viewport less
a 16px margin on every side, the room a dialog with a lot to show needs while it still reads as a
dialog over the page. Below MudBlazor's own `sm` breakpoint a dialog is full screen,
square-cornered — the same mobile degradation the aside already has below its docking breakpoint.
`Surface?.SetFloating(true)` overlays with a backdrop even where the layout would dock (cases).

**A dialog does not scroll its own content.** The frame is a box of known, still size; the
overflow it cannot avoid is the hosted page's own to solve, wrapped in the same `NsPanel` it
already needs for the main and aside surfaces. `.ns-dialog` clips (`overflow: hidden`) rather
than scrolling — a page that forgets to wrap itself gets a clip, not content painted over the
backdrop (cases).

- **`Xl` in the drawer means as wide as the surface may be — never full-bleed**: the nav gutter
  stays, the URL stays `?aside=`, the X still returns to the list.
- **No aside covers the nav gutter on desktop.** One rule in `ns-mud.css` on `.ns-drawer`, for
  every size. Below the nav's docking breakpoint the aside takes the viewport: the mobile
  degradation, and it is allowed.
- **Drawer behavior** is the app layout's decision: `<NsDrawer Mode="NsDrawerMode.Docked">`
  docks beside the content on wide screens and overlays on small; `Overlay` (default) always
  overlays. Backdrop click / escape close via `Surface.Close()` — the URL stays in sync.
- **Because the default surface outlives navigation, `NsPage` resets `Size`/`Floating` to
  defaults on every page load before `OnCreated`.** The hosts' own `MaxWidth`/`Size` parameters
  apply only when there is no surface cascade.

---

## The stacking seam

**Surfaces stack against the shell's chrome, never through it**, ranked on MudBlazor's own
tiers. **A docked surface renders at the vendor's drawer tier**, beside the page like the nav
drawer — full height in a layout with no header, clipped under the header in one that mounts
it (`NsDrawer` reads `NsLayoutState.HasHeader`). **A floating surface renders OVER everything**:
a modal covers the viewport and its backdrop dims *everything* underneath — nav gutter, an aside
standing open beside it, the page. **Nothing is scoped to the content region.**
`SurfaceContext.ZIndex` is the ladder for the floating half only, so a docked host must not read
it. Below the docking breakpoint the aside is a sheet ranked against the vendor's app-bar tier,
over the backdrop MudBlazor paints for it — the mobile degradation, not a leak (cases).

---

## The announce seam

On the main surface the page's title bar draws its own row and announces it. `NsTitleBar` — and
`NsPageHeader`, which composes it — decides by where it lives: on main (`Surface.IsMain`) it draws
the hamburger, the glyph/spinner slot, the title and the utilities, with no X and no brand
(the drawer's alone, navigation.md), and announces its title, its derived glyph and its utility-actions
fragment to its surface (`SurfaceContext.Announce`). **Pages are unchanged** — the component
decides by where it lives.

**An overlay's chrome is the SHELL's, and it stands from the first frame.** `NsDrawer` and
`NsDialog` draw the row themselves (`NsSurfaceChrome`) and cascade `SurfaceChrome` around
everything they host, so the page's own title bar announces there and draws nothing: a page's row
is declared inside its `NsForm`, which renders neither of its branches until its first read
answers, and a row that waited for the read left a deep link into an overlay a blank box with no
way out for the length of it. **The name is derived before the page renders** — the host hands the
routed type over (`NsSurface` → `SurfaceContext.PageType`) and the row resolves that type's own
`{Area}.{Type}.Title`, which is the key a page's bar passes anyway (`NsPartial.GetTitle`), so
nothing swaps under the reader; the announcement replaces it for a page that refines its name
from what it read. **While the read runs the content area is empty and the row's one icon slot
holds the spinner** (`Surface.HasWork`) — no skeleton and no fourth `NsLoad` state. A failed read
draws its refusal where the fields would have been, under that same row, with a Retry where a
second try can pass ([hosts.md](hosts.md#nsload)).

**The hosted form's word reaches that row, because the row stands outside its cascade.** What
`NsForm` cascades as `ParentDisabled` travels up through the surface (`SurfaceContext.FormRefuses`)
and is re-provided around the hoisted row under the same name, so the X and the utilities beside
it grey with the footer's Cancelar for the length of a save — one way out of a surface agreeing
with the other. It is `NsDialogExit`'s seam, whose second face (the vendor's own Escape key) only
a dialog host holds.

**A hosted close asks before it throws an edit away.** It is no navigation, so the surface's
`NavigationLock` never hears it: `Close()` on a hosted surface asks the question the lock asks
(`NsSurfaceContext` hands it over) whenever `HasUnansweredChanges`, and calls the host's close on
a yes. One gesture asks once, and the latch ends with the answer, so a declined close leaves the X
live — the constraint a refused pop has above. The vendor's Escape closes the instance without
reaching `Close()`, so while the surface holds changes the dialog withdraws it and answers the key
itself (`NsCloseOnEscape` around the title row and the content), and hands it back once nothing
is left to ask about. The house's handler hears the key only with focus inside one of those two
wrappers — the vendor's interceptor holds the whole dialog — which an edit always leaves it in;
with focus on the dialog's own box Escape does nothing, and the X still asks.

A host whose chrome is its own draws no `SurfaceChrome`: the hosted dialog (`NsOpenDialog`,
`NsDialogExit`) is not routed, nothing deep-links into it mid-read, and the page inside it keeps
drawing its own row with its own X — which is what a bar standing outside a shell does too. Its
title row is the opener's, so its glyph is too: `OpenDialog` (`DialogManager.Open`) takes an
`icon`, drawn before the title in the title icon slot a page's bar uses (styling.md,
`.ns-title-icon-slot`); a dialog opened with none draws no slot.

**The surface's own row is the first one it rendered, and three things ride that claim**
(`SurfaceContext.ClaimsRow`, handed back by `ReleaseRow` from `Dispose`): the hamburger, so a
screen shows it once however many title rows it draws; which row goes quiet where the shell
drew the chrome — a panel that is a section of the screen keeps the row it declared; and, on the
main surface, which row names the screen with a top-level heading, where a navigation's arrival
hands the cursor when the screen marks no field of its own (focus.md). The claim is
handed back because the main surface outlives every page on it and one left standing would be a
phone with no way to the drawer on every screen after. **A panel that is a section of the screen
rather than its subject is named with a heading, not a second title row** — `<NsText As="Title">`
in the panel's `Header` (`PasswordPage`'s Segundo factor, `PendingReceiptCard`): the title row
carries the screen's own name, and a screen has one name. **A panel's header slot pays the
panel's gap only while something is in it** (`.ns-panel-header:empty`, ns-mud.css): the header a
hoisted row left behind renders empty, and an empty box above the fields is geometry nothing
accounts for.

**A second claim rides the same surface, for the seat a list's Exportar is drawn in**
(`SurfaceContext.ClaimsExport`, handed back by `ReleaseExport` from `Dispose`): first header
wins, asked from its own render, and the rule for what goes in that seat — which grid hands its
trigger up, which keeps its own, and why the announcement carries the grid's export rather than
its trigger alone (`SurfaceExport`, which is also how something that is not chrome at all asks
that list for its file) — is [exporting.md](../exporting.md). It is handed back for the row
claim's reason and it is handed back **out loud**: a surface that outlives its pages
initializes the arriving header before it disposes the leaving one, so the render after the
release is the only moment either side of the seat can be told the slot moved, and taking a free
slot says so for the same reason. Both halves ride `ExportChanged`.

**Chrome that reads the announcement must subscribe to it.** The surface cascade is `IsFixed`
and `Announce` raises `AnnouncementChanged` alone — never `StateChanged`, which is a separate
event for a reason (cases). So a component whose markup reads `Surface.Title` — an overlay's own
row (`NsSurfaceChrome`), the tab (`NsDocumentTitle`, on the main surface), and `NsAppBar` for a host that mounts one, which no layout does; the
drawer's header shows the brand unconditionally and reads no announcement at all — hooks
`AnnouncementChanged` in `OnInitialized` and unhooks it in `Dispose`. Without that hook nothing redraws it when the arriving page announces: it keeps
drawing the departed page's name until something unrelated re-renders the layout, which on a
docked desktop is nothing at all. **Both sides of the export seat are such chrome** and both hook
`ExportChanged`: `NsPageHeader` for the trigger it draws, `NsTable` for the one question its own
bar asks of the surface (whether a header holds the seat).

**And it redraws only for the part of the state its own render reads.** A surface announces
several times for one gesture — a save in an overlay announces three — and a host that redraws for
all of them spends the whole hosted tree, chrome, page and fields, emitting what is already on
screen. So `NsSurfaceContext` redraws for `HasChanges` alone, the only thing its own markup reads
(the `NavigationLock`), and `NsDrawer` for the width its size translates to and whether it docks —
its container refresh narrower still, for the dock alone, which is the half of that geometry the
vendor does not announce by itself: that container is the LAYOUT, and poking it reaches the nav,
the bar and the page the overlay is standing over. `NsTable` compares against what its last pass
drew, and must: it raises `ExportChanged` itself, from its own render body, so a redraw for the
whole event is a loop rather than merely a waste. The gate is the COUNT and never a
duration: `SubmitRenderPassTests`, in the shipped composition, for the reason in
judgment.md (nsail: `plugins/nsail-crew/doctrine/judgment.md`) 3 — the CI box swings several-fold on identical work.

**A page's heading may be two lines, and the second is `Subtitle`** — a fragment `NsPageHeader`
draws on a row of its own between the title row and the toolbar, for **what the screen's subject
is called besides its name, and the standing that names it**: the road and the address under the
contact a thread is with, and who holds the ticket and where it stands (`TicketPage`) — standing
reads there as text rather than off the label of the control that changes it. It is not
`Caption`, which rides the title row's far edge where the utilities are, and it is not announced: the name is what chrome may borrow, and a second line
is the page's own.

**The toolbar's left side is the search zone or `Lead`, and they are different slots.** `Search`
takes over the search zone and wears its width (`.ns-toolbar-search`, a comfortable 22rem that
shrinks, and the whole row below the phone breakpoint — where it is alone on its line and a
comfort width would leave the rest of that line to the row's spacer) — free text, or the scope
selector a list is read through. `Lead` is for a control over what the screen is **showing**
rather than over what it lists (an `NsSegmentedControl` between its views, [hosts.md](hosts.md)),
and it stands before the search zone at its own width, so a screen that wants both keeps both — on
a phone the search takes a line of its own, so a header carrying both reads as three stacked
lines: `Lead`, the search, the acts. A control that governs the subject *beside the acts on it* is
neither: it rides `Actions`, at the row's right edge with them (no header in the tree carries such
a control today). **The right side has one more seat, and no
page fills it by hand**: the export trigger a list hands up, between the spacer and `Actions` so
Exportar never competes with Nuevo for the row's room — or, when it is all the toolbar would
hold, in the title row ahead of the `?` with no toolbar row ([exporting.md](../exporting.md)). A page
that names `Search` for something nobody searches with reads false at the call site and is sized
by a box it is not; a field laid out by hand in any of these slots takes `ns-field-slot`
([styling.md](styling.md)).

**A list binds `SearchText` for the box and `SearchCommitted` for its Enter, and owns no key
state of its own.** `SearchText`/`SearchTextChanged` is the reactive filter — the header renders
the box and debounces it — and `SearchCommitted` carries the term a deliberate Enter ended, that
key only: never a blur, and never the keystrokes the debounce already answers
(`NsSearchField.OnEnterCommit`, [fields.md](fields.md)). It is what a page that ACTS on a
committed term hangs on — a reader's burst opening the one record its number names — and it
exists because the alternatives both cost something the page may not spend: `Search` takes over
the zone and the filter toggle goes with it (the toggle draws only while `Search` is null), and a
keydown hung on a wrapper around the header hears every Enter in it, the filter's and `Nuevo`'s
included, which no flag on the page can tell from the box's own.

---

## The form seam

The surface owns the `NavigationLock`; `NsForm` is what tells it there is something to guard,
and what closes it when a submit succeeds. Both ends of that contract — tracking, closing,
placing a refusal — are [forms.md](forms.md).

**The seam carries one more word, for chrome the form's cascade cannot reach.** `NsForm` also
reports what it refuses (`FormRefuses`, and `FormRunning` for its narrower half), because a
dialog's header X is drawn above the hosted component in the vendor's own tree and no cascade of
that form gets there — the state travels up here and back down
([actions.md](actions.md)). **One form answers per surface, the first to report**, and
its own `Retire` hands the answer back. A reader of it subscribes to `RefusalChanged` — a third
event beside `StateChanged` and `AnnouncementChanged`, for the same reason the index has its own:
mutating a surface redraws nothing by itself, and the readers of one word have nothing to redraw
when another moves. **Its own event is what keeps a save from announcing twice.** `NsForm` reports
this one from the after-render of the pass that decided it, and a save starting is already on
`StateChanged` as `HasWork` for everything that draws a spinner — so on `StateChanged` it would
redraw the page, the chrome and the submit for a state change already announced, from a render
provoked by a render (`SubmitRenderPassTests`).
