# Actions, links and the contribution mechanism

The contracts of the action components and of the outlet an app enriches a kit's screen
through.

What an action *means* — the golden rule (navigates → `NsLink`, executes → an action
component), the emphasis ladder, where an act sits on the page — stays in
[intentional-ui.md](../intentional-ui.md). The record behind these rules is in
[intentional-ui-cases-controls.md](../intentional-ui-cases-controls.md) and
[intentional-ui-cases-hosts.md](../intentional-ui-cases-hosts.md), under the same section names;
a rule marked *(cases)* has its story there.

---

## One button: intention in `As`, text in `Breakpoint`

**There is one button in NSail. `As` says what the act MEANS and nothing else, and whether the
text shows is the breakpoint's word alone:**

| `As` | Means | Chrome |
|---|---|---|
| `Default` | the ordinary act — **the enum's default, so a button with no `As` is already it** | grey fill |
| `Main` | the screen's one accent, **one per screen** | full-strength accent fill |
| `Important` | notable without being the screen's — a card's own act, a dashboard card's act | `--ns-accent-soft` fill |
| `Inline` | the flat rung with no box of its own — with a glyph and no word it IS the icon button | text/bare glyph |
| `Danger` | the destructive act | error fill |

**None of these names a look, a size or a state**, and there is no `InlineMain`: a screen
whose principal act is a glyph writes `Main` at `Never`. How each fill is painted is
[styling.md](styling.md), *A button's fill*. The enum's other values are `NsSubmit`'s alone
— `Submit` (its default, the form's hero), `Filter` and `Send` (*The six
components*, below).

**Icon-only is a STATE of the label, not a rank** — a control with an `Icon` and no visible
label — so every intention has one and none owns it. It is reached two ways, and they are one
state downstream: `Breakpoint="NsBreakpoint.Never"` (the `Label` stays the name — tooltip and
`aria-label` — and is not drawn), or no `Label` handed over at all. A container query below the
caller's own breakpoint reaches the same shape for as long as the query holds. What it looks
like is the intention's business:

- **`Inline` in that state is the flat glyph** — the vendor's bare icon button, which is what
  a grid row's actions, a title bar's utilities, the header X and `NsHelp` wear.
- **`NsLink` alone also draws a third `Inline` face no other primitive has**: a bare `<a>`
  carrying both an `Icon` and a word, the two laid out as one row (`ns-link-iconed`) on the
  same box every worded Inline face gets (below), rather than wherever the browser's own
  inline flow would drop them. An `Inline` link handed an `Icon`, a `Label` and any
  `Breakpoint` but `Never` draws it — that combination IS the face, which is the whole of what
  reaches it. It takes no part in the icon-only state above; `Breakpoint` has no effect on it
  at all.
- **Every intention with a fill is a SQUARE**, carrying its own fill and shadow — never a
  rectangle: the vendor's button carries a 64px floor and side padding for a label that is not
  coming. The geometry is [styling.md](styling.md)'s.
- **`Important` and `Default` are one shape and one shadow; only the fill differs** —
  accent-soft against grey. **A filled button is never flat.** (The sign-in providers' block is the one container that redraws `Default` outlined — [styling.md](styling.md).)
- **`Disabled` is a STATE and it belongs to no intention**: every rank wears the same refusal —
  the scheme's neutral ink, the inert fill under the filled faces, no lift — and **nothing
  about it is the accent** ([styling.md](styling.md)). A page never asks for it by `As`; it
  hands over `Disabled`, or lets the form decide (`NsSubmit`).

### One height under a finger

**Where the pointer is coarse, every action face that draws a BOX is at least 44px high** —
labelled or icon-only, in a title bar, a toolbar or a footer, whatever its `As`. So a worded
act and the glyph beside it measure the same wherever a finger has to hit them, which is the
complaint the rule answers: a phone's title row came out three different heights.

- **44 is not a pick.** It is the touch-target floor the industry already settled — Apple HIG
  44pt, WCAG 2.5.5 *Target Size* — and 36px is a normal desktop control. So **a fine pointer
  keeps the 36px the vendor's medium button has**, and the floor is `@media (pointer: coarse)`
  alone. Not a breakpoint: a phone in landscape is still a finger, and a touchscreen laptop
  reports its mouse as the primary pointer.
- **Stated once, for every container.** A height that changed with what the face is drawn
  inside would be the per-caller branch [principles.md](../principles.md) refuses — one
  declaration in `ns-mud.css`, reaching the worded face wherever the house draws one
  (`NsButton`, `NsLink`, `NsSubmit`, `NsClose`, `NsMenu`'s labelled trigger), an
  `NsSegmentedControl`'s option and the link a tapped `NsChip`'s bubble carries.
- **The icon-only square is the worded face's height under either pointer**
  ([styling.md](styling.md)): under a fine one it takes the worded face's height at its size
  (36px at `Md`), and under a coarse one it is already 44px by construction (its padding brings
  the vendor's glyph for its size to the floor), so the floor leaves
  it exactly as it is. It is a `min-height` for that reason — a square whose box this grew would
  be the rectangle again. An `NsSegmentedControl`'s option keeps the worded height too once its
  word goes, but is no square: it keeps its side padding.
- **The flat worded anchor gets its own box.** A bare `<a>` has none to grow, so `NsLink`'s
  Inline face wears `ns-link` (`ns-mud.css`) for exactly that — `inline-flex`, nothing a plain
  word needed to change — and the floor reaches it there instead of through `.mud-button`. It
  also draws the affordance: accent ink plus an underline, because a link in a warning's
  sentence that read as the words around it hides the only way forward (WCAG 1.4.1).
- **A link inside a sentence is an `NsLink`** when the sentence is the screen's own (a warning's
  «cargala acá»): it wears the floor like any worded anchor, and the line it stands in grows to 44px on a coarse pointer, as any row of an action does. A guide's prose comes from markdown
  ([guide.md](guide.md)) and renders a raw `<a>`, which `.ns-markdown a` and `.ns-contract-text a` ink and underlines the
  same way but which has no floor. The ink is the accent only in the content regions (the bare frame
  `NsFullLayout` draws with no `Menu` among them: it holds a card on the background); on the
  band, inside an `NsAlert`'s fill and in a grid row the anchor inherits the ink it stands on and
  the underline is the whole signal, as `.ns-whisper-tap a` does.

## The six components

| Component | Behavior | `As` |
|---|---|---|
| `NsButton` | plain command button — `OnClick`/`Icon`/`Label`/`Breakpoint`, plus `Submits` for the one that drives a form's `Submit()` (below) | `Default` (default), `Main`, `Important`, `Danger`, `Inline` |
| `NsAction` | wraps `NsButton` with an `ActionItem` (`@GetAction(Delete, row, NsIcons.Delete)`): click, icon and label (`"Actions.{Method}"`) in one call. **Withholds itself inside a form that refuses writes** unless the item declares it writes nothing. **Holds `NsIcons.Progress` in the item's own glyph slot for as long as `OnClick` is in flight or the item is `Running`**, greyed out and deaf to a press, and returns to whatever the item's own face is once both end — the row's re-render decides what that is, never this component | same as `NsButton`, default `Inline` at `Never` — an act that wants its word writes `Breakpoint="NsBreakpoint.Always"` |
| `NsLink` | plain navigation link (a real `<a>`) — `Href`/`Target`/`Fragment`/`Icon`/`Label`/`Breakpoint`; greyed by a disabled form, never by one that is merely saving (below); an empty `Href` or a scheme other than `http`, `https`, `mailto`, `tel` or `otpauth` (`javascript:`, `data:`, `vbscript:`), or an address the browser reads as another host or scheme (`//host`, `/\host`, a tab or line break in the scheme), is drawn disabled with no `href`, whatever the string came from; a relative path or `#fragment` is no scheme and is resolved by the surface as always | `Inline` (default), `Default`, `Main`, `Important` |
| `NsPageLink` | wraps `NsLink` for a destination page (`TPage=`/`Parameters=`): `Href` from the route table, `Label` from the page's own `Title` | same as `NsLink` |
| `NsSubmit` | submits the form (`type=submit`, native Enter — except over an open lookup or select, where Enter picks the option and the form never sees it, [fields.md](fields.md)); greys out until the cascaded `FormTracked` reports changes (an `Untracked` form never gates); words itself through `ChildContent`, `Label` restating that word as a string (below) | hero (the accent), label pinned (`Breakpoint` `Always`); `Filter` = quiet search-bar look; `Send` = same hero chrome, paper-airplane glyph and `Enviar` as its own default word, for a submit that sends words rather than saves a document — the composer draws it ([forms.md](forms.md), *The composer*) |
| `NsClose` | closes the hosted surface (`Surface.Close()`), self-wired; renders nothing on the default surface; refused by a form that is disabled or saving — both faces alike on every surface, the dialog's header X included, which reads the same name from outside the form's cascade (below); words itself the same way, `ChildContent` drawn and `Label` restating it | `Default` (default) = the footer's worded button; `Inline` = the header X, drawn by `NsButton` like every other glyph |

**The primitives (`NsButton`, `NsLink`) stay pure chrome; derivation lives in a wrapping
component (`NsAction`, `NsPageLink`), never as extra parameters on the primitive.**
`NsSubmit`/`NsClose` stay their own components (cases). What a primitive may still take is a word
about ITSELF — `Disabled`, `Expanded`, `Submits` — never a source to derive its click, its icon
or its label from.

**`NsLink Fragment` names a place INSIDE the destination**, and it is applied to the href the
surface already resolved rather than written into `Href`: a named surface carries its route as a
query *value*, so an anchor inside `Href` would be read as part of the route — the fragment
belongs to the document the browser lands on, whichever surface draws it. Today's one caller is
`NsGuideLink` ([guide.md](guide.md)), which opens a guide chapter at one of its sections.

**A card header's acts are one row, end-aligned** — the card's own and the dashboard's door
alike, at the same box. The door is not the card's markup: the host that placed the card
cascades a `CardDoor` (`Href`, the destination's own title, and the `Target` it mints — `Main`
for every card, no exception) and `NsCard` draws it at the end of `MudCardHeader`'s row, `Default`
at `Never` ([hosts.md](hosts.md)). **Nothing is positioned absolutely against a card.** The header
compacts its own block padding around those squares, never their box ([styling.md](styling.md)).

Labels of an `NsAction` resolve as `Actions.{Name}`; `NsPartial.GetAction` derives that name from
the method group it is handed ([localization.md](localization.md)).

### An unknown parameter makes the control disappear

**`NsSubmit` and `NsClose` draw their word through `ChildContent`; their `Label` is that same
word as a string, and draws nothing** —
`<NsSubmit Label="@Translate("Actions.Open")">@Translate("Actions.Open")</NsSubmit>`. A
`RenderFragment` gives no text back, so `Label` is the only thing the `aria-label` and the chord
tooltip can restate the act with (the key cap after the word needs none); set it wherever a custom `ChildContent` words the button, and
leave it off where there is none — the default word is `Strings`' own string already
([cases: shell](../intentional-ui-cases-shell.md), *The chord on a button's face*). On
`NsButton`/`NsLink`, `Label` IS the word. **An unknown parameter on an `Ns*` component is not a
compile error and it is not a crash — it is the control disappearing** — and the natural typo
is a parameter a button or link beside it declares and this one does not:
`<NsSubmit Icon="…"/>`, where a submit's glyph is its own state (the tick, the filter's search,
the spinner the form is running) and so `NsSubmit` and `NsClose` declare no `Icon`, while
`NsButton`, `NsLink` and `NsPageLink` each do. The Razor compiler emits any attribute it does
not recognize (the component might capture unmatched values; none of ours does,
`UnmatchedParameterTests`, enforced in the products' repository), and at render time Blazor normalizes the `SetParametersAsync` throw
into a faulted Task and routes it to the nearest `IErrorBoundary` **without aborting the
batch**. The rest of the tree ships. Inside a dialog — portaled as a sibling of the router, so
outside `MainLayout`'s `NsErrorBoundary` — nothing catches it at all and the only report is an
unhandled circuit error: a dialog renders complete and interactive with a footer missing its
submit.

What holds the line is `DialogRenderTests` (enforced in the products' repository) — every component handed to `DialogManager.Open<T>`
is rendered in that surface, and a form that draws no submit fails by name. Dialog-hosted forms
are otherwise rendered by no test: a kit's `FakeDialogManager.Open` answers with a completed Task
and never mounts anything. (`NsPanel.Footer` is not at fault here: `NsOpenDialog` already
restores the flex chain a portaled panel depends on.)

---

## A button that submits, and a form that is saving

**A button that drives a form's `Submit()` declares `Submits`, and that is the whole of it**:
it is not pressable while that form is saving, which is the refusal `NsSubmit` already wears — a
second press there re-enters the form's `Runner` and can only earn
`InvalidOperationException("Runner is already running.")`. Presupuestar beside Crear, Recibir
beside Recibir y verificar, Borrador beside Crear y autorizar. **It greys and nothing more**:
the spinner `NsSubmit` swaps its icon for is the FORM's report, one per running form, and a
second one turning beside it in the same footer bills the same news twice — while this button's
`Icon` is still the act's own name.

**Opt-in, because standing under a form says nothing about being about the form.** An Agregar, a
tab's own act, a panel beside the fields all draw inside the same cascade, and a save in flight
is not their business. A form's word is two words and `NsForm` sends them down as two names: a
form **disabled** refuses writes and every button in it is refused with the fields
(`"FormDisabled"`), while a form that is merely **saving** refuses only what declared `Submits`
(`"FormRunning"`). `"ParentDisabled"` is the two OR'd together — what a field answers, and what
the vendor's own buttons read (cases) — and an OR cannot be taken back apart once both halves are
true: **an act that has to tell the refusal from the freeze reads the two names, never the one.**

**A link answers the first and never the second.** `NsLink` declares no `Submits` and drives no
save, so a form that is merely saving leaves it alone on every face it has — Entregar's Cobrar,
Facturar and Ver comprobante stand beside the `NsSubmit` that freezes them and have nothing to do
with `MarkDelivered`. A disabled form still greys the two faces the vendor draws, because the
emphasis ladder makes a link and a command at the same `As` one button to the eye and one of them
going quiet alone is a footer disagreeing with itself. The worded `Inline` face is a bare anchor
with no grey to draw, so it takes only the link's own `Disabled`.

**The vendor is not a second opinion.** `MudBaseButton` reads a cascading parameter of its own
named `ParentDisabled`, the same name `NsForm` cascades, so until it is shadowed every button
under a frozen form goes dead by the vendor's rule and `Disabled` is only half of what the
control prints (cases). `NsButton` and `NsLink` each cascade `false` over the vendor buttons they
draw and answer the question themselves — and `NsButton` answers it in the click handler too,
because the `disabled` attribute reaches a browser one round trip after the form starts running
and the press that beats it there still arrives at the server. `NsTitleBar`'s drawer toggle
carries the same shadow with no rule behind it: a page's title row is drawn inside whatever it
wrapped its panel in, and the way to the menu is the shell's, not the form's.

**The way out is not one of those buttons.** `NsClose` is refused for the length of the save —
the surface it would close is the one this save is about to finish — and it reads the form's word
itself rather than leaving the header X to `NsButton`'s rule and the footer Cancelar to the
vendor's, which is how the two would come to disagree. **Both faces answer together on every
surface**: an aside, a modal, a panel on the main surface, and a dialog.

**A dialog's X reaches that word through the SURFACE, because no cascade gets there.**
`NsOpenDialog` draws it in the `MudDialog`'s `TitleContent`, which the vendor renders in the
provider's tree — above the hosted component and the `NsForm` inside it — so the state travels UP
and back down instead: `NsForm` reports what it cascades to its `SurfaceContext`
(`FormRefuses` — `Disabled || IsRunning`, the footer Cancelar's own word and never the
surface-wide `HasWork`), and `NsDialogExit` re-provides it inside `TitleContent` under the same
`"ParentDisabled"` name, redrawing on the surface's own `RefusalChanged` because mutating a surface
re-renders nothing by itself. **That word has an event of its own and is not on `StateChanged`**:
it is the one thing only this X reads, a save in flight is already announced to everything that
draws a spinner as `HasWork`, and `NsForm` reports it from the after-render of the pass that
decided it — so on `StateChanged` it would redraw every page, title bar and submit on the surface
for a state change already announced, from a render provoked by a render (surfaces.md, the form
seam). `NsClose` reads one name on every surface and knows which none it is
on. **One form answers for a surface and it is the first to report**: a surface can hold a second —
a filter beside a document — while the way out is single, so a filter's own search must not freeze
the way out of the document's save. The `Surface` cascade re-provided in the same file is not the
precedent it looks like: that one originates above the X, so re-providing was the whole fix.

**Escape is the same exit's second face, and it answers the SAVE.** The vendor's
`CloseOnEscapeKey` handler closes the dialog instance directly, past `Surface.Close()` and past
every refusal drawn on the X, and with `BackdropClick` off those two are the only ways out — so
`NsOpenDialog` withdraws the key for the length of the save (`SetOptionsAsync`) and hands it back
as the opener asked for it, never as a second literal. It is withdrawn too while a dropdown, help,
hint, expander, lookup's list or text field's camera inside is open, because the innermost open thing wins Escape
([menus.md](menus.md)); that one ends at the next Escape, which closes it. It reaches the host as a call from
`NsDialogExit` rather than being read there: the dialog instance's own cascade does not reach
`TitleContent`. **Not the whole refusal, and that bound is a constraint**: a form standing
`Disabled` refuses writes for as long as its screen says so and the X greys with it, so a dialog
whose Escape went too would have no way out at all — there is no backdrop click and no Back. A save
ends; a standing refusal does not. **Over unanswered changes the key is the house's**: the vendor's
handler closes without asking, so `NsOpenDialog` withdraws it while the surface holds changes
(`NsDialogExit` reports that edge too) and answers Escape through `Surface.Close()`, which asks
the unsaved-changes question exactly as the X does
([intentional-ui-cases-controls.md](../intentional-ui-cases-controls.md), *The exit, and the dialog that ends in Cerrar*).

**An act REFUSED inside a form is refused on that form, and that one is not opt-in.** `Submits`
declares that a button drives the save; this says nothing about the save and needs no word from
anybody — an act the page runs (`GetAction`) hands its `Problem` to the form it is drawn inside,
because that is where the person is looking and the field its reason names is on screen
([forms.md](forms.md), *Placing a refusal*). It lives on `NsAction`, where the press and the form
around it are known at once and every `ActionItem` in the house renders — the toolbar's command
rows included. Not on the `NsButton` underneath, because **at a press, taking the claim is what
takes the last refusal down, and only a press of an act has earned that** — the one other moment
is an edit of the field it stands under ([forms.md](forms.md), *Placing a refusal*): the `?`
beside the act is that same button and resolves nothing (`NsHelp`). An act beside the form, one in a portaled menu, and a
handler a page draws as a bare `NsButton` instead of an `ActionItem` all keep the toast.

**A footer standing OUTSIDE the form reaches none of this**, and `Submits` is no use to it:
`NsWizard`'s Back and Next are that case, and the sequence guards them itself
([wizard.md](wizard.md)).

---

## The label, and the enum that owns it

**`Breakpoint` on `NsButton`/`NsLink`/`NsPageLink`/`NsAction`/`NsSubmit` is `NsBreakpoint`**
(`Always`, `Xs`…`Xxl`, `Never`; default `Sm`), and it is **the only thing that decides whether
the text shows** — an `IconOnly` flag would be one more knob that ends up affecting the
breakpoint anyway. There is no second knob.

- `Always` pins the label on. `Xs`…`Xxl` read as *"the label shows from this container width
  up"*: below it the control collapses to its icon alone, **and takes the same square** — a
  filled face the square, an `Inline` one the flat glyph's 44px box.
  `Never` is icon-only outright — the collapse, unconditional, with no container query written
  at all. It does nothing without an `Icon`: there would be nothing left to click.
- **Inside a footer the row outranks the word.** `.ns-panel-footer`'s own container query
  takes the label of a secondary act that has an icon under the phone breakpoint, whatever
  `Breakpoint` the page wrote, and spares the hero in both of its colours: a hero keeps its
  word at every container width whatever wide `Breakpoint` (`Xs`…`Xxl`) it carries, its label
  never folded nor its square geometry applied. `Never` is an explicit icon-only declaration
  the footer does not undo — a hero that wears it is a bare glyph. A `Breakpoint` is
  a control's own answer and a footer at that width has no room for a line of worded buttons
  ([intentional-ui.md](../intentional-ui.md), important acts sit at the bottom with text).
  **Above that breakpoint nothing takes a word**: where the acts outgrow the row the row grows
  a line instead, so an act that still carries a word on a laptop is read whole or not at all —
  save one whose word alone is wider than the row: that one holds its line and ends in `…`, and
  the whisper gives back the whole word ([styling.md](styling.md)).
- **The one exception: `NsLink`'s bare-anchor `Inline` face (`Icon` and `Label` together, no
  box) reads no `Breakpoint` at all.** That face sets no `aria-label` of its own — the word
  inside the anchor IS its whole accessible name — so collapsing it away at a container width
  would leave the anchor nameless rather than iconed. It stays on screen at every width until
  the face has a name of its own to fall back on.
- **Its own enum, not `NsSize`.** A size has no "always" and no "never", and `NsSize` is
  untouched — everything else in the app still measures in it. It is **not** statically
  imported (`Xs`…`Xxl` would collide with `NsSize`'s own), so a page writes
  `Breakpoint="NsBreakpoint.Never"` in full.
- **`NsSubmit` takes the same parameter with the opposite default (`Always`)** — a drawer
  form's save button must never be a guess. **`NsAction`'s default is `Never`** — a row's
  actions are glyphs.
- **A control whose name is not on screen whispers it after ~2.5 s of steady hover or keyboard
  focus** — one bubble in the browser's top layer, `ns.js`'s, for every face in the house
  (cases, The bubble a control whispers). There is no second tooltip path: a vendor tooltip is
  not written in the Stack's components at all. **Whether it opens is derived, never declared**:
  the bubble stays shut where the control's own rendered text already says what it would say, so
  a collapsed button, a square at `Never`, a menu's icon face, a lookup's end adornment, a text
  field's camera and a footer act the emphasis ladder un-worded all whisper by the one rule, and a button with its
  word on screen whispers only the part the word does not carry (its chord) — and not even that
  where its key cap shows it. **It closes on
  leave, press, key and scroll**, which is what keeps a name off whatever a press just revealed.
  **A refused control whispers too** — the grey pencil of a row that may not be edited, the X
  under a frozen form: that is the face with nothing BUT the bubble to say what it is. The
  vendor drops hit testing on a disabled control, so the stylesheet hands it back to whatever
  declares a bubble, and to every boxed face with a label span (a tracked form's submit with no
  `Label` arrives refused, its word cut), and the refusal stays the `disabled` attribute's — which is the one the
  browser enforces: hover reaches a refused control, a press never does. A refused face
  therefore declares no ripple, the vendor's one answer to a press that would outlive both.
- **A glyph that is a button is named, wherever it sits.** Not only a control the house draws:
  a vendor part the Stack configures counts too, so `NsAutocomplete` hands its end adornment a
  name (`AdornmentAriaLabel`) the way `NsActionToolbar` hands the kebab one. The test is the
  button, not who rendered it. **Two sweeps hold the rule**: every `NsButton`, `NsLink` and
  `NsMenu` handed an `Icon` writes a `Label` (`NamedGlyphTests` — those three draw a glyph of
  their own, every other face in the house being one of them underneath), and every act built
  with `GetAction` has its `Actions.{Name}` text in both languages (`ScreenStringTests`, both enforced in the products' repository) — with
  none, `ActionItem.GetLabel`'s last resort is the handler's own C# identifier, so the glyph
  wears `MarkGiven` and whispers it. Their bound is what no static reader can see: a name a
  vendor part carries itself, a name built at runtime, a face composed as child content with no
  `Icon` beside it (an `NsLink`'s glyph, an `NsMenu`'s `Content`) — which is a face the markup
  cannot tell from a worded one — and an `ActionItem` built by hand, whose `Name` is a literal
  the caller chose rather than a handler's identifier.
- **The bubble's text is `data-ns-whisper`**, which `NsButton`, `NsLink` and
  `NsSegmentedControl`'s options write from `Label` (and the chord where there is one) on every
  `As`, beside the `aria-label` that stays the bare name. A control handed no `Label` declares neither: a glyph-only face is a bare glyph to the
  pointer and anonymous to a screen reader, and a boxed face with a word in its label span
  whispers that span's words once they are cut or hidden, which still names it to the pointer
  alone. **`NsSubmit` names itself with its CONTENT and must stay at `Always`** until it is
  given a name it can restate.
- **A worded button that answers a chord shows it after its word only where the page asks**:
  `KeyCap` on the control (`NsButton`, `NsSubmit`, the worded `NsClose`, the chromed face of `NsLink` and `NsPageLink`),
  off by default and chosen control by control, because a shortcut shown everywhere is noise —
  the answer, the whisper and `aria-keyshortcuts` do not depend on it. The cap is a key cap in the
  button's own ink, drawn from the window's phone line up (styling.md, *The
  window*), never for a finger, and in the platform's spelling (⌘ for a Ctrl chord on a Mac). It is `aria-hidden` and holds no text, so
  the name and the button's words stay the word; a glyph-only face, a worded anchor and a row's
  act (`.ns-row-submit`, whose cell is sized to its word) keep the chord in the whisper and
  `aria-keyshortcuts` (cases, *The chord on a button's face*).
- The honest cost: hover is a pointer's, so on touch a collapsed button is still a bare glyph
  — **it suits universally-read icons, not obscure domain actions** (cases). **`NsChip` is the
  one exception**: a touch tap on a chip with a `Tooltip` opens its whisper at once, through the
  same bubble, its sentence a link to the chip's `Href` where it has one and its scheme is one a door opens (cases).

---

## Contributed actions

The mechanism that lets an app enrich a kit's screens without owning them (Optical adds
"Prescriptions" to Directory's Parties grid). **The contribution point is an outlet: a component
the projection's owner founds to name the slot** — `PartyRowOutlet` in Directory's Shared —
mounted wherever that kit shows the projection. **The outlet is a slot per *meaning*, not per
screen**: one outlet can be mounted by many pages, and founding a second for the same projection
requires differing semantics (naming.md). **No string keys, ever.** The outlet exists because
the projection cannot carry UI: `PartyRow` is Sdk, and the Sdk stays vendor- and UI-free.
**Data, not handles**: an outlet parameter is something a contributor reads, never a component
reference or a refresh callback — "something changed" is an event (`PartySaved`).

### `ActionItem`

- `ActionItem` (`NSail.Components/Actions/`): `Name`, `Icon`, `Weight`, `Group`, `Heading`,
  `HeadingIcon`, `Disabled`, `Running`, `Severity`, `Writes`, `As`, and exactly
  one of `PageType` (+ optional `Parameters`/`Target`), `Url`, `OnClick`, `Menu` or `View`. A page's URL
  derives from the route table at render. **Links render as real anchors, commands as buttons**
  — the golden rule at the model level. **`Url` is the one written address**, for a destination
  the route table does not hold (a document the host serves outside the router, another site):
  it opens in a new browser tab whatever `Target` says, since no surface of the app can hold it,
  only where `WebAddress.IsNavigable` admits it, and it is never asked of the page gate. The
  toolbar draws it as an anchor on the row and as an anchor row in its kebab, and an
  `NsMenuItem` as an anchor row ([menus.md](menus.md)); one `WebAddress.IsNavigable` refuses is
  withheld from both faces, before the toolbar's cap, so the row and the kebab never answer the
  same item differently; a presenter that draws only commands
  (`NsAction`) does not honour it. Like any destination it writes nothing, and its item says so
  (`Writes = false`) or a form that refuses writes withholds it. **`Menu` is the third kind of
  act: offering a CHOICE** rather than a destination or a deed — a `RenderFragment` the host
  renders in an `NsMenu` anchored on this item's own face ([menus.md](menus.md)).
- **`View` is the fourth kind: a view the presenter DRAWS IN PLACE** — a wallet's QR, a reader's
  wait, inside the card that offered the act, with no surface opened over it and no address
  changed. A `RenderFragment<ActionView>` the contributor's own kit builds, for the reason
  `Menu` is a fragment. The presenter hands it an `ActionView`: the values it adds at that
  moment (`Values`, `Get<T>`), the way a presenter adds query values to a page's address, and
  `End()`, which the view calls when it is done or cancelled and which hands the presenter back
  what it showed before. **A view ends through `End`, never by closing the surface it sits in**
  — the surface is the presenter's, not the view's. Gated like a command: no page to ask, so the
  contributor decides (`CanSend`). **Drawn, not ruled, like `Heading`: no Stack presenter draws
  it** — the toolbar (row, kebab and door), `NsMenuItem` and `NsAction` withhold the item, the
  toolbar before its cap, so none draws a dead act; the presenter that draws in place is the
  kit's. `Writes` and `Disabled` keep their meaning: that presenter withholds a writing act
  under a form that refuses writes and does not draw a disabled one.
- **`Writes` is whether this act changes what the form around it holds** (default `true`): an
  act drawn under an `NsForm` is a way IN unless it says otherwise, and a form that refuses
  writes — `ReadOnly`, `Disabled`, or frozen for the length of a submit — withholds it. The act
  that must survive there declares `false` once on its own item and no screen ever names the
  cascade: `GetLink` emits it (a destination writes nothing), `GetAction` takes it as
  `writes: false` (a probe, a WhatsApp door). It is on the item and not on `NsAction` because the
  toolbar renders a contributed act and forwards no parameter of its own (cases). **A menu row
  answers the same word**, and the face that opens it answers `NsMenu.Writes` beside it — the one
  place the word is a component parameter, because a hand-drawn menu carries no item of its own
  ([menus.md](menus.md)).
- **`Severity` is the STATE the act is about, never its intention**: the status channel's own
  vocabulary (`NsStatusText`/`NsStatusDot`), painted on the glyph by the toolbar from the same
  classes a word would wear — **not an `As`**, because an act is `Danger` when it destroys
  something and never because what it reports is bad news. It is what lets one contributed verb
  say which of several states a row is in where the cell has no room for a word. Unset is the
  ordinary ink, which is every act that reports no state.
- **`As` is the act's intention, drawn as a fill only where the toolbar draws buttons**
  (`Buttons`, below): `Default` unless named, and an icon row or a merely worded one draws no
  fill, since a glyph has none to carry it. **`Danger` is the exception that reaches every
  presenter**, because destroying something is what the act IS and not a look: the icon row
  sets it apart like Delete and the kebab's row wears the error ink (*The verb that destroys*,
  below). **`Main` stays one per surface** (One button) and the toolbar does not police it: a
  contributor names it only where its act is the surface's.
- **`Running` is the act's work still going, by the page's own state** — a task still on the box
  long after the click returned. Beside `Disabled` because it is state the page sets on the
  item, and every presenter that draws it as an act honours it: `NsAction` draws the face of a
  click in flight (`NsIcons.Progress` turning, the loading word, disabled, and a press never
  reaches `OnClick`), the toolbar carries it to its leading items and its door (a running
  link draws that command face, not an anchor), and a kebab row turns its glyph and is
  disabled. An item with a `Menu` is drawn as that menu and ignores it: a menu offers a choice
  and starts no work. The page hands a new item with `Running` false when its state says the
  work ended. **It is not the click's own moment**: `NsAction` holds that by itself, for as long
  as `OnClick` runs, and a page sets nothing for it.
- **Link actions are gated by the destination page's own authorize attributes**, through the
  same single gate the nav menu and a lookup's create entry use, so a hidden menu entry, a
  hidden create entry and a hidden row action never disagree. **Command actions carry no gate**;
  the contributor decides with **`NsPartial.CanSend<TMessage>()`** — synchronous and optimistic:
  no policy for the key hides the control, field constraints are not read, the server's gate
  stays the one that decides, and a host with no security registered answers yes — which is
  what lets one card serve the counter and a read-only portal off one allow list.
  **It hides an act whose message the caller was never granted, and nothing else**: where the
  same message is granted to both callers and only one of them may press it — the subject is
  the reader's OWN record rather than somebody else's — the allow list cannot tell them apart
  and the act needs a gate that says so: `NsPartial.CanSend<TMessage>(field, subjectId)` where
  the difference is a party or organization pin (permissions.md, The client consumes policies),
  the product's own where it is not (Optical's clients page: a warranty claim).
- **`Heading` is the heading an act sits under, for a presenter that draws its acts as a
  grouped list** — a card of ways to pay, one heading per provider, where the ways arrive from
  contributors that must not name the provider to the card. It is a string key, like
  `SettingsItem.Group`, because contributors that know nothing of each other join it; its label
  resolves as `Actions.Headings.{Heading}` at render (then the raw key), never a string the
  contributor wrote, and `HeadingIcon` is its glyph, the last one contributed winning, the
  convention `SettingsItem.GroupIcon` keeps. `ActionHeading.Of(actions)` hands the presenter the
  headings in the order each first appears, each with its acts; an act with no heading is the
  presenter's to place. **No Stack presenter draws a heading**, and the kebab neither rules nor
  moves on it — the presenter that groups is the kit's.
- Labels resolve as `Actions.{Name}`, then — for a link — the destination page's own title, then
  the raw name; so moving a row's `NsPageLink` into an `ActionItem` writes no string. Pass a
  `name` only where the row reaches that page for a meaning its title does not carry.

### The outlet, the contributor, the presenter

- `NsActionOutlet<TOutlet, TModel>` (self-typed) is the base: takes `Context`, resolves
  `IActionContributor<TOutlet>` from DI, applies the gate, sorts by `Weight` (ties keep
  contribution order), exposes `Actions` and `Resolving`. **Every contributor is asked before
  any of them answers**, so two slow ones cost the slower and not the sum; the answer is
  guarded by the ask it came from, so a `Context` that moves mid-flight drops the one that was
  in flight for the model that left. **A contributor that throws is left out**: it is logged, its
  own items are dropped, the rest of the cell draws and `Resolving` clears — one failing
  contributor never reaches the page's error boundary. **No markup.** A kit's outlet is one file
  (`@inherits NsActionOutlet<PartyRowOutlet, PartyRow>`) delegating to a presenter and handing
  it **both** halves of what it resolved —
  `<NsActionToolbar Actions="Actions" Resolving="Resolving" …/>`, which
  `ActionOutletPresenterTests` (enforced in the products' repository) holds every outlet to; the host mounts
  `<PartyRowOutlet Context="row" />`. A host that folds its own label when the outlet turns
  out empty (a drawer group with no children takes the same call) reads `HasActionsChanged`,
  fired once with whether any contributor answered — never polled, since the outlet already
  knows the moment it does (the Documento row on `TicketPropertiesPage`).
- `IActionContributor<TOutlet>.GetActions(outlet)` — reads the outlet, decides, returns. **No
  I/O per call** (outlets render per grid row); it never operates the component it was handed.
  **A static render pass awaits the ask** — the loading mark is the interactive pass's answer,
  and a prerender holds the page's HTML until the contributor answers (a 4 s contributor on the
  ficha moved the prerender from 0,2 s to 4,1 s; a grid's rows arrive after the prerender, so no
  row outlet is in it). Contributor classes are named by the contribution alone (`Actions`, or
  `Contributed` when one feature implements more than one contributor interface), live in the
  contributing feature's folder (structure.md, A contributor lives with the feature that
  contributes it), and register with `services.AddActions<Prescriptions.Actions>()` — one call
  registers every interface the class implements. **No delegate/lambda form — one mechanism.**
- **The presenter renders the whole cell**: `NsActionToolbar` shows the first `MaxVisible`
  (default 3) as icon buttons at one size, the rest in an overflow kebab, nothing for an empty
  list. **That kebab is an `NsMenu` like any other**, so the Stack names the vendor's popup in
  one place ([menus.md](menus.md)) — and it is NAMED like any other, carrying the house's word
  for an overflow, so no grid offers a button a reader meets unnamed. **That one size is the
  house's ordinary icon action (`Md`)** — the flat glyph's box, the same one a page's own
  icon-only `NsLink` renders at `Inline`, so a toolbar and the flat links beside it agree
  without any of them naming a number. A filled square is not that box: it is the worded
  face's height ([styling.md](styling.md)), which under a fine pointer is shorter than the flat
  glyph's 44px, so a row that has to stand straight pairs a square with worded buttons and a
  flat glyph with flat glyphs. A
  grid's action column compacts the *padding*, never the glyph: **a passive label must not
  outweigh the controls that act.**
- **A host whose own acts are buttons asks for `Buttons`** — a dialog's footer, a row of
  `NsButton`s: every page act and command is then the same filled button, worded at every
  width unless the host also sets a `Breakpoint` (which wins), at its item's `As`, a link still
  an anchor and a command still a button, spaced like `NsButton`s in a horizontal `NsStack` at
  `Gap="Sm"`. Without it a contributed act beside filled buttons reads as a second, smaller
  style. `Breakpoint="NsBreakpoint.Always"` alone words the flat rung and stays as it is; the
  gate, the cap, the kebab, `Writes` and `Running` answer the same under either. **`Severity`
  stays on the glyph**: on the neutral fill `ns-mud.css` restates the tone on the face's icon,
  never its word, which in light Warning would read under the body floor on the fill. A `Main`,
  `Danger` or `Important` fill keeps its own ink, since the fill is its rank and the ink is that
  fill's pair, and a face with no icon has no glyph to carry the tone.
- **The toolbar does not resolve or contribute; it DOES gate what the host handed it** —
  authorization, and the form's word about writing — and **both gates run before it counts**: an
  item dropped after the cap would spend a visible slot on nothing and leave a kebab opening on
  an empty list. **It reserves its slots** (`--ns-action-slots`), so the icons after it and the
  rows above and below never move (cases) — the reserve is the column's geometry, not a count of
  what rendered, so a form going read-only never moves it.
- **While the outlet is still asking, the slot its first contribution will fill carries the
  loading mark** — `NsIcons.Progress`, at the slot's own box, standing before the door so
  the row's fixed target does not move when the verb replaces it. Nothing else waits for it: the
  host's `Leading` and `Door` are drawn from the first frame, and an outlet whose
  contributors answer without yielding never draws the mark at all. **That mark is a different
  moment from a verb's own call in flight**: this one is the outlet still deciding whether the
  verb exists at all, before there is a face to press; once a verb is drawn, pressing it is
  `NsAction`'s own moment and `NsAction` carries its own `NsIcons.Progress`, in the verb's own
  glyph slot, for as long as that click's `OnClick` runs — the two never overlap and neither
  stands in for the other. A verb the page holds `Running` wears that same face past the
  click, for as long as the page's state says its work goes on: the third moment, and the only
  one a page sets.
- **A page's own row actions are `ActionItem`s handed to the same toolbar** — `Leading` for its
  verbs, `Door` for the row's fixed target, built with `NsPartial.GetLink<TPage>` or
  `GetAction`. **Never markup beside the outlet.** **The cap is the cell's**: `MaxVisible` bounds
  host verbs and contributions together, the door outside it. The page still decides when the
  contribution point exists — a create form doesn't mount an outlet, so contributors never see
  unsaved models.

---

## The action cell of a grid row

The rules — one action cell per row and it is ONE toolbar, the door last, three verbs
visible — are the core doc's. How the cell composes:

- The page hands its fixed verbs in as `Leading` and its door as `Door`; the outlet,
  where the row has one, passes both through to the same toolbar. **The cell right-aligns and
  the toolbar packs to its own trailing edge** (cases).
- **The door never counts against the cap and never folds into the overflow**, because
  anchoring it there is what gives muscle memory a stable target while the variable verbs grow
  leftward.
- `MaxVisible` (3) bounds the whole cell: the host's `Leading` first, ordered among itself by
  `Weight`, then the contributions in the order the outlet resolved them, and whatever exceeds
  the cap falls into the overflow. That is the valve that makes contribution scale — a kit
  contributing a rare action never widens a row. The kebab only exists when there is a
  remainder, and it counts as a slot.
- **`MaxVisible="0"` is the honest end of that range, not a trick**: the cell becomes the
  door and the kebab, `[✎][⋮]`, and the reserve still comes out right because the door
  was never inside the cap. It is what a list says when **one** verb is worth a box of muscle
  memory and everything else — the page's own and every contributor's — is worth a menu row
  (Personas). The cap is the host's, so it reaches the toolbar through the outlet's own
  `MaxVisible` pass-through; a contributor never sets it.
- **`ActionItem.Group` is affinity, and the kebab is ruled where it changes**: the toolbar
  draws an `NsMenuDivider` between two *consecutive* overflow items that do not share a group,
  never at either end of the menu and never when the whole menu shares one. It groups nothing
  and sorts nothing — `Weight` is still what puts a family in one run, and the rule only
  reports what the order already says. **It is not `Heading`**: an affinity is ruled, never
  named or drawn; a heading is named and drawn by the presenter that groups, and rules nothing.
  - **The type is any enum the caller owns** (`group: Affinity.Standing`). The Stack names no
    affinity of its own — an affinity is domain vocabulary — and typing it as an enum instead
    of an int is what keeps a page from writing a number nothing explains. `NsPartial.GetLink`
    takes it as `group:`.
  - **Unset is "the rest"**, which is the whole reason contributions need no change: a kit that
    knows nothing about the host's families lands on the far side of the rule by declaring
    nothing.
- **The row's door defaults to `NsIcons.ChevronRight`, decided by the toolbar, not the page.**
  A `Door` made by `GetLink<TPage>()`, or one carrying a `Url`, with no glyph draws the chevron,
  disabled or not, and
  an `NsCard` `Door` wears the same one, so no page names it and one line changes every grid. A
  glyph passed is drawn as passed: the lápiz of a row with no ficha stays. The magnifier is
  `NsAs.Filter`'s glyph; one glyph never means both "run the filter" and "open the row". A
  `Door` that carries its own `Content` (an avatar) keeps it.
- **A row that words its acts keeps its door a glyph.** The toolbar's `Breakpoint` words the
  verbs and never the door of a grid's action cell (`NsTd` tells the toolbar it is in one) —
  the door as above, a page or address that wears the chevron or the glyph passed: the door is
  the target every row holds on one x, and a word there wraps. Its name stays its accessible
  name and its whisper. Outside that cell a worded toolbar words its door too (a header's
  labelled outlet).
- **The reserve is a floor; a worded row's words are the column's width.** While an act's word
  shows, the column is as wide as the widest row's words, door and kebab, and each word reads
  whole with no `…`; the data columns are what give way. Below the act's `Breakpoint` the word
  folds to its glyph (a command's: a page act's bare anchor reads no `Breakpoint`, *The label,
  and the enum that owns it*) and the column is back at the slot reserve, so a grid that words
  its acts from `Lg` up adds no width under that. An icon-only row (`Breakpoint` unset)
  reserves exactly what it always did. Stacked under 960px the card takes the cell whole, with no reserve.
- **The verb that destroys never sits at the plain `gap-1` from its neighbour.** An act destroys
  when its item says `As = NsAs.Danger` or carries the Delete glyph (`item.Icon ==
  NsIcons.Delete`): every `GetAction(Delete, row, NsIcons.Delete)` already passes the house's one
  Delete icon, so the separation reaches every row that calls it today, nothing to change at the
  call site, and an act no glyph names (cancelling an order) says `Danger`. Skipped when the act
  is the row's only visible one — there is nothing beside it to separate from. **The kebab reads
  the same rule**: an act the cap folds out of the row is drawn in the error ink there
  ([menus.md](menus.md), *Rows*), so the strip and its menu never disagree about one item.
  `Severity` never makes an act destructive.
