# The navigation menu

How a kit offers menu entries, how an app decides what its drawer says, and what the menu
does with them. The offer-and-mount rule it opens with is one rule for two surfaces — a kit's
dashboard cards are mounted the same way, and the cards' own host is
[hosts.md](hosts.md).

What belongs where in the tree — entries ordered by frequency of use, domain groups first and
system groups last, a leaf that disappears when its page is denied — stays in
[intentional-ui.md](../intentional-ui.md). The record is in
[intentional-ui-cases-shell.md](../intentional-ui-cases-shell.md) under *Navigation menu*; a rule marked
*(cases)* has its story there.

---

## The model

**The kit offers, the app decides: a menu in `Add<Kit>Menu()`, a home's cards in
`Add<Kit>Dashboard()`, both apart from `Add<Kit>Components`.** One rule over the two surfaces a
kit reaches into an app's shell, written here once and pointed at from
[hosts.md](hosts.md) (`NsDashboard`) — composing a kit buys its screens, its strings and its
messages; where the app's own drawer and its own home open is the app's word, kit by kit and
never all-or-nothing.

`NavMenuItem` (`NSail.Components/Navigation/`) is a flat model — `Name`, `Icon` (a `Glyph`),
`PageType` (+ optional `Parameters`) **or** `Url` **or** `Command` (+ optional `Chord`) for
leaves, `Items` for groups, plus the four fields an override carries — `Weight`, `Parent`,
`Visible`, `Permission`; **no Razor**. `Url` is the leaf whose destination the route table
resolves nothing for, so it carries no `Parameters` and is never tracked as the active route
(below, "A leaf naming a `Url` instead of a page"); `Command` is the leaf that runs an act in
place (below, "A leaf running a `Command`"). A kit implements `INavMenuContributor` (async,
re-asked whenever the authentication state changes) and registers it in `Add<Kit>Menu()`.
`NavMenu` (same folder, scoped) asks the mounted contributors and merges in registration order;
`NsNavMenu` renders that tree and prefix matching drives the active highlight. The app layout
just places `<NsNavMenu />`.

- **The drawer is the frame's one gutter, and the app's map is not always alone in it.** Below
  the drawer's own breakpoint `NsNavMenu` also draws whatever the surface's page announced as its
  index (`SurfaceContext.AnnounceIndex`), above the map and never instead of it — that is where a
  screen whose rail cannot stand beside its content collapses to, exactly as the nav itself does.
  The guide is today's one such screen ([guide.md](guide.md)).
- **The drawer owns the brand.** `NsNavMenu.Brand` is the install's name and whatever rides under
  it, drawn in the drawer's header and nowhere else: the title row carries the toggle and the
  page's name. The fragment reads on two grounds: the rail's chrome (the brand's `Chrome`, which
  turns with the scheme — [branding.md](branding.md)) and the page's `Surface`; a mark drawn for
  one ground only is the product's to make readable on the other.
- **The drawer's header is one aligned block.** The logo, the search outline and the first
  entry's icon start on one left line; the search row's last control (the outline, or the app's
  `Tools` door when it draws one), the brand row's chip at its painted edge and the entries'
  highlight end on one right line, with the highlight inset from the drawer's edge rather than
  full-bleed. The gap from the brand row to the search box equals the gap from the box to the
  first entry, and a brand that fits on one line keeps the row at the height that centers it on
  the page's title row (that height is a floor: a wrapped name keeps the one-line row's space
  above its first line and below its last, and grows the row only by its extra lines). A chip on a
  line of its own ends the row: it starts where the name's last line ends, and the gap from its
  painted edge to the search box is that same gap. Nested
  entries, group rows, the page index, the divider, the no-match row, command entries and the
  session foot end on that same right line. The inset is the outer menu's alone: a group's
  nested menu adds none, so a nested row's highlight spans what a top-level row's spans and
  only its content is indented, by the vendor's padding per depth. The three distances are
  `--ns-nav-gutter`, `--ns-nav-inset` and `--ns-nav-gap` in `ns-mud.css`; the phone title row
  does not move. A chip in the brand row ends a long label in `…` (`ns-chip-ellipsis`, which
  every `NsChip` wears) and is capped at half the brand row itself, whatever box the `Brand`
  fragment wraps around it alone. The chip's side of the row is what sits beside the name, so a
  `Brand` keeps the name and the chip in separate boxes: one box around both, beside a logo,
  would be taken for the chip's side and held at half the row. A label that fits shows whole. The chip keeps its natural width up
  to that cap; the box beside it that holds the install's name takes the rest of the row and
  wraps, a word longer than the room included, while a logo or product mark keeps its size —
  an `img`, an `svg` or an `NsRemoteImage`, whose flex item is its own span. So a
  long name wraps rather than squeezing the chip, the row never overflows the drawer, and a
  product needs no override of its own for it. A chip that is `Stretch` lifts the cap, and the row
  wraps for it: the chip's box takes a line to itself, below the name's, and the chip spans it,
  its own margin gone; the name's box keeps a zero flex basis, so a long name breaks its text
  beside the logo instead of leaving the logo's line. A chip that is `OwnLine` takes that line
  the same way and lifts the cap the same way, but hugs its text at the line's end, on the
  header's right line — the quiet form of a state that marks the install, under its name.
  Pushing a chip that is neither to the row's end is the fragment's job.
- **The mechanism for the group order is weight bands**, so contributors compose without
  coordinating: domain groups 10–50, system groups 80+.
- **A page missing from the route table throws at startup** rather than 404-ing on click
  (cases).
- **The gate is the destination page's own authorize attributes** (cases). A page with no gate
  stays visible — the floor is "signed in"; stacked attributes all apply; a group goes when
  every one of its children went, bottom-up, and a leaf naming no `PageType`, no navigable
  `Url` and no `Command` counts as gone (below, "A leaf naming a `Url` instead of a page" and "A
  leaf running a `Command`"). A `Url` or `Command` leaf has no page to ask, so `Permission` and
  `Visible` are its whole gate. The menu is rebuilt on every change of the cascaded authentication state; asked before the session
  resolves, every entry answers "denied". **`PageGate` remembers each verdict for the session
  that earned it**, because every caller asks from inside a render and none can remember on its
  own — a gated link re-asks on every parameter set, so one pass over a full list of rows asks
  for the same handful of pages dozens of times, each ask a reflection walk plus a policy
  combination plus an authorization call on the client's one thread. A verdict is a function of
  the page and the session and of nothing else, so the session is the only thing that earns a
  fresh ask.
- **An entry may name a second condition, and only a second one**: `NavMenuItem.Permission` /
  `NavMenuEntry.Permission` is a message type, ANDed with whatever the branch below already
  answered and never a replacement for it. It exists for the one case the page cannot answer —
  **two doors onto one page**, where the page's gate is the same for both and only the door
  differs (Optical's Mi Cuenta > Turnos and Contactología > Turnos, both `AppointmentsPage`) —
  and for a **group**, which is otherwise never asked about itself and so survives any session
  that legitimately holds one child. It takes the LAST non-null value in the merge like `Visible`,
  so an app tightens a kit's door by contributing the same `Name` carrying only this; it hides
  the DOOR and not the route; and it is a message, never a role name read in code
  ([permissions.md](../permissions.md)). An install's stored row carries none, for the same
  reason it carries no `PageType`: arranging a drawer is not authoring a grant.
- **Two doors onto one page are told apart by the open section.** The active mark and the
  expansion follow the longest path match, then the most specific query (*Personas* bare,
  *Pacientes* with `RoleIds`), then the section the person has open. Where the first two tie the
  URL holds nothing that distinguishes the doors, and the branch they are working in is the only
  thing that does: the door they touched keeps the mark and its section stays open instead of
  handing the screen to the other one. Arriving on the route cold, with nothing expanded, the
  first door in the tree takes it.
- **`NsIcons.Progress` is the odd catalog entry**: hand-drawn, needs no transform, animates
  itself (`.ns-spin`). Adding any other icon is the `new-icon` skill.

---

## The app's own slots

`NsNavMenu` draws the map; four slots are the app's — `Brand` and `Session` at the drawer's two
ends, and these two, which are where an app reaches past the map:

- **`Tools` is the header row beside the search box**, for a door of the app's own that
  belongs to the FRAME rather than to a page — the companion region's is the one there is
  ([intentional-ui.md](../intentional-ui.md), *A companion is not a surface*). Empty draws
  nothing. It is not where a destination goes: something a session may navigate to is an entry,
  the map being the one list of those.
- **`NoMatch` is the one entry drawn where the search found nothing at all** — neither an entry
  nor a contributed result (below, *Asking, counting, merging*) — handed the text that found it,
  the app's way on with a question the drawer could not answer. A drawer showing the record a
  module found is not a drawer that found nothing. Absent, a filter that matches nothing keeps
  the empty list. What is handed over is a question and never just a non-empty box: whitespace
  alone draws no row, because that row is a DOOR and what is behind it (`Companion.Open(text)`,
  an app's own "ask this") has nothing to be asked.

What the box finds besides the map is deliberately NOT a fifth slot beside these: it is a
contribution (`INavMenuSearch`, below). A fragment would hand the app the row's contract *and*
the Enter key with it, which is the part that cannot be taken back once three products draw rows
of their own; a seam that takes a term and gives back labelled records leaves both here.

**Enter presses that entry exactly as it presses the first one otherwise.** The key is one policy
in one place (`ns.js`) and it reads the DOM at the instant it is pressed: the first live
`.ns-nav-entry` link, or the no-match row's own control where there is no entry at all — a
`button` as readily as a link, taking a question somewhere not being navigation. The row and the
entries are never both on screen, that row existing only while nothing else stands; a RESULT
carries the entry's own mark and sits under the map's matches, so the one policy means the menu
where the menu answered and means the first result where it did not.

---

## Mounting and arranging

**The kit plants, the app arranges.** A kit is a tool, not a plugin
(kits.md (nsail: `plugins/nsail-kits/doctrine/kits.md`)): it publishes an arrangement, the app either mounts it
(`services.AddSchedulingMenu()`, `services.AddSchedulingDashboard()`) or leaves it unmounted —
**and having mounted it, the app renames, reorders or hides what it took.** An override is a
contribution carrying the same `Name` and only the fields it changes; `Merge` takes the last
non-null `Weight`, `Icon`, `Parent`, `Visible` and `Permission`, so **the app's contributor is
registered after every kit's** — the `AddNavMenu<Menu>()` call sits at the foot of `Browser.cs`'s
mount list, not inside `Add{App}Components`, and `NavMenuMountTests` pins it in both roots. A kit
entry the app never names stays exactly as the kit put it. Optical mounts Scheduling and wears it
as **Contactología** — where the section sits and its own *Medidas de Adaptación* inside it are
Optical's `Menu.cs`; renaming needs no field, because the label is `NavMenu.{Name}` and the
app's strings already win by registration order. **The net is a
drawer snapshot per product** (`DrawerSnapshotTests`, order, nesting and visibility): a kit's
new door reddens CI instead of surfacing in a release.

- **`Parent` moves an entry, `Visible` hides one, and neither deletes anything.** A `Parent`
  override lifts the entry out of where it was contributed and merges it into that group's
  children, so an app reaches a leaf the kit nested and not only the doors it planted at the
  first level; it can move an entry INTO a group, not back out to the first level, since null
  is "no opinion" and not "the root". `Visible = false` takes the entry and its whole branch
  out of the drawer, and leaves it in the tree — `NavMenuItem.Find` still answers, so the
  pages under a hidden door keep the glyph on their own title bars. A `Parent` nobody
  contributes throws, the same call the arrangement makes about a name declared twice.
- **The cards go the same way.** `DashboardItem.Merge` unites contributions by `Name` on both
  dashboard hosts: `Weight`, `Icon`, `Tall`, `Visible` and `Eligible` take the last non-null,
  `CardType` and `PageType` the first, so an override names the card and one field — `CardType`
  is not `required` for exactly that — and an app may tighten or replace a kit's `Eligible` the
  same way. `Visible = false` DROPS the card here rather than marking it: a hidden nav entry
  stays in the tree because `Find` still answers for the pages under it, and a card off the home
  has no second reader. A contribution carrying no `CardType` that nobody plants a card for
  throws naming it — the drawer cannot make that call, since there an override and a new entry
  are the same shape, and the dashboard spends the information it has. The app's own
  contributor is registered LAST for the same reason and in the same place, at the foot of
  `Browser.cs`'s mount list; `Add<Kit>Dashboard()` is still all or nothing to MOUNT, and Optical
  mounts Scheduling's and hides every turnos card (Optical's `Dashboard.cs`).
- **A kit's offer splits by kit, never by contract.** `Add<Kit>Dashboard()` carries every card
  the kit contributes — the home's and the subject dashboards' alike, Accounting's `Dashboard`
  and `Cards` in one call — so an app decides about a kit, not about a surface, and a mount that
  landed the home's figures while dropping the Ficha's cannot be written by accident.
- **An app that opts out pays for the doors it does not repose.** `NsTitleBar` derives a page's
  glyph from the ADDRESS it was opened at: the entry for that address, or the nearest ancestor
  address that has one (`RouteTable.Match` up the path, `NavMenuItem.Find` by `PageType`) — so a
  create, an edit and a detail hanging under a list wear the list's glyph without being given
  one, and a family left with no door anywhere loses the icon on every title bar in it. The walk
  stops before the app root: the home's glyph on a page that derived none would be a default, and
  icons are chosen. Hiding a door costs nothing: a hidden entry stays in the tree and `Find`
  still answers.
- **What a kit contributes into *Mi Cuenta* / *Configuración* keeps riding with
  `Add<Kit>Components`** and is never an app's decision: an app has no business re-declaring
  "Mi Cuenta > Accesos > Google", and those leaves are decided after the kit asks its own
  server. Iam's contributor is two classes for exactly this — `Iam.Menu` holds Seguridad, a
  domain door mounted by `AddIamMenu()`; `Iam.Accounts.Menu` holds Mi Cuenta and rides with the
  components, because the provider kits land their Accesos leaves by naming into that group and
  an unmounted parent takes them with it.
- **Both composition roots mount the same menus, and the same dashboards.** `Add{App}WebApp`
  (prerender) and `Add{App}Wasm` (client) are two lists, and they are one drawer and one home to
  whoever is looking at them: mounted in one and forgotten in the other, a menu changes shape and
  a home gains or loses cards the moment interactivity lands. `NavMenuMountTests` and
  `DashboardMountTests` (Architecture, enforced in the products' repository) run both roots over a real `ServiceCollection` and compare
  the registrations.
- **An app's own arrangement is declared as DATA, not composed.** `NavMenuEntry` is the flat row
  — `Name`, `Parent` (a Name), `Order`, `Shown`, plus `Icon` / `PageType` / `Parameters` / `Url` — and
  `NavMenuEntry.Resolve` hands the merge one item per row, carrying its `Parent`, because
  **`Merge` is what nests it**: a row can only override a kit's entry of the same `Name` if the
  two arrive at one level. `Order` becomes `Weight` and `Shown = false` becomes `Visible = false`
  — the row's answer only when it is NO, so a row that shows says nothing about a kit's own
  decision. **Kits keep returning `NavMenuItem` trees** — this shape is the app's alone.

### The install's arrangement

**An install arranges its own menu, and that is a third layer, not a second app.** **The kit
contributes, the app arranges, the install arranges** — each over the one before it, and the
install's rows are read from storage, so a shop reorders, renames or hides a door with no
release. `NavMenuArrangement` (`NSail.Settings`, `[SystemSettings]`, [settings.md](settings.md))
is the stored shape: `Name`, `Parent`, `Order`, `Shown`, `Icon` and `Labels` (the shop's own word
per language), and **no `PageType` and no `Url`** — an install arranges the doors its modules
planted and cannot invent one that opens nowhere, on the route table or outside it: `Url` is
configuration, never a row a shop's own editor could write, so `NavMenuArrangementEntry` has no
field for it and the merged leaf keeps whatever its module contributed. `Icon` is a `Glyph`, sanitized on construction so it draws inert; the product's
`NavMenuArrangementValidator` refuses a save whose `Icon.Altered` is true (the glyph was not well-formed XML or held an element or
attribute outside the allowlist, `style` included — the wire value is gone by then, so `Altered`
is the only trace of it; `IsClean` on `Markup` is always true). `INavMenuArrangement` (`NSail.Components`) is the seam,
registered with `AddNavMenuArrangement<T>()`; the settings kit registers the one that reads the
stored row (`MediatorNavMenuArrangement`), so an app that composes no storage has an empty
cascade and nothing to remember. **`NavMenu` applies it after every contributor by
construction**, which is why it is not an `INavMenuContributor`: registration order decides who
overrides whom among contributors, and an install's word must not be able to land under a
module's by being mounted early.

- **A stored row forgives what a declaration throws for.** A row naming an entry nobody
  contributes is ignored, and so is a `Parent` that is gone or that would close a loop: a
  declaration is written against the composition it ships with, and a stored row outlives the
  release that could fix it — a throw there is a drawer no install can reach its own editor
  through.
- **A row says only what it CHANGES**, so an entry the arrangement never names keeps the
  place its module gave it. That is what lets a release add a screen to an install that
  arranged its menu years ago, and it falls out of the merge rather than being remembered.
- **Hiding is not a permission.** `Shown = false` is the same `Visible = false` an app's row
  carries — out of the drawer, still in the tree — and what decides whether the page opens
  stays the page's own authorize attributes. An arrangement orders and hides what is already
  allowed, and it cannot name a `Permission`: the stored shape has no field for one, because a
  shop arranging its drawer is not authoring a grant.
- **The label is stored beside the arrangement, not in a catalog.** `NavMenuItem.Label` wins
  over `NavMenu.{Name}` where a row carries one, per language, with no translation invented
  for a language the shop wrote nothing in. `NsNavMenu.GetName` is the one site, so the
  drawer's search finds a renamed door by the name on screen. A product renaming a kit's door
  for its whole market still writes a string (registration order); a SHOP renaming its own
  door writes data. Optical is both at once: `NavMenu.SettingsScheduling` is a string, and
  Contactología in the drawer is a row (Optical's own page).
- **It is read in the one ask, with the tree**, so a change lands on the next load of the app
  and never on a release. There is no editor or settings page yet: the door is
  `SaveNavMenuArrangement`, administered like any write, while reading is a built-in grant — a
  drawer is everyone's, and it hides nothing a page's own gate does not already hide. The user
  layer of the cascade — a person arranging their own drawer over the install's — is this same
  seam registered after it, and is not built.

---

## Asking, counting, merging

- **`NavMenu` is the only thing that asks the contributors, and it asks once per session**, and
  the install's arrangement is read in that same ask. A contributor is a module's chance to ask
  its own server — the three sign-in kits each spend an HTTP round trip deciding whether their
  Accesos leaf belongs — so a second enumerator is the cost paid twice, not a second feature. The
  tree it holds is keyed on the cascaded authentication state and shared by the drawer and by
  every `NsTitleBar` deriving its page's glyph; a faulted ask is not kept.
  `NavContributorAskTests` (Architecture, enforced in the products' repository) keeps it one seam. **Nothing else may inject
  `IEnumerable<INavMenuContributor>`.**
- **On a full load the client asks none of it: the prerender's answers cross as persisted
  state** (`NavMenuHandoff`), taken synchronously before the first build so the drawer carries
  its entries in the client's FIRST render batch — the splash leaves over the map, not over an
  empty gutter. What crosses is the arrangement ROWS and the counts, never the merged tree: an
  entry carries a page `Type` and route parameters no wire shape holds, and resolving the rows
  against the contributions is local work done again for free — under the client's own language,
  which is where it belongs. A contributor that spends a round trip of its own hands over its
  own answer the same way (the sign-in kits' availability); nothing in the Stack can do it for
  them, because only the contributor knows what its ask decided.
- **A number beside an entry is a second contribution, not a field on the tree.**
  `INavMenuCount` names an ENTRY — `Name`, the same merge key and the same localization key —
  and answers how many things are waiting behind it; `AddNavMenuCount<T>()` registers one, apart
  from `AddNavMenu` because they are separate decisions: a module may count for a door somebody
  else planted, and an app that mounted the door may still not want the number on it. **A count
  whose entry the session is not drawn is never asked**, with nothing on either side needing to
  know: `NsNavMenu` hands `NavMenu.GetCounts(drawn)` the names of the page entries its gate and
  `Visible` left, and the prerender's handoff asks the last set it was handed — so a second
  caller asking for fewer doors narrows what the prerender hands over. A door refused, hidden or
  under a group that went is a server that would refuse the ask, and a number drawn nowhere — so
  the drawer owns the decision and a contributor never guards its own permission.
  **It is apart from `INavMenuContributor` because the two answer at different rates**: the tree
  is a function of the session and `NavMenu` asks it once for one, while a number is the point of
  being a number — `NavMenu.GetCounts` remembers nothing, `NsNavMenu` asks it when the drawer
  builds and again on every **arrival**, and a contributor that throws is left out rather than
  allowed to take the map down with it — and logged with the entry's name, so a number that
  stopped showing has a trace to read. A surface written over the address the person is already
  standing at — an aside, a dialog, a tab, a filter — is not an arrival and is not counted: a
  round trip per contributor lands inside the window of every save taken in an overlay, and
  nobody went anywhere. The route is still reapplied on it, because a deep-link filter in the
  query is what tells two entries naming one page apart, and whatever moved the work inside the
  overlay says so itself — an alta publishes `NavMenuCountsChanged` next to its own saved event,
  the way the acts that move a ticket already do. Zero draws nothing: a zero is a claim the
  reader has to read to dismiss. Tickets is the only one, and it is Tickets' `OpenTickets` —
  the entry outlived the kit behind it because the count names the entry.
- **A collapsed group draws the sum of what its entries would draw.** Closed, a group hides the
  number on every entry under it, so its own row carries the sum over the page entries drawn
  beneath it at any depth, styled as an entry's count; open, it draws nothing and each entry
  says its own, and a zero sum draws nothing either. The sum is read from the counts the drawer
  already asked for its drawn entries — no ask of its own, so a door refused, hidden or under a
  group that went adds nothing, and the number follows every recount for free. A group that
  counts something of its own rather than summing is not built.
- **`NavMenuCountsChanged` is the third moment, and it is how work that ARRIVES reaches the
  drawer.** A number asked only on a navigation cannot see an act taken in another seat, or a
  message landing while somebody sits on one screen — so anything that knows the work moved
  publishes this UI event and `NsNavMenu` recounts every contributor whose entry it draws. It
  carries **nothing**: the Stack owns no count, so an event naming an entry, a module or an id
  would be the drawer learning what a kit counts, and "ask again" is the only reaction honest
  for every contributor at once (the bargain `BooksPosted` and `StockChanged` make,
  messaging.md). It needs no composition — a UI event is published through the Mediator every
  client already has — and the drawer hand-rolls what `NsPartial.Subscribe` would have given
  it, because the drawer is a plain component. Channels' `ConversationWatch` is the first
  publisher, woken by the server's push (messaging.md, Pushed to clients) — the drawer never
  learns a socket exists.
- **What the box finds BESIDES the map is a third contribution, and a third rate.** The menu is
  the list of where a session may go; `INavMenuSearch` is the seam for what it is looking FOR —
  a record a module can name and open — registered with `AddNavMenuSearch<T>()` and asked for a
  TERM. `NavMenu.Find` is the one asker, so the policy is one: **one ask per settled term** (the
  box debounces, the drawer hands over what it was given), **nothing under two characters**
  (one letter names nothing a person was looking for and is a round trip per keystroke), and the
  term arrives **trimmed** while the box keeps what was typed — a filter goes to somebody's
  server and a question does not. **How many results is the module's own answer**, the drawer
  drawing what it is handed: a cap written here would be the second number for one bound. So is
  **who may see them** — the read is authorized where it is sent ([permissions.md](../permissions.md)),
  never by the drawer, which has no page to ask the gate about. A module that throws is left out
  and logged exactly as a count is. Nothing of this crosses `NavMenuHandoff` — a typed term exists only
  after interactivity.
- **An answer belongs to the term that asked for it, and that is the HOST's half of the seam**
  (`NsNavMenu.SetSearch`, not `Find`, which answers a term and remembers nothing): the results
  of the previous term go with the keystroke, before the new ask leaves — never when its answer
  lands, or the older list stands under a term it does not answer for the whole flight, Enter
  opens the first record of a prefix of what was typed and the no-match row is held back by
  results nobody asked for. The list blinking while the ask flies is the honest drawing of
  "nothing is known yet". And an answer arriving after the box moved on — a slower module, or a
  cleared box — is dropped rather than drawn. A second host of `Find` owes both.
- **A result is drawn under the map's matches and wears the entry's own mark**
  (`.ns-nav-entry`), which is what keeps Enter one policy (above) and the row one target: the
  label the module composed, with its own second line under it for what tells two records
  wearing one label apart. It is never the active route and carries no count — a result is a
  record the term produced, not a door the merge arranged, and nothing keys on it. Its address
  is written by whoever found it and is a place THE ROUTER answers for — a route plus whatever
  query the surface it opens travels as, neither of them derivable by the drawer — so the row is
  reached in place, where the leaf's `Url` (below, *A leaf naming a `Url` instead of a page*) is
  a destination the route table resolves nothing for and leaves this surface to open.
- **A section with one screen contributes an entry, not a group.** The contributor writes the
  first-level entry itself — the *group's* name, the *leaf's* `PageType` — and the group is born
  the day the section gains its second screen. This is NSail's rule, not a product's: the kit
  flattens its own contribution, so every app that mounts it inherits the flat menu. It is the
  shape, not `Merge`'s fold: `collapseSingleChildGroups` stays the settings tree's alone.
- **Merge is by `Name` at every level, so an entry and a group cannot share one at that level.**
  A merged item keeps the first non-null `PageType` *and* the union of the children, but
  `NsNavMenu` renders a group the moment `Items` is non-empty — the route is silently dropped,
  and `Hide` gates the item by its children alone. A contributor naming its leaf into another
  kit's group is the supported case; naming it at a first-level entry that already has a route
  is the defect. **`PageType`, `Parameters`, `Url`, `Command` and `Chord` stay
  first-non-null**: they are what the entry IS, not where it sits, so an override that names
  none of them keeps the kit's. The kinds are not mutually exclusive on a merged entry — a
  contribution naming two leaves `PageType` to win silently over `Url`, and either over
  `Command` — so a kit writes one kind per leaf.
  The key is per level and not global on purpose — *Calendario* the agenda and *Calendario* under
  Mi Cuenta > Preferencias are two doors, and only a `Parent` naming one of them explicitly
  crosses a level.
- **`NavMenuItem.Merge`** is the opt-in fold: a settings group that comes down to exactly one
  child collapses to that child at the group's position, the child inheriting the group's weight
  but keeping its own icon and label. The fold is born the moment a second member lands under
  the same name, and reverses just as mechanically.

---

## The cuts

**A line in the drawer is one somebody asked for.** It is an item —
`NavMenuItem.Separator(weight)`, `NavMenuEntry.Separator(order)` in an app's arrangement —
drawn as `role="separator"` with no tab stop, the way `NsMenuDivider` does it for action menus.
The stylesheet deduces none: a border above every top-level group could only ever say "a group
starts here" — which the chevron already says — and two mechanisms drawing one line leave the
app unable to remove the one it did not ask for.

- **The contributor that places it is the one composing the menu**, which in practice means the
  app: a kit does not know what its entries sit between. Therapy places exactly one, after
  Inicio; Optical places seven, including the joint at Seguridad.
- **A separator bypasses the merge.** `Merge` unites by `Name` and a separator has none, so two
  of them would fold into one and a line would vanish; they pass through by identity and take
  their place among the merged entries by `Weight`.
- **Nothing gates a separator** — `Merge` keeps every line it was given — but the render below
  still refuses to draw one with nothing on a side of it. `Hide` reads a leaf naming no
  `PageType`, `Url` or `Command` as denied, and a separator is not a leaf; it also cannot be
  what keeps a group alive. `Leaves()` and `NavMenuItem.Find` ignore it for free, both keying on `PageType`.
- **A separator goes while the drawer's search box is filtering.** A filtered drawer is a list
  of matches and not the map, so the two families the line stood between are gone; keeping it
  draws a rule between nothing and nothing.
- **The same reasoning applies to what the permission gate leaves behind**: a run of
  consecutive separators draws one line, and one leading or trailing a level draws none. It
  happens at `NsNavMenu`'s render rather than at `Merge`, because the gate is per session and the
  merge is not.
- **A separator carrying a name is a section header** — Material has both, and it is the same
  primitive with a second job. Not built; the shape leaves room for it.

## A leaf naming a `Url` instead of a page

**Some destinations the route table resolves nothing for** — `PageType` is how the menu names a
door the router answers for, and `Url` is the seam for one it does not: another site (nsail#2497,
Ops' Observabilidad onto OpenObserve), or an address this same host serves that no page type
names. A page the server alone serves (`[ExcludeFromInteractiveRouting]`) is not that: it keeps
its URL, so a leaf names it by `PageType` and keeps `Parameters` and the `PageGate`. It is a
third case, though: the interactive router ignores it, so the leaf reloads the document in the
same window and the surface this session was on is gone. The two are not a choice of syntax for
one idea: a page is reached by the router and the app stays up, a `Url` is opened, always in a
new window — whoever answers at the other end, the surface this session was on would be gone and
no route brings it back.

- **`Hide` asks only `Permission` of a `Url` leaf.** There is no page for the `PageGate` to
  allow or deny, so the leaf draws whenever its own `Permission` (if it names one) is granted —
  the same coarse, page-level gate every other leaf answers, minus the half a `Url` has nothing
  to stand for.
- **It is never the active route.** `Leaves()`, `FindActive` and `GlyphFor` key on `PageType`
  alone, so a `Url` leaf never claims the drawer's highlight and never stands in for a title
  bar's glyph — there is no address for either to match.
- **It carries no count.** `ns-nav-count` rides only the `PageType` branch and a collapsed group's
  sum of those; an `INavMenuCount`
  registered against a `Url` leaf's `Name` is never asked, because only a page entry enters the
  drawn set, with nothing on either side needing to know.
- **The render always forces a new window** (`Target="_blank"`, the one case `NsNavMenu` sets it
  without being told): a kit offering a `Url` writes no `Target` of its own, and nothing in the
  model carries one — a destination the router resolves nothing for already decided it, the
  endpoint of our own no page hosts as much as the other site.
- **Only an address that may become an `href` is a destination at all**, and
  `WebAddress.IsNavigable` (`NSail.Text`) is the one rule that says which: `http`, `https`,
  `mailto` or a path of this host's own, which is how that unrouted endpoint is named — never a
  protocol-relative `//host`, in either slant (`/\host` is that same address to a browser's URL
  parser, which reads a backslash as a slash while it resolves the authority), and never an
  address carrying whitespace or a control character, which a browser strips before it reads the
  scheme. This is the drawer's only *written* address; every other one comes off the route
  table, so a `javascript:` here could only have been typed, and the leaf carrying one goes
  where a leaf naming nowhere goes instead of being drawn as a door. The same rule answers for a
  `NavMenuResult.Url` — a finder resolved it, the drawer did not derive it either — and for the
  markdown renderer over a document's own links ([guide.md](guide.md)): one rule, because a
  second copy of it is a second answer. The one question a caller may ask apart from it is the
  scheme alone (`WebAddress.OpensScheme`), for an address already parsed — `NsUrlField` asks it,
  and `SurfaceContext.IsInert` asks it plus `tel:` and `otpauth:`, the schemes a link may carry
  that the drawer does not draw — each hands the address to an installed app and runs nothing in
  the page: `NsLink` and `NsChip` hand an address that carries its own scheme to the browser as
  written, so a `tel:` with a space in it still calls, while a scheme no door opens (`javascript:`, `data:`, `vbscript:`) is no
  `href`, and neither is an address the browser reads as another host or scheme than it shows —
  `//host` or `/\host`, a backslash anywhere, a tab or a line break inside the scheme
  (`IsInert`, the same three `IsNavigable` refuses): the rule is on the output, whatever the
  string came from, and the text is drawn, not repaired. A relative path or a
  `#fragment` is no scheme and is not inert: it takes the usual road, the surface resolves it
  (`NsLink`'s `Fragment` is the parameter for a place inside the destination), and only `NsChip`
  emits it as written.

## A leaf running a `Command`

**An entry may be an act instead of a place**: `Command` is a `Func<Task>` the contributor
closes over its own services, run where the person stands — a sheet, a dialog — and the drawer
draws it as one more row of the map, so the search finds it by the name on screen, `Permission`
gates it and `Visible` hides it exactly as any leaf's. It names no page, so like a `Url` leaf it
is never the active route, never asked of the `PageGate` itself, and carries no count; a destination
wins where an entry names both.

- **It is a BUTTON wearing the vendor's row** (`.ns-nav-command`), not `MudNavLink`: given no
  `Href` the vendor draws a focusable div that no key presses and nothing names as a control.
  Enter in the box presses it like the first link (`ns.js` names `.ns-nav-command button`).
- **`Chord` is claimed off the map, on an undrawn button running the same `Command`**
  (`.ns-nav-claim` in the drawer's header, `NsKeys.Declare`), so the key runs what the click
  runs and leaves with the row wherever the gate or `Visible` takes it — but not where the
  search does: a term left in the box (Enter opened its first match) filters the row out, and
  the key is the frame's, not the filter's. The row keeps `aria-keyshortcuts` and not
  `data-ns-keys`, so one control answers the chord. Its word is on screen and its key is not,
  so it whispers `Word (Keys)`, the text a chorded `NsButton` whispers, and draws no key cap: a
  menu row is not a button's face
  ([intentional-ui-cases-shell.md](../intentional-ui-cases-shell.md), the whisper).
- **The frame's own Help group is the Stack's one contribution** (`HelpMenu`, registered by
  `AddComponentServices` ahead of every kit's and app's contributor): *Help* last on the map,
  opening with *Atajos de Teclado* — the "?" sheet, a `Command` carrying `NsKeys.Help`. An app
  hangs its own help under it by naming `HelpMenu.Group` as a `Parent` (a guide, a way to
  support) and arranges or hides the group as it would any kit's. Where the app has a guide and
  the session may read none of it, the drawer itself drops *Atajos de Teclado* and the row whose
  page is the guide's, so the group is not drawn ([guide.md](guide.md)).
- **`NavMenu.Help` and `NavMenu.Shortcuts` repeat `Common.Help` and `Common.Shortcuts` on
  purpose**: an entry's label is `NavMenu.{Name}`, the sheet's title and the help button's label
  are the `Common.` keys, and folding either pair into the other breaks one of the two sites.
