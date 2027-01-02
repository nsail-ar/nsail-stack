# Layout components and styling

How the layout components are parameterized, where a class may live, and how a rule measures a
*container* instead of the window.

The rules that decide the shape of a screen — no stylesheet tree shadowing the DOM, components
lay themselves out, pages never write div soup, responsive is measured per surface — stay in
[intentional-ui.md](../intentional-ui.md). The record is in
[intentional-ui-cases-shell.md](../intentional-ui-cases-shell.md) under *Layout and styling rules*; a rule
marked *(cases)* has its story there.

---

## Grid, stack, growth, scroll

- **Grid vs Stack**: `NsGrid`/`NsItem` is the grid for forms — a flex-wrap band
  where each item declares its **width nature, never a fraction** (the core doc's *Form
  density*); there are no column spans and no `.ns-col-*` rules. `NsStack` (`Horizontal`, `Gap`,
  `Margin`, `Align`, `Justify`, `Grow`, `Scroll`) is for 1D flows; both axes share `NsAlign`.
  **`Grow` is a field's other honest width — open-ended text (a name, a description, a search)
  fills the rest of the line.**
  - **The content width is a cap the container decides**: 14rem, or half the line less the gap
    where half a line is narrower than that, so two content-width fields always share a row in a
    448px aside and nothing moves on a surface wide enough for two at 14rem. Under two fields at
    the growing basis — the phone — the cap lifts and each field owns its row. `--ns-field-width`
    (`NsItem Narrow` 6rem, `.ns-field-money` 10rem, `NsItem Wide` 20rem) is a field's *own*
    width and is never capped: it is what a label or a select's option too long for half a line
    asks for (a label too long for ANY width the field can take wraps onto more lines in its own
    box and never ends in «…»; the wider nature stays the first answer), and `.ns-field-money` is
    the other direction — a **block** of money figures read together (Cerrar Caja's four) at the
    same 10rem `.ns-money-slot` calls a price's own, so four
    share one line instead of three sharing it and the fourth taking a row the content under it
    needs. A lone importe among fields of other kinds stays at the family's 14rem. Inside an
    **add row laid out beside a table** that width is read as a ceiling rather than a starting
    width — the row seats its line on its own floor and the field grows back to what it declares
    (the mirror, below) — which is the only grid that reads it that way.
  - `.ns-field-pair` raises a `Grow` item's basis to 32rem — two blocks of fields (a job card's
    eyes) pair only on a line that seats both as rows, and stack below it; `.ns-heading-row`
    gives such blocks' headings one height (a checkbox row's), so the fields under them start
    level.
  - `.ns-money-slot` holds a price at `--ns-money-slot`'s 10rem beside the article it prices in
    a horizontal `NsStack` — a token because a sheet's add row ends in that slot and the column
    reserved under it spends the same figure from outside the row (the mirror, below). A
    column with `Format=ExportFormat.Money` wears `.ns-col-money` on its `NsTh` and `NsTd`: no end
    padding, so the header and the figures under it share one right edge, the column's. In a
    mirror's last column that edge is the price field's: the reserve beside the slot (the act and
    a gap) stays as end padding, and a cell that saves its own entry seats its save glyph
    (`.ns-title-icon-slot` after the `.ns-money-slot`) inside that padding, so the field keeps
    the whole slot.
    `.ns-field-slot` is the other half of that row — a field laid out by hand reading the same
    `--ns-field-width` the grid's items read, so `ns-grid-item-wide` (what `NsItem Wide` renders)
    means 20rem wherever a field is placed (a job card's Armazón, which spans the whole card's row and is
    not the whole card's business).
  - `.ns-select-gutter` mirrors a selecting `NsTable`'s own checkbox column width, by hand, on
    a persistent add row laid out beside the table rather than inside it — so the row's fields
    start under the table's own columns instead of its leading edge. Hidden wherever `NsTable`
    itself stacks — below its window width (`Breakpoint.Sm`) or its container's — where there is
    no checkbox column left to mirror. `.ns-row-submit` marks a submit act that shares that same
    row with labeled fields instead of sitting in a form's own footer, so `align-items: flex-start` would otherwise
    leave it floating on the fields' label gutter rather than reading as their row partner.
    A list's filter submit (`NsSubmit As="Filter"`) is the same partner with its own mark,
    `ns-filter-submit`, put there by the component: `.ns-row-submit` also keys the add row's
    floor and would resize the filter's fields. Its cell is the button's own width, not a field's,
    so it wraps only when the line truly has no room for it.
    **`.ns-row-submit-gutter` is the mirror at the other end**, and goes on the `NsTable`: the
    add row ends in that act where the rows below it end in a cell's padding, so the table's
    **last column** is pinned to what the add row spends from the trailing edge inward — the
    last field's `--ns-money-slot`, the grid's gap, the act cell's `--ns-add-row-act` and the
    cell's own leading padding, every width of it the row's own declaration read from outside
    the row, so neither end can be moved alone. A specified width is the column's own in an
    auto-layout table and takes none of the surplus, so the data column beside it ends up
    exactly the width the add row's `Grow` takes. Dropped at the same stacking width, for the
    same reason. The two agree at every width where the add row is **one line**, and only
    there: the grid wraps before anything in it shrinks, so once the window stops affording
    what the items declare, the act drops to a second line and leaves the last field at the
    row's own trailing edge instead of over the column. No reserve can answer that — the wrap
    is the row's own arithmetic — so **the row declares what its items are worth** rather than
    taking the field family's defaults, which were never sized for five of them on one line.
    What it spends on itself is **one figure, 7rem**, and it is a BASIS and not a width:
    **the floor is what the wrap is decided on, not what the items are left at**. Flex seats a
    line on the basis, so declaring it there is the whole of what one line costs — and both of
    the row's open items read it, the open-ended one as its `Grow` basis (which for `Grow` is
    also its min-width, and so is the wrap floor itself: that field is the row's honest absorber,
    since every pixel past the floor is already its) and the bounded one as its own
    `flex-basis`, from which it then grows back to the width it declares for itself — the
    family's 14rem unless it says otherwise — out of whatever the line has over the floor,
    sharing that surplus equally with the open-ended one until it reaches that width and stops
    taking any. So the narrowing is spent only where the window is actually short of it (7rem
    reads two or three characters, which a unit like "Esf -1.00 / Cil -0.75" is not), and from
    1168px of window up — 856px of content, the claim plus twice the bounded item's own
    difference — the row renders exactly as it would with no floor at all. The growth is free to
    the mirror, which is why it is the shape to spend: the items after the bounded one are
    declared widths that neither grow nor shrink, so the row's last field sits the same distance
    in from the trailing edge however the surplus before it was split. The figure is declared on
    the grid that spends it, the way `.ns-field-money` declares its own, and the bounded item's
    rule inherits it from there; only the act's **cell** is a token, because the reserve is the
    one reader outside the grid — which is what makes a width this file's business rather than
    one row's. That cell is also the one term not free to be as narrow as its content reads: a
    field's min-width is `min-content`, so a cell declared under the act's own word grows back
    to it and parts the mirror — which a browser's mirror walk is the only reader of; so the act
    paints no key cap after its word (actions.md), which the cell has no room for. The floor
    the sum has to clear is the width `NsTable` stops drawing columns at, since below it both
    halves are dropped anyway — 961px of window, 649px of content once the shell takes its
    312px. Five items (the gutter, the `Grow` basis, a unit picker, the price slot, the act
    cell) then claim 632px of it and four claim 504px, so the band has a floor and not an
    exception. Keyed off `.ns-row-submit` rather than a class of the row's own, so no row can be
    given the act without the floor that affords it — and **released below the window the mirror
    itself is dropped at**, each rule releasing what it declares, where the row is a stack of
    lines with no column to line up with and a width answering a desktop band's arithmetic would
    only narrow a phone's fields for nothing.
    A **boolean control** is the same mismatch and takes the same answer: it draws neither the
    label gutter nor the outline its row partners draw, so `NsRecordState` and `NsCheckBox` mark
    their own control (`ns-record-state`, `ns-form-check`) and the grid lines it up with the
    neighbour's INPUT, not the row: the field's own 8px label gutter above and a 40px box the
    control is centred in, so a neighbour with a hint under its box — which makes the row taller
    than the input — does not pull the check low. The mark is on the component, not on the grid,
    and the selector reaches a DIRECT child only, so a check nested in a stack
    beside an `NsHelp` owns its line already and is left alone.
    An open `NsListEditor` row's fields box is top-aligned too and gives a boolean control
    among labelled fields the same geometry, reached the same way: the labelled class off the
    field's root, the box's direct child.
    **The `?` beside a labelled field in a top-aligned row** is the same partner: whatever renders
    the `.ns-help` root (`NsHelp` and the components built on it) after a field with a label — or
    after a wrapper holding one, or after `NsSelect`'s key span (`.ns-select-keys`, drawn with no
    box of its own) around the vendor's wrapper holding one, or past what the house draws in the
    field's under-field zone as its siblings (the hint or the refusal's described twin, a
    password's strength bar, an empty picker's door) — in a horizontal row aligned to the start
    takes the field's 8px gutter and a 40px box its glyph is centred in, so it sits on the input
    whether a refusal is drawn under the field or not. The labelled class it keys on rides the
    field's root, the row's direct child, its child, or for `NsSelect` its grandchild through the
    key span. Keyed on the
    vendor's `align-start` and on the labelled field, so a centred row, a column, a `?` beside a
    boolean control and a row's second `?` keep their place. A product
    that top-aligns a row of fields writes `Align="NsAlign.Start"` and nothing else.
  - A field cell whose content draws nothing (`StoreSelect HideLone`) collapses.
- **`Gap` and `Margin` read off one `NsSize` scale** — room *between* children and room *around*
  the block, asked for the same way, so a page that wants a logo to breathe writes `Margin="Lg"`
  rather than a spacing class.
- **`Grow`** makes a component fill its flex parent: default **true** on page-level fillers
  (`NsContainer`, `NsCard`, `NsTable`), **false** on local arrangers (`NsStack`).
- **`NsContainer` stacks by default** — two blocks a page renders in it sit one above the
  other; a caller that wants a row asks with `Horizontal`, the same word `NsStack` uses, and
  no caller does yet (cases).
- **`Scroll`** (`NsStack`, default false) makes the stack the scroll owner of what it holds.
  Pairs with `Grow` — grow to the surface, scroll inside it.

---

## Cards, panels and the scroll owner

- **Card chrome**: `NsCard` carries the vendor's elevation 1 and **no border of its own**.
  Elevation's own ring IS the edge: `BuildElevations` casts a 1px 6% white ring at every level,
  which in dark reads as the lit top edge and in light falls away over a white surface leaving
  the shadow to do the work. With the canvas sunk a real step below the surface in dark
  ([branding.md](branding.md)), a border on top of that ring would be a third edge saying what
  two already say.
  - **ONE FRAME PER TABLE: a table inside a sheet is flat on it.** A `MudTable`'s root is itself
    a raised sheet — `Surface` for a fill, the house radius, elevation 1 and so that same ring —
    so an `NsTable` placed inside an `NsPaper` or an `NsCard` (every lines editor, the Venta's
    Artículos) framed one thing twice. Inside one it drops its fill, its radius and its lift and
    the enclosing sheet is the edge. **Derived from where the table stands, never asked for**:
    the two sheets carry `ns-paper`/`ns-card` for exactly this, so no page decides it — a
    parameter would be nine call sites agreeing and a tenth forgetting. **A table standing alone
    keeps its own frame**, which is what makes a list page's grid read as a card: `NsPanel`
    paints nothing of its own (`--ns-panel-surface` is the canvas), so the table's sheet is the
    only one there.
  - **A plain group of fields is not a card.** `NsCard` and `NsPaper` paint a ground of their
    own — [branding.md](branding.md)'s inherit-the-ground condition, the one that keeps main and
    aside two close tones — so the sheet belongs to a section that earns separation FROM its
    siblings, never to a document's leading fields wrapped for a background alone: a header of
    Party and Fecha standing in its own `NsCard` ahead of the lines below frames the fields twice
    the moment the page opens in the aside, whose own ground already carries that lift. The
    fields sit directly in the page's `NsGrid`, and whatever says the document's subject —
    their own order and width — says it without a sheet under them.
  - **A card's ink is `TextPrimary` and its title's glyph steps down to the muted rank** —
    `.ns-card-header .mud-card-header-content .mud-icon-root` → `TextSecondary`: the word is the
    heading and the glyph names what the card is about behind it, so a home full of headings has
    one voice leading each, and the window title's own glyph reads the same var at its own slot
    (`.ns-title-icon-slot`) — **except while that slot holds the loading spinner instead of the
    page's own glyph**, where `:has(.ns-spin)` takes it to `Primary`: a working window has to be
    SEEN working, and the idle glyph it replaces must not compete with the title. The rank is
    *stated* even though the vendor's default resolves the same today — a rank nobody wrote is a
    rank a vendor bump moves in silence.
  - **A card header is ONE ROW: the title at the head, every act end-aligned at the tail** — the
    card's own and the dashboard's door alike, at the same box. The door is drawn by `NsCard`
    from a cascaded `CardDoor`, in the vendor's own header-actions slot and opening on `Main`, the
    one target every door carries ([actions.md](actions.md), [hosts.md](hosts.md)); **nothing is
    positioned absolutely against a card**: the door is a button among the card's own, and it
    wears its own intention's ink. **The header compacts its block padding, never its acts** —
    `.ns-card-header` halves the vendor's block padding on every card (`ns-mud.css`), so a header
    sits close to its square rather than doubling it; the squares keep their own size — the
    worded face's height, and the touch floor — and the inline padding keeps the title in line
    with the content.
  - **A card with no title draws no header at all** — `NsCard` renders the box only while
    `Header` (or `Door`) is non-null, so a titleless card never pays for a near-empty row above
    the content for its lone act. The act rides the content instead, as the sibling of whatever
    it acts on inside a horizontal `NsStack` (never inside an `NsGrid` — that band wraps,
    which would drop the act under the fields), so the row stays at the fields' own height and
    never owns a row of its own (a job card's delete beside its Receta/Medida line).
  - **A glyph inside the content is a different slot and inherits none of that rank**: a mark
    that reports a state takes the status channel's own tone (`NsIcon Severity`,
    `.mud-icon-root.ns-status-text`), which is what a card says a warning with instead of a block
    of colour behind its words. The tone is restated against `.mud-icon-root`, which paints every
    icon the vendor's action ink at the same specificity.
- **`NsPanel`** is what a page rendering inside a surface uses instead: the same
  Header/Content/Footer anatomy, chromeless — content grows and scrolls, the footer an
  end-aligned action row pinned at the bottom. **One padding source per surface**: each host pads
  its own content.
- **`NsExpander` is a line that is always on screen and the detail behind it** — `Summary`,
  `Detail`, and a chevron that is the whole of its API: no `Open` parameter, because a
  disclosure nobody opened is closed. **The detail opens ABOVE the summary and out of the flow**,
  which is what makes it the control for the strip at the foot of a surface: opening downward
  there would open off the screen, and taking room in the flow would grow the one row a phone can
  least afford. It is a block of its own width — 22rem, growing for content that needs more and
  capped at the viewport — never the strip's, which is whatever the acts beside it leave. **The
  detail stays in the document while it is closed** (hidden by `display:none`, so it leaves the
  accessible tree): what the summary states is derived from what the detail holds — a total off
  the block of figures behind it — and a field torn out of the document takes its registration in
  the surrounding form with it, the trap `NsTabs` answers with `KeepPanelsAlive`. `NsHelp` is the
  opposite answer to the opposite case, and correct there: a paragraph nobody asked for yet is
  not in the document at all.
- **`.ns-disclosure`** (`ns-mud.css`) is the other disclosure: **a field revealed UNDER its line,
  in the form grid's own flow**, for a field that has to be read beside the one above it — where
  the expander's sheet would cover exactly what is being pasted next to it (ARCA's Clave privada
  (PEM) under its certificate). It is not a component: the line is an ordinary `Inline` `NsButton`
  carrying its own word with `Expanded` — the state a disclosure trigger owes is `aria-expanded`,
  which that parameter is — beside an `@if` that renders the field's `NsItem`, and the
  class is only the chevron's two states and the sentence case a face that is read rather than
  pressed needs. Choose it over `NsExpander` wherever the detail is a field in a form and nothing
  above the line derives from what it holds; closing it withdraws the field from the document, so
  the screen clears what was typed rather than let an invisible value ride the next save.
- **`.ns-footer-action-row`** (`ns-mud.css`) is the opt-in for a footer whose own group of acts
  does not fit beside a summary it carries: under the narrow-footer breakpoint it drops that
  group to a line of its own whether or not it would have fitted, so the figure keeps the first
  line alone (WorkOrderPage). Opt-in, so a footer that never splits its own group (Nueva Venta's
  one-line footer) is untouched. **The group also wraps inside itself, at every width**: a group
  of worded acts can outgrow even a full-width line, and the alternative there is the squeeze
  the footer's row wraps to avoid ([intentional-ui.md](../intentional-ui.md), important acts sit
  at the bottom with text).
- **`NsPaper` is the bare sheet a SECTION sits on** — `Outlined`, `Elevation`, `Class`, and no
  Header/Content/Footer anatomy: what a lines editor or a step's optional block rests on where a
  card would claim the surface. It composes its `Class` over its own base like every other
  arranger.
- **`NsInfoPanel` is the one surface for loose facts** — `Layout` (`NsInfoLayout.Facts`, the
  default, or `List`), `Severity` (`NsSeverity?`, null the neutral), `Title`, `Label` (required),
  `Actions` and `Class`, composed over its base like an arranger's; each fact is an `NsFact`
  (`Label`, the value as its content, drawn as a `dt` and its `dd`), and anything else in the
  content is a line that is not one, which in `List` takes a row and its hairline like a fact.
  - **A step above the page, never the accent**: the raised rung (`SurfaceRaised`, the
    vendor's `BackgroundGray`) with the decorative hairline and the house radius, on the
    canvas, a card and an aside alike; in light the card is as white as the rung, so on a card
    the hairline is what sets it apart. Primary is the action's colour, so a panel painted in it
    would read as something to press.
  - **The mark is always top right** and says what the panel is: `Label` is its accessible
    name and its tooltip, and the section takes only the `Title`, so a reader never hears the
    `Label` twice. It spans the title's row and the
    content's, so a panel with no title spends no row on it. The glyph is the severity's —
    `NsIcons.Info` at the neutral, `Warning`, `Error`, `Success` — so the tint is never colour
    alone; `Info` draws the neutral, whose mark already is the information one.
  - **The whisper is the one tooltip that carries no fact.** What the panel is names a group,
    and every fact the panel holds is drawn; a phone that never hovers loses no value, only a
    name the screen around the panel already gives. Where a reader must see what the panel is to
    read it, it takes a `Title`.
  - **`Facts`** sets label over value side by side and wraps where the surface runs out, so a
    phone stacks them and nothing scrolls sideways; **`List`** gives each fact a row, label at
    the start and value at the end, a hairline between rows, the value dropping under its label
    when the line is too short for both. A long value breaks inside its own box.
  - **`Actions`** are acts on what the panel shows, end-aligned under the content and wrapping.
- **One overflow owner per surface** — `NsTable`'s container, `NsPanel`'s content, a grown
  `NsCard`'s content, an `NsStack` with `Scroll` — and the shell around them declares none
  (cases). `NsTimeline` and `NsTimeGrid` own a scroller inside that surface, because their dates
  are pinned to it ([hosts.md](hosts.md)).
  - **A PAGED grid stacked as cards grows to its rows, so its container has nothing left to
    scroll.** That container's scroll buys a pager pinned at the box's foot while the rows move
    under it; one card is several rows tall, so a region with room for two cards keeps the other
    eight inside a box nothing says scrolls and pins the pager over the last one. Giving the
    grid its automatic minimum height back (`min-height: auto` against `min-h-0`) is the whole
    release: the box is its rows' height, the surface's own owner scrolls the whole of it, and
    the pager lands in flow under the last card. The container's own `overflow` is deliberately
    left alone — the two axes cannot be set apart (a visible axis computes to `auto` beside a
    non-visible one), so releasing the vertical one takes the horizontal with it and a card
    wider than the row gets clipped instead of scrolled. Nothing else is released either: in
    `Scroll` mode that container IS what the next page is asked from. A grid holding its own
    rows draws a pager above 50 of them and wears the class like a `Page` grid. Scoped by the
    branch in C# (`.ns-table-pages`, `NsTable`) **and** by the vendor's own stacking query in
    the stylesheet — `.mud-sm-table` rides the root at every width, so a rule keyed off it alone reaches the desktop grid too.
- **The house draws one scrollbar, on every scroller, in dark and in light** (`ns-mud.css`): thin,
  no track, the thumb a low-alpha mix of the lit palette's secondary ink — on the nav rail, of the
  band's own ink, since the chrome is a free pick that can sit light under a dark scheme
  ([branding.md](branding.md)). The platform's bar is
  unreadable-bright on a dark surface, so the standard `scrollbar-color` / `scrollbar-width` come
  first and `::-webkit-scrollbar` is only the fallback, under `@supports not (scrollbar-color:
  auto)`. `NsTheme` turns the vendor's own scrollbar block off: its `html, body *` grey
  out-matches what every scroller inherits from `:root`. `NsTheme` declares `color-scheme` on `:root` for the lit scheme so native controls,
  and any bar the house's does not reach, follow it.

---

## A button's fill

What each `As` means is [actions.md](actions.md); this is how it is painted.

**A filled button is never flat.** `Default` and `Important` are one shape and one shadow and
differ only in the wash — grey against `--ns-accent-soft`, mixed from whatever accent the tenant
picked and never a stored hex ([branding.md](branding.md)) — and the one full-strength accent a
screen may spend is `Main`'s, one per screen. The vendor has no soft-accent variant, so
`NsButton`/`NsLink` paint `Important` with the `ns-important` class over the vendor's filled one;
a page still names only an `As`. A command and a link at that intention must look identical,
which is why both write the same class rather than each deciding.

**The one exception is the sign-in providers' block** (`.ns-sign-in-providers`): the ways in
beside the sign-in button are `Default` links redrawn outlined — transparent, a 1px input-line
border, no shadow — so they read as alternatives to the filled act above them rather than a
rank of their own. They stand one to a row at the block's full width, command or link alike, so
none looks more important than the others; their icons share one column and their names another,
and the two together, as wide as the longest name asks, are centred. A refusal text takes a row
of its own and moves neither column. No other container does this, and a page still names only
`As="Default"`. The «or continue with» line above them is an `NsText` wearing
`ns-sign-in-divider`: its words in the muted rank, centred between two rules of that same
input-line colour that run out to the edges. The house has no divider with words in it, so the
sign-in page is that class's only wearer.

**A REFUSED act is not a rank, and nothing about it is the accent.** Built from the accent's own
disabled tone under the vendor's fill, it read as `Important` — and louder than the live
`Default` beside it. Both halves are the scheme's instead, and neither can reach a pick: the ink
is `BrandTheme.TextDisabled`, the ladder's third rung under `TextPrimary` and `TextSecondary` and
the only one with a CEILING as well as a floor — legible, and visibly under the muted rank
([branding.md](branding.md)) — and the fill is `--ns-inert-soft`, the scheme's own INK at half
the vendor's strength, mixed against transparent like `--ns-accent-soft` so one value reads on a
card, a raised sheet and the canvas alike. The vendor's `box-shadow: none` on a disabled filled
button is left standing and wanted: *a filled button is never flat* separates two LIVE ranks,
and a refused one losing its lift is a third signal saying what the other two say. The rule
aims at the filled face alone — the flat rung and every icon button carry no fill to quiet, and
are refused by the ink they share with it.

**A filled button with no visible text is a SQUARE** (`ns-square`) — `min-width: 0`, equal
padding, the house's corner radius, its own fill and shadow — never the vendor's 64px-floored
rectangle. **It stands one height with the worded face of its size beside it**, because a
toolbar mixes the two and a row of two heights stands crooked (Material 3 gives a filled icon
button and a common button one container height). So it is sized off the worded face, at each
`Size`: under a fine pointer it is that face's own block padding around a glyph box one line of
the button's own text tall (`1lh`) — the box a label rides in, whatever the theme sets the
button's type to — and under a coarse one the padding that brings the vendor's glyph for that
size to the touch floor, so it stays a square the floor never grows. The pair is two custom
properties on the filled face in `ns-mud.css`, one value per pointer and size, read by the
square and every collapsed face alike; those are the only numbers it carries, and each is the
worded face's or the floor's, not one of its own. A collapsed face with no fill (the `Inline`
rung) reads the default every boxed face carries instead: the flat glyph's 44px box, the bare
icon button's beside it. **Whether there is
text at all is `Breakpoint`'s word alone** (`NsBreakpoint`: `Always`, `Xs`…`Xxl`, `Never`), never
a second flag on the control — so the same square is reached by `Never` outright and by a
container query taking the label away (but a footer's hero takes no square from the query, [actions.md](actions.md)), and the `ns-collapse-*` blocks restate that geometry
rather than inventing a second one. It carries `flex-shrink: 0`: a squeezed square is a
rectangle again, and a toolbar's search box is the thing on that row that gives — a comfort
width (`.ns-toolbar-search`), not a content one, and once it is spent the row wraps rather than
squeezing a worded button's label into `…` ([intentional-ui.md](../intentional-ui.md), the page
name never gives way). The flat rung has no fill to shape, so its wordless face stays the bare
glyph. **The one height a chromed face is given is the touch floor** — 44px under a coarse
pointer, which this box already measures and a worded one grows to ([actions.md](actions.md),
*One height under a finger*); every other height it has is its content's.

---

## Text and image chrome

- `NsText` has its own `As` (`NsTextAs`: `Body` default, `Title` = the h6 treatment,
  `Subtitle`, `PageName`) — a separate enum from `NsAs`. **`PageName` is that same treatment drawn as a top-level heading**
  (`<h1 tabindex="-1">` — the rank and the focusability a screen's name owes a screen reader and
  the router's arrival focus, never a change of size), and **one** title row takes it: the one
  that is the screen's subject, decided by `NsTitleBar` and never written by a screen
  (focus.md). A heading drawn inside the CONTENT — a guide chapter's `#` through `Markdown` — is
  the content's own and is not this.
- `NsRemoteImage` and `NsImage` (Assets) both carry `As` (reusing `NsAs`, never a second enum):
  `Inline` (default) inherits the surrounding colour, `Main` maps to `.text-primary`. Tinting
  an image is that parameter, never a class or a `style=` — including on the row *around* the
  image, which would tint every sibling with it.
- **`NsRemoteImage.Height` is a box the mark is fitted into, never stretched to** (`ns-mud.css`;
  `NsPageFace`'s own logo is one, `NsSplash.MarkHeight` tall): the box is that height whichever branch
  draws — an SVG logo rides the `<img>` until the probe answers, and forever where there is no
  transport to probe with — and the mark keeps its own proportion inside it, by
  `preserveAspectRatio` when it is inlined and by `object-fit` when it is a file. A width
  ceiling that bites takes the drawn mark down with it; it never clips one side alone.
  **An inlined mark is drawn to its artwork, never to its file's viewBox** (`nsapp.fitMark`,
  `ns.js`): a logo's viewBox often carries unpainted margin, and the box would draw it as space.
  After the markup is in the DOM, the root's `viewBox` becomes the ink's measured extent (the
  union of the rendered children's client rects, strokes, caps and joins included), so no
  painted pixel is cut and no margin is added; an SVG with no `viewBox` gets one. The fit is
  the brand mark's alone — a product's picture keeps its file's own box.
  **`Alt` names the mark on either branch**: the `<img>`'s `alt`, or `role="img"` and
  `aria-label` on the inlined `<svg>`, stamped per instance on the markup cached per URL;
  `Alt=""` makes the svg decorative (`aria-hidden`), and an unset `Alt` leaves the served
  markup's own attributes.
  `NsSplash` draws its own markup rather than `NsRemoteImage`, fits the same artwork in the same
  task that inlines it (one resize, not two). **The splash is one block, the same in every app**:
  a fixed width (`NsSplash.BlockWidth`, never the name's) centred on the screen, four rows at fixed
  spacing (`MarkGap` below the mark, `NameGap` from the name to the bar, `LoadingGap` from the bar to the percentage; no blank band inside a row) — the mark centred in a square region (`NsSplash.MarkHeight`, the side `NsPageFace` uses),
  the name only when the brand has one, wrapping inside the block (a word longer than it breaks
  rather than spilling past the bar), the accent bar the block's full width, and the muted
  «Cargando N%» — all on one axis. A boot that fails swaps the bar and the percentage for the
  failure line and its «Recargar» (`#ns-splash-failed`, drawn hidden, `LoadingGap` between them),
  so the block keeps four rows. No app carries its own markup or CSS for it: its host renders
  `<NsSplash …/>` and nothing beside it. Every app whose host renders it pins the block with
  `SplashBlockTests` in its browser suite, the same class in each: it reads the four rows' boxes on
  a light and a dark ground, and fails when a row leaves the axis, a spacing differs from those constants, the bar
  stops spanning the block, the name's box leaves the block or the block's width follows the
  name. **A browser that cannot run the runtime is told so on the splash**: `NsApp` adds
  `blazor.web.js` to the document, and starts Blazor, only when `nsapp.canBoot()` passes the two probes the runtime's own loader runs for the
  features its startup asserts (WebAssembly SIMD, final exception handling); otherwise it calls
  `nsapp.refuseBoot()`, and the splash keeps its mark and name and shows `Common.BrowserUnsupported`
  in place of the bar and «Cargando» (`#ns-splash-refused`, drawn hidden, so the block keeps four
  rows): handed the runtime, it would die on the assert and be told only that the boot failed,
  never why, or fail to parse `blazor.web.js` at all. `ns.js` still runs behind that notice, so a
  selector its document-wide listeners ask for is never one an older engine rejects (`:has()`):
  `matches` and `closest` throw on it, where a stylesheet drops the rule. The runtime runs those probes again as it starts, while it compiles
  `dotnet.native.wasm`, so a browser can pass the gate and still fail the assert: `ns.js` counts
  that assert as the boot failing, and the splash shows its failure line and «Recargar».
  The first-frame `<picture>`/`<img>` and the inlined `<svg>` are all `display:block`, so no baseline
  band sits under the mark and the swap moves nothing; the `<img>` fills the square with
  `object-fit:contain`, since an SVG with only a `viewBox` has no size of its own.
  A brand's dark mark (`DarkLogoUrl`) is the one it wears when its own painted ground is dark: the
  splash picks the mark once its own ground is painted, whatever order the host renders
  `<NsSplash>` and `<NsSetup>` in, so a theme `<style>` parsed after the splash still decides it.
  **The house mark is one seam a host fills** (`IHouseMarkProvider`, a `HouseMark` of a light
  and an optional dark URL): `NsSplash`, `NsPageFace` and the faces that wear it (`NsPageNotFound`,
  `NsErrorBoundary`'s `NsPageError`) draw it when handed no `LogoUrl`, and a page draws it with
  `NsHouseMark` at its own `Height` and `As` — no Stack piece, kit or page writes the mark's URL.
  A `LogoUrl` passed explicitly beats it. The Stack's default fills none, so nothing is drawn and
  nothing requested. It is synchronous and a service, not a cascade: the splash renders in the
  host's document, outside every cascade the router gives.
  Whatever draws the logo by URL (`NsPageFace`, `NsRemoteImage` with `DarkUrl`) draws the mark of the
  scheme the page is painted in: `NsTheme` publishes its own resolution (reader's pick, else the brand's
  `DefaultDark`, else the device) through the scoped `PageScheme`, and nothing decides it a second time.
  The device's `prefers-color-scheme` picks the file only while that resolution is null.
  `.ns-brand-column`'s 320px ceiling is the mark's alone: `NsPageFace`'s words are centered on
  the mark's axis and wrap at `.ns-page-face`'s reading measure, or a long message breaks
  ragged-right at the logo's width.
- **Inlined SVG passes `SvgSanitizer` (`NSail.Icons`) and no other inlined SVG reaches the DOM**:
  a `Glyph`, a fetched logo and the splash mark share its one allowlist of drawing elements and
  presentation attributes. Scripts, event handlers, `style`, `<image>`, `<a>`, `<foreignObject>`,
  non-fragment `href` (`xlink:href` included) are dropped, and so is an attribute value that calls a CSS
  function off `SvgSanitizer.AllowedFunctions` (`image-set` and every other one that can fetch), a `url()` that is not a
  `#fragment`, or a CSS escape (`u\72l`), which could spell either. `aria-label` is text, never
  read as CSS, so it is exempt: `Total(ARS)` stays. An «Internal CSS» logo keeps its geometry and loses
  its fills. A file with nothing drawable left falls back to the `<img>`
  branch, which cannot execute in the app's origin. The splash applies the same lists, injected
  from the sanitizer, because C# cannot run before boot.
- **A color string a model carries passes `NsColorText` (`NSail.Components`) before it is
  written into a `style`**: hex, `rgb()`/`rgba()` of numbers or a bare keyword, nothing else; a
  product that paints a stored color uses it rather than write its own gate. A message
  property that carries a color wears `[Color]` ([messaging.md](../messaging.md)), the same
  rule at the write side, so a caller that skips `NsColorField` cannot store one either. A Brand's colours
  are stricter, hex only, through `Brand.Checked()` ([branding.md](branding.md)).
- `NsTooltip` takes `Text` and wraps what it explains, declaring the whisper on a box of its own
  (cases: shell, *The bubble a control whispers*) — **detail on demand, never the only place a
  fact lives**. A phone has no hover, so what rides here is the long form of something
  already rendered, and **a fact the eye needs in order to choose is drawn, never hovered**: the
  product picker's option is the article alone, and the store hangs under it at the muted rank,
  on a line of its own, only where more than one source of that article survives — what tells
  two rows apart is on the row. A tooltip carrying the only copy of a value is the smell, and no
  screen in the tree wears one.
- `NsBarChart` is stacked bars over ordered buckets (an hour, a day), drawn as plain SVG — `Buckets`
  (label and a value per series key), `Series` (key, translated name, `NsChartColor`), `Markers`
  (a vertical line at a bucket index with its hover text) and `Label`. Use it for counts over
  time; lines, pies and zoom are not in it. Colours are palette slots, never a hex, so both schemes
  read. `Info`, `Success`, `Warning`, `Error` and `Neutral` are scheme constants and always tell
  apart; `Primary` is the install's accent and can land on one of them. Secondary and Tertiary
  are states of that accent and are not offered. The hover is the segment's
  `<title>` and the legend sits under the chart; the exact value living only on a hover is the
  one deliberate exception to the tooltip rule above. Nothing to draw (no buckets, or all zero)
  keeps the axis and says "no data", never a blank box.
- `NsTimeAgo` is how long ago something happened, said in the one unit a person would say it in
  ("hace 5 min", "3 d ago") with the exact moment on the whisper — `At`, `Missing`, `StaleAfter`,
  `Format`, and nothing else. Days is as coarse as it gets: a cell dumped three weeks ago and one
  dumped twenty-one days ago are the same alarm. **What counts as late is the caller's own
  threshold** (`StaleAfter`, past which the same text wears `Warning`), never the control's — the
  mechanism is the Stack's and the meaning stays with the page, the `NsStatusText` split. The
  day's reading is the catalog's reserved `.Plural` pair rather than two sibling keys, because
  Spanish cannot spell one day with the plural's word
  ([localization.md](localization.md)); `Missing` is the word for a moment that never happened,
  and nothing is drawn where the caller names none, an absent date not always being an alarm.
  The moment on the whisper is written in `RegionCulture.ForMoments`: the ambient culture when it
  speaks the app's language and its short date or short time pattern differs from that culture's
  stock one — patterns the app set, so they print as on its cells — and otherwise the operator's
  REGION pattern: the language's bare neutral culture the Stack installs carries no region, and a
  server in another language was installed as nothing the reader speaks. An app that sets the
  stock patterns again is indistinguishable from one that set none, and reads the region. It is the long form of what is already on screen — the tooltip rule
  above, not an exception to it: **only an `At` that says it is UTC is moved into the reader's
  clock**, the house's reading of a kind ([exporting.md](../exporting.md)), because any other kind
  is already local or is a civil hour with no zone to it, and a half that moved it would whisper
  an instant the reading beside it contradicts.
- `NsMeter` is the bar for a reading against an allowance: `Value` and `Max` in the caller's own
  units — never a pre-computed percentage — plus `Severity` (`NsSeverity`, `Error` for an
  allowance already spent, `Warning` for one nearly spent; none draws the primary accent). The percentage is worked out inside and clamped, so a reading
  past the ceiling draws a full bar rather than overflowing it, and the numbers the bar is drawn
  from are still written beside it: a bar is never the only place a count lives.

---

## A state's tone: one channel, three forms

**`NsStatusText` paints the word, `NsStatusDot` paints a circle where no word fits** — an
agenda block's right edge, a cell too narrow for a sentence — **and `NsIcon Severity` paints a
GLYPH** beside the sentence that says what is wrong, which is how a card carries a warning
without a block of colour behind its words. All three take `Severity` (`NsSeverity?`) and all
three resolve it through one `--ns-status-color` class, so **a screen never names a colour and
never writes a per-status class**; a page that composes its own `"ns-status-text ns-status-*"`
string is the palette-in-a-screen these exist to end. `NsStatusText` takes `NsText`'s own
`Size`, so a state is worn at whatever scale the datum is set in — a card's figure and a grid
cell's word alike. **On the glyph, null is the ordinary icon and not the neutral paint** the dot
takes: an icon that reports no state is the ink of whatever it names. The error ink also lands on
one place that reports no state: a destructive ⋮ row ([menus.md](menus.md), *Rows*), so a change
to the channel's grading is read against the popover's ground too.

**`NsChip Severity` is the soft tint; `Solid` is its filled face** — the severity's fill with the
`TextOn*` ink picked to read on it ([branding.md](branding.md)) — for a state that has to read
from across the screen. No white override: no one ink serves every fill. The soft tint is tonal:
the state's word in the status channel's leaned ink, on an opaque ground of the raw severity at
`BrandTone.RowWashPointed` over the surface — a ground that ink is already graded on — and a thin
outline of its hue. Opaque so it reads alike on a card, the canvas or a rail of any colour; a
pointer over a linked one moves only the outline. The vendor's own tint paints the raw severity
as the word, which in light Warning is mustard on cream.

Every `NsChip` ends a label that does not fit in `…` (`ns-chip-ellipsis`: `min-width:0` on the chip,
the clip on `ns-chip-label`, the span around the text). The vendor's `.mud-chip-content` keeps its
own `inline-flex`, which is what centers the label in the pill; a block there sets the text on the
pill's top edge. `Stretch` spans the chip across its box, label centered; in the brand row it
lifts the half-row cap and takes a line of the row. `OwnLine` holds the chip in a box that is a
line of its own (`ns-chip-line`) and ends it there at its natural width. The side menu's cap on it is in
[navigation.md](navigation.md).

**A button's label never wraps** (Material: «Don't wrap text»): one that does not fit ends in `…`
the same way, on `ns-button-label`, the span every boxed `NsButton`, `NsSubmit`, `NsLink` and
`NsClose` face draws its word in. `NsLink`'s bare-anchor `Inline` face has no box and no span: it
is a link in a line of text and wraps with it. The vendor's `.mud-button-label` keeps its
`inline-flex` and only gives up its min-content floor, and the root is held to its container's width. A face that styles
its own label (the contact channel, the sign-in providers, the disclosure) does it scoped under its
container, on top of that rule, so its case holds and a word too long for it is cut like
any other — the disclosure's sentence included. Two faces are handed back. A pressable column
heading (`NsTh`'s `ns-th-order`) reads as the plain heading beside it, so it wraps and buys no
width ([hosts.md](hosts.md)). A worded act in a grid's action cell reads whole and the column
grows to its word, with the slot reserve as a floor ([actions.md](actions.md), *The action cell
of a grid row*). The whole word stays the accessible name and the whisper, and the
whisper opens over a cut label: `innerText` reports it whole, so `ns.js` asks the control's label
span whether it was cut, and reads its words off that span where the face declared none.

**Colour goes on the datum, never on the container.** A card is never tinted as a whole — a
permanently coloured tile is an alarm nobody sees by Thursday — so what carries the tone is the
number, the name or the dot beside it, and only while it has something to say: *Vencidas* reads
`Error` above zero and plain at zero. **The one container of data that takes a tone is an
`NsInfoPanel` whose whole content is the notice** — the harness's «En pausa» — washed with the
raw severity at the row wash's fraction (`BrandTone.RowWash`) over its raised rung, the leaned
tone on its edge and mark, and the facts' ink left the page's, graded on those grounds by
`BrandThemeContrastTests`; a panel of facts that happens to hold a state stays neutral and
tones the datum. `NsAlert` is a message, not a container of data, and the row wash is the
semaphore's own channel. **A figure reading zero drops to the muted rank**
(`NsText Secondary`), which is what lets the figure that is not zero rise without anything being
painted at all.

**An `NsAlert` reads as lines, and its icon sits on the first.** The icon's box is one message
line plus the message's inset, with the glyph centred in it, and it starts where the message
starts — so the icon is on the first line's centre however many lines follow, never on the middle
of a stacked block. An action on the message's line (`NsLink`, worded or glyph-only, or
`NsButton`, written straight in the alert) centres on the words and lends the line none of its
height, so the strip stays one line tall and keeps the face's whole box, the coarse pointer's 44px
floor included. A row of actions below the words goes in an `NsStack`, which keeps its own height.
The alert's stylesheet owns it (`ns-mud.css`, AN ALERT READS AS LINES), proven by
`NsAlertLineTests`; a call site writes nothing for it.

**A card's figure is BODY-SIZED and leads by INK.** `Lg` is `Typo.h6` — the card title's very
treatment — so a figure set in it weighs as much as the heading above it while saying less, and a
card that draws its hero at one scale and its rows at another spends size on a hierarchy the
labels already carry. So everything a card prints — money, counts, hours, days — is the body's
size, and what makes one figure stand out is the primary/secondary pair above: plain ink for the
one worth looking at, the muted rank for the one with nothing to say. **A total row may be
emphasized by weight, never by a bigger size.** Quantified over the tree by
`CardFigureScaleTests`, which reads every `Size` a contributed card writes; a card's own title
keeps `As="Title"`, which is a role and not a scale.

- **Five readings, and they are the whole vocabulary**: info, success, warning, error, and the
  **neutral** — `Severity = null`, a state that is neither an alert nor an outcome. The neutral
  is a *paint*, the theme's **muted** ink leaned a tenth into the scheme's own (`NeutralLean`),
  never an absence: a filled circle cannot be colourless, and both forms take the same one so a
  state reads the same on either surface. Not the ink below it — the refused rung is held UNDER
  3:1 on purpose ([branding.md](branding.md)), so a live state painted in it reads as a control
  nobody may touch; and not the plain muted rank either, which under the pointer reads 4.26:1 in
  light. What keeps the neutral quieter than a toned state beside it is that it carries no hue,
  not that it reads lower: on the light card the neutral reads 5.65:1 and the `Warning` word
  5.49:1.
  **There is no plain-ink sixth**: a state wears one of the five or it is not in this channel.
- **A toned reading is its severity LEANED INTO the scheme's ink, not the severity itself.** A
  severity constant is a *fill* — picked so near-black or white can be read on top of it
  ([branding.md](branding.md)) — and a fill set as a word on a card clears nothing: light
  `Warning` read 3.32:1 and light `Info` 3.70:1 before the lean. So `--ns-status-*` mixes its
  severity into `--mud-palette-text-primary` at `BrandTone.ToneLean`, one declaration serving
  both schemes because the ink it leans into flips with the scheme. The fraction is the largest
  that still clears AA on every ground a row gives a word — the card, the raised sheet, the
  severity's own washed row, that row **under the pointer**, and a row with no wash under the
  pointer, which is the worst of them because `NsTable` hovers every row it draws
  (`BrandThemeContrastTests` grades the whole cross product; the floor is light `Warning` at
  4.59:1). The dot takes the same token, a circle owing 3:1 that a lean toward the ink only
  raises. Re-tuning the constants instead would repaint every alert, toast, chip and row wash to
  fix a word.
- **A washed row keeps its tone under the pointer.** The vendor answers a hover by replacing the
  row's background from rules no single class outranks, which blanks the CONDITION channel on the
  one row being read and drops the word onto a neutral tint; `.ns-row-*` hands
  `--mud-palette-table-hover` its own severity deepened to `BrandTone.RowWashPointed` instead, so
  the pointer deepens the wash rather than erasing it. Cascade, not specificity — the same move
  `--ns-status-color` makes against the vendor's text colour.
- **Which form the CONDITION takes is decided by the row's own padding.** A grid cell brings room
  a tint can live in; a stacked row flush inside a card does not, and five full-bleed tinted bands
  read as a tinted card — colour on the container, which nsail#842 refused. So a flush list row
  carries the condition as a 3px start-edge mark instead (`.ns-row-mark`, `OpticalJobLine`), while
  a list row that takes padding and a rounded edge of its own keeps the tint
  (`PartyWorkOrdersCard`: four separated bands, and only the ones whose condition fires). Both
  forms are the same three severity classes, so the vocabulary is one either way.
- **The channel reaches a *ficha*, and its one edge is an edge rather than a gap.** A ficha's
  state is a fact of the page's `NsInfoPanel`, never a disabled field standing in for a value:
  the panel stays neutral and the fact's value is the toned word, the datum carrying the colour
  as it does on a card. A ficha has no row to wash, so the word is all the channel says there.
  Where the state is a SEGMENT of a joined sentence — a dashboard card's
  `N° 14 · Encargado · vence hoy` line — it stays in that sentence: one `NsText` is one `<p>`, a
  status cannot nest inside it, and a clause painted on its own reads as a highlight rather than
  as a state. One rule answers what the tone IS wherever the word is printed
  (`WorkOrderSeverity.OfStatus`), which is what keeps the ficha and the list one vocabulary.
- **A state in flight wears the neutral.** Work still moving is neither an alert nor an outcome,
  so it reads with history rather than beside it: on the OT grid an Encargado order still inside
  its promise and Anulado carry the same ink. That lost distinction is deliberate — the word
  itself names the state, and the colour is spent on the state(s) worth looking at: on a purchase
  order that is the one state, Recibido. Where a CONDITION widens that budget, only a status the
  condition cannot reach is neutral on the status alone: on a work order Listo — the state that
  needs someone to act — takes Success, Entregado sits with the rest of history in the neutral,
  and the two date-derived conditions the row wash already paints (vencido, por vencer) earn the
  same word too, so the channel reads four things there rather than one.
- **Theme severity variables only, never a hex** — the same rule the row wash keeps.
- **Colour is never the only signal.** `NsStatusDot.Label` is the state in words and is
  required: it renders as `role="img"` + `aria-label` + `title`, and the surface around the dot
  still says the state in text of its own. A dot that only has a tooltip is colour alone, which
  a printout and a colour-blind reader both lose.
- The dot is **`flex: 0 0 auto`**, so a title sharing its row ellipsizes against its own
  `min-width: 0` instead of squeezing the dot out of the block.
- **Every small mark of fixed size declares the same** — the place's dot, a chart's legend mark:
  a row takes the width a long text lacks from whatever may shrink, and a squeezed mark loses the
  colour it is there to show. `HouseMarkTests` sweeps `ns-mud.css` and names the class that does
  not hold its size.

Which channel a screen is in — state versus condition — is the core doc's
[semaphore rule](../intentional-ui.md); the grid's own side of it is [hosts.md](hosts.md).

---

## Where a class may live

- `NsText` renders text with the `NsSize` scale — **no vendor typography in pages**. Spacing
  utilities (`pa-*`, `ma-*`, …) are fine anywhere; custom utilities MudBlazor lacks live in
  `ns-mud.css` (`min-h-0`, `h-full`, `flex-1`, …) — add there, not inline.
- **A component that hands a caller's fragment to the vendor gives it a box of its own first.**
  `.ns-tabs-actions` is that box for `NsTabs.Actions` ([hosts.md](hosts.md)): the vendor's tab
  bar stretches its own children to the strip's height, so the act inside it is centred and
  inset there — one rule, in the Stack, rather than a margin every page that
  passes `<Actions>` would have to repeat and could disagree on. Its wrap under the tabs when
  both do not fit is the same kind of rule, scoped by `.ns-tabs-acted` on the strip's root, and so
  is the room a strip takes from around its tabs before it scrolls, scoped by `.ns-tabs`.
  `.ns-list-editor-reading` is the same box for a folded `NsListEditor` row's reading: its
  basis is the reading itself, so the row's acts wrap under it before it folds
  ([hosts.md](hosts.md)).
- Structural rules reaching inside a vendor component are scoped under an `ns-*` class the
  component applies to itself (`.ns-table` + `NsTable.GetClasses()`). Compose class strings with
  `NsClassBuilder` (base classes + the user `Class` parameter).
- **A thread's two sides are `.ns-bubble` + `.ns-bubble-ours`/`.ns-bubble-theirs`**, on the
  `NsPaper` each message sits on: the edge, the corner tail and the tone are one rule each in
  `ns-mud.css`, and the page names the side and lays out nothing (`TicketPage`,
  `AssistantPage`). What was said keeps its own line breaks there and a word the speaker did
  not choose (an id, a run of json) breaks inside the bubble rather than push past it. Ours is
  `--ns-accent-soft` — the very wash `NsAs.Important` wears, so the install's own side carries
  the tenant's accent at the one strength the house spends — and theirs is `--ns-bubble-soft`,
  the scheme's own ink at the same sixth, which is a tone and not a colour and so says nothing
  about the contact. Both mixed against transparent, for `--ns-accent-soft`'s own reason. A
  third class, `.ns-bubble-note`, stands on neither side: it stretches the row instead of
  aligning to an edge and grows no tail, because what it carries did not travel a road — it is
  the thread's own, not either speaker's. The warning wash says a hand is owed, which is what
  both of its uses are: a note the staff wrote on a ticket and nobody said out loud
  (`TicketPage`), and the card the assistant draws for an action it will not carry out until
  the person clicks (`AssistantPage`, the product's assistant page). **In a companion that fills
  the screen** the sides and the `NsComposer` under them stand in one centred column of the
  reading measure (`--ns-companion-measure`), and a bubble holding a table grows past it to both
  sides while its markdown keeps the column. The rules are scoped to `.ns-companion-filled`, so a
  thread on a page is not touched; words beside a table are drawn by `.ns-markdown` or `NsText`,
  since a bare text node has no box to cap.
- **`NsText` wraps an unbroken string anywhere** (`.ns-text`, `overflow-wrap: anywhere`): a pasted
  link must never widen what holds it. **A table's body cell breaks only a word its row has no room
  for**, whatever draws the text in it (see [hosts.md](hosts.md)): `anywhere` counts in min-content
  as one character, so on its own the browser sizes a column under its own word while another has
  room. The cells wear it while `ns.js` picks the columns — so no ordinary word hides one — and
  then every word counts (`data-ns-words`, `break-word`) save in the cells of a column with one too
  wide (`data-ns-wide`). A numeric, money or `Whole` cell is exempt from both. A date is not
  numeric: a column that must keep it on one line says `Whole`. The compact lead cell gets
  the same wrap. A stacked card (phone, or a container under 740px) has no column to shed from,
  so there the exemption yields: every line, figure and `Whole` included, wraps anywhere rather
  than widen the card; the card's `data-label` echo keeps normal wrapping.
- **A handful of facts said as a list is a real `<ul class="ns-bullets">`**, so they are
  announced as a list and not as one sentence that wrapped — the browser's own marker kept, its
  indent and margin corrected to the one the house's markdown lists wear, and the gap between
  items the surrounding `NsStack`'s. `.ns-list-editor` is the other `<ul>` in the house and the
  opposite reset: an editor's rows are not bullets.

---

## Container queries

A media query — and every `d-{breakpoint}-*` utility, `MudTable.Breakpoint` and
`IBrowserViewportService` — measures the *viewport*, and a 960px aside on a 1920px screen is
narrow. The fix is CSS container queries: `NsPanel` and `NsCard` carry `ns-container`
(`container-type: inline-size`), and the `d-c-{breakpoint}-{value}` utilities mirror MudBlazor's
`d-*` at MudBlazor's own breakpoints against the container's width. Same mobile-first shape:
`d-c-none d-c-sm-inline` is "hidden, shown from `sm` up". **Only the values in use exist** — add
one when a control needs it (cases).

**Every surface that leaves the page's tree declares its own container.** A container query with
no `container-type` ancestor matches *nothing*, and `d-c-none` then wins at every width, hiding a
collapsed label **forever**. A dialog is portaled out of the layout and a modal is a fixed box
over it, so both content boxes carry `ns-container` themselves. **The aside declares nothing on
purpose**: what it hosts is a routed page composing `NsPanel` (cases).

### The window, where the window is what is being asked about

The rule above allows two window edges and no others: the drawer's, here, and the phone line
(below). **Whether the nav drawer is docked or behind the hamburger is a window fact**
(`MudDrawer`'s `Breakpoint.Md`, `NsMainLayout`), so anything that trades places with the drawer
flips on that same edge and on no other — chrome that stands in for it while it is hidden (the
title row's hamburger), and content that moves *into* it while it is (the guide's index rail). Two
helpers say it, and a decision on the drawer's edge is written with them or it is not written:

| Helper | Class pair | Reads |
|---|---|---|
| `NsResponsive.ShownFromWindow(NsSize)` | `d-none d-{bp}-flex` | gone below the width, shown from it up |
| `NsResponsive.ShownBelowWindow(NsSize)` | `d-flex d-{bp}-none` | shown below the width, gone from it up |

They ride MudBlazor's own `d-{bp}-*` utilities, whose media queries ARE the vendor breakpoints the
drawer docks at, so nothing here restates a number. **The pair is one decision written twice** —
used together on the two faces of one slot, so neither face is ever on screen with the other. What
CSS cannot decide — a vendor *parameter*, `NsDrawer` picking its variant — still measures with
`IBrowserViewportService`, and that is the only reason left to.

**The `@media (min-width: 960px)` around the stacked-by-container rules is not a design measuring
the window but a rule staying out of the vendor's way**: the card stack and the three add-row
gutters it releases each sit in that wrapper because below that width MudBlazor's own stack is
already the answer, and two regimes answering for one table is what the wrapper prevents (cases).
It names the vendor's own number for the same reason the helpers above do. The container
query inside it has a number of its own, 740px: past the widest aside that cannot seat a table
(`NsDrawer` `Lg`, 720px) and short of the narrowest main surface, so that aside stacks and a main
page's list keeps its columns (cases).

**The phone line is the other window edge, and it asks about the device, not a box**: below
MudBlazor's own `sm` (`max-width: 599.98px`) a surface takes its phone form — a dialog goes full
screen, the dashboard grid one column — and a worded button drops its key cap. These are
stylesheet rules on the vendor's number, not the helpers' class pairs: each restyles a surface the
vendor or a rider draws rather than swapping a slot's two faces, and the cap's rule shares one
query with the coarse pointer, which no helper reads, because both say "no keyboard here". A
container query would be the wrong measure for the cap: a small dialog's hero on a desktop would
lose a key its keyboard can press, and a box too narrow for word and key cuts the key first (the
label's ellipsis); only once the word itself is cut does the whisper open (cases).
