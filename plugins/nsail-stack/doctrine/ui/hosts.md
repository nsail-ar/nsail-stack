# Hosts: tables, tabs, list editors, the time grid, the dashboard, load regions

The contracts of the components that host *many* things — a table's columns, a document's
tabs, an editable list's items, a day's blocks, a dashboard's cards — and of `NsLoad`, the
region any of them sits inside when what fills it had to be read.

The rules that decide *what* they show — the comfort curve for visible columns, what earns a
tab, one action cell per row — stay in [intentional-ui.md](../intentional-ui.md). The record
behind them is in [intentional-ui-cases-hosts.md](../intentional-ui-cases-hosts.md), under the same section
names; a rule marked *(cases)* has its story there.

---

## `NsTable`, `NsTh`, `NsTd`

**The status column paints its text with `NsStatusText`** — the opt-in `--ns-status-color`
channel, never a class the cell writes ([styling.md](styling.md)); the row wash is the separate
`.ns-row-error` class (the core doc's *state versus condition*).

**Two rows are told apart by the LINE between them and by the hover tone — never by an
alternating tint.** No table in the house sets `Striped` and `BrandTheme` carries no banding
colour: a zebra adds a third tone to every list and then has to be subtracted from everything
drawn on a row — the wash a condition paints, the hover that has to still read over it, the
hairline it stood in for. The line is the vendor's own per-row border (`--mud-palette-table-lines`,
`BrandTheme.Lines`), and the vendor drops it under the last row itself. A table's FRAME —
one per table, the enclosing sheet's where there is one — is [styling.md](styling.md)'s.

**A row wears the pointer only where clicking it does something.** `cursor-pointer` and the
vendor's own `mud-table-row-clickable` hang off `OnRowClick` alone, in every mode — a grid that
wires no row click draws its rows under the plain arrow. Most grids answer nothing on the row
itself, and a pointer on one of those promises a door that is not there; having tried it once, the
reader stops trusting the pointer on the grids that do open. The hover tone is NOT part of that
promise — it is one of the two things that tell two rows apart (above) and stays on every grid,
clickable or not. **On a WASHED row that tone is the wash deepened**, never the neutral one: the
vendor's hover REPLACES a row's background, which blanked the condition channel on the one row
being read and dropped the status word onto a ground it had not been measured against, so
`.ns-row-*` hands `--mud-palette-table-hover` its own severity instead
([styling.md](styling.md)).

**A collection that offers a way IN names itself, and the name's bar is the only seat Agregar
has.** `Title` draws that bar above the grid — heading left, add control at the right edge, one
baseline — and unset there is no bar at all, so no face a hand can press: a grid wiring `NewRow`
with no `Title` is refused by the Architecture suite (enforced in the products' repository) rather than shipped with nothing for a hand
to reach. There is no second position to drift to; an Agregar under the rows is the shape this
rule replaced, after it had already split the house in two (cases). **It is the family's rule,
not the table's** — `NsListEditor`'s bar is the same `.ns-collection-bar`, so the two collection
editors cannot come to look like different components. A page that adds from chrome of its own —
a tab strip's Agregar over the collection — turns the bar's control off (`AddControl="false"`)
and calls `Add()`; the bar, and the heading, stay. **Where no bar draws the control the host
keeps it undrawn** (`.ns-cells-add` clipped, out of the accessibility tree and the tab order):
the one face a hand can reach is still the page's, and the keyboard's last step presses a
control of the GRID's rather than one the page owns (*Enter*, below). Clipped and not removed,
because a control out of the layout is how the keystroke reads "this collection has no way in".

- **`Empty` is what the table says instead of the generic "no records"** — the register's own
  words for having nothing yet, the same parameter `NsDashboard` carries. Unset, the default
  sentence stands. It rides the table rather than the page because the table is what owns *has
  the read answered*: a screen drawing its own empty state beside the grid would print it while
  the first page is still in flight, which is the "a read that failed is not a read that came
  back empty" rule broken.

- **A figure that belongs under a column goes in `FooterRow`, the table's own `tfoot`; a fact
  with no column behind it goes in `Footer`, outside the grid.** `FooterRow` takes one `NsTd`
  per column, each carrying the same `For` expression as the `NsTh` above it, so the figure is
  placed, named and hidden by the column's own declaration — under its header in column mode, a
  card line named by its own column once stacked, gone with the column at a width that drops it.
  A labelled strip after the table has neither: its desktop alignment under the last columns is a
  coincidence of two right alignments, and stacked there is no column left to align to at all, so
  it reads as a band of bare numbers. Both slots render whether or not `Title` is set, and a
  table that declares no footer row renders no `tfoot`.
  - **The cell with no `For` and no `DataLabel` is the one that NAMES the row** — Totales. In a
    body row that same silence is the action cell (below); in the foot there are no acts, so it
    keeps a word's own geometry instead of a botonera's.
  - **Leave an EMPTY `NsTd` where a column has nothing to total**: it holds the column's place in
    column mode and draws no card line stacked. The tick column and the edit column are the
    table's own and it seats them in the foot itself, so the counts cannot drift.
  - **A lines editor's foot keeps its strip.** A discount, a surcharge, a running difference are
    facts no column of the grid states, so a `tfoot` has nothing to align them to.

### Columns and widths

**Which columns survive to which width.** Xl shows every column; md keeps the 2–4 important
ones; sm falls to the stacked form-mode (or, opted in, the compact line below) and shows
the phone's 2–3 — the important ones survive (a work order's Estado is *where the order is*, core,
not hideable), the less-important hide. **The phone's 2–3 is a default, not a cap: 4–5 there is
allowed with a justification** — the burden is naming why, not staying under three. The comfort
curve itself is the core doc's.

**A list read to reach a person takes the compact phone form (`NsTable Compact`).** Where the
stacked card is a record read field by field, a contact list on a phone is scanned for a name and
left by a call or a message: one line per row — the lead column, the action cell beside it, the
other surviving cells under them, no labels — shows several times as many people per screen. It
replaces the card only in a container under the tablet's width — a phone's, or a narrow aside's
on a wide screen; wider, the table reads as one that did not opt in. Opt in where that is what
the phone is for (a patient list), never by default: a list whose rows are read whole (orders,
documents, tickets) keeps the card.

- **`NsCompact` places a cell on that line**, declared on `NsTh` like `Breakpoint` and followed by
  its cells: `Hidden` leaves a column off the line — still declared, so still a column of the file
  (a phone number the row's own call act carries) — and `Only` draws a cell there and nowhere
  else, which is how a row gains one-tap acts without the column and tablet faces changing. A cell
  with no column behind it says `Only` on its own `NsTd`. Such an act is an `NsLink` or
  `NsPageLink`, and every one of them — a `tel:` the browser follows itself included — keeps its
  tap from the row's own `OnRowClick`, so the row does not open its record under the call.
- **The lead is the first column the header declares that the line draws**, and nothing else on
  the line competes with it; a column hidden by its `Breakpoint` stays off the line as it does off
  the card, and a reading the row needs below that width is an `Only` cell that says it.
- **The line carries no `data-label`**, so a value that needs its word ("Debe $ 5.000") writes it
  in its own `Only` cell — which names itself with `DataLabel`, as a computed column does (below):
  a cell with no `For` and no `DataLabel` is the action column, and on the line it is drawn with
  the acts beside the lead, not under it.

**Every column a header declares is also a column of the FILE the list exports, and the same
`For` expression is the whole declaration** — its key, its heading, what its values are and how to
read one off a row. `NsTh Format=` adds only what a CLR type cannot say (an amount and a share are
both decimals), the action column is not a column either way, and a column this grid stops
declaring leaves the file with it: [exporting.md](../exporting.md), which also has where Exportar
rides the page's header and why a list is the only grid offered one.

**A figure's column aligns itself, right against right, from the same `Format`** — Number, Money
and Percent read as `ns-col-numeric` on the header and on every cell under it, a screen asks
nothing. A `tfoot` cell carries it the way it carries a `Breakpoint`: through the column's own key,
never declared twice. A Money column also wears `ns-col-money` on the header and on every cell,
the `tfoot` included, which drops the end padding so figures and header share the column's edge
(see [styling.md](styling.md)). A date's own digits are a position on a calendar rather than a
quantity to compare at a glance, so `Format.Date` stays left, with everything else that is read as
a word.

**A cell's words stay whole while the row has room for them**, and a screen asks nothing for it: a
text of several words wraps between them, and a word breaks inside itself only where the columns
drawn cannot seat every one. Then the widest breaks first — a pasted link before the ordinary words
beside it — inside its own cell, and the table does not scroll sideways for it. `ns.js` (`fitWords`)
settles it after the columns are: **no column hides to keep an ordinary word whole**. A stacked card
and the compact line have no column to share room with, so any word wraps there. What still needs
`Whole` is a value that must not wrap at all, not even at its hyphens or between its words.

**`Whole` on `NsTh`** keeps a column's values on one line — no break at a hyphen or a space, for a
code such as `ARM-TEST-01` — also when an aside narrows the list, until the list stacks into cards (a card has no column to shed from, so its value wraps). Declared once, on the header; the
cells follow through the column's key (`ns-col-whole`); the heading itself still wraps (a pressable
one too, also as a stacked card's label), so a long heading buys no width. A computed column has no
key to follow: its `NsTd` says `Whole` itself.

A table holding a `Whole` column **reserves it before it hides**: the `Breakpoint` rungs measure
the container and a `Whole` column cannot shrink, so when the row still does not fit, `ns.js`
(`fitColumns`) hides more columns — the widest `Breakpoint` first, rightmost among equals — until
it does. A `Whole` column that also declares a `Breakpoint` hides too, but only after every other
candidate, so a table that fits without hiding it keeps it: the `Breakpoint` is the column's
priority to shed, and `Whole` only keeps its value on one line. A `Whole` column with no
`Breakpoint`, any column with no `Breakpoint` and the action column never hide this way, and a
table with no `Whole` column, one drawn stacked, or with a row open for editing shows the
columns its rungs say (`ns-mud.css`, `data-ns-shed`). A hidden column comes back once the container grows
enough for the row to fit with it. A table is measured again only when its own rows, a cell's
content or its editing state change, its container's width changes, the window resizes or a typeface
arrives, never for a press inside it (a control's ripple, a row's menu opening) nor a node added elsewhere on the
page (a popover), and it reads every width before it hides a batch: measuring costs a layout, and a
list page must not pay one per column on every click. A new width is fitted before the frame that
shows it paints, from an observer on a box of no height beside the container, never on the
container itself: hiding a column re-wraps the rows and resizes the container, and the browser
reports as an error (its `ResizeObserver` loop) any watched box, whoever watches it, that such a
callback resizes no deeper in the page than the box it was called for. The re-wrap also changes the
table's height, and with it an ancestor's scrollbar and the width of everything beside the table, so
a table is held before a column of it moves: its outer box keeps the height it had
(`data-ns-held`, `ns-mud.css`), nothing outside it moves, and the next frame lets go before its
layout, where the move is reported as any other. **No box is exempted by name and no error is
filtered.** The width letting go leaves is not fitted anew: the table hides more columns, or breaks
another word, if its row no longer fits and brings none back, so a column the dropped scrollbar's few pixels would free stays
hidden until the next width or content change, and a scrollbar that comes and goes cannot swing the
table.

**`Breakpoint` on `NsTh`** (`NsSize`, default `None`) reads *"the column appears from this
container width up"*. A `Whole` column in the table can raise that width (see above). A six-column grid gives up its least important columns one at a time
(Parties keeps `DisplayName` always, brings `TaxId` back at `sm`, `Kind` at `md`,
`Name`/`LastName` at `lg`). Declared once, on the header: **`NsTh` and `NsTd` never reference
each other — they meet through the localization key both derive from their `For` expression.**
`NsTable` cascades a `TableColumns`, `NsTh` declares its breakpoint under that key, each `NsTd`
looks up its own. No `<NsColumn>`, no `<NsTr>`.

- **A column with no `For` cannot be declared, so it never hides** — exactly right for the action
  column. **Do not add it an escape hatch.**
- **That same silence is what names it.** A header with no `For` and no content, and a cell with
  no `For` and no `DataLabel`, are the action column; `NsTh`/`NsTd` mark it `ns-actions` and its
  geometry lives in `ns-mud.css` rather than in any grid. A computed column with no field behind
  it labels its cells (`DataLabel`), which tells the two apart.
- **Hiding uses `display: none`**, so surviving columns take the freed width back.
- **A column the list's own filter already fixes is not hidden by a breakpoint, it is DROPPED** —
  header and cell, under the same condition. A list filtered to one person prints that person on
  every row, which is a column spent saying nothing at any width (`WorkOrdersPage` and
  `PrescriptionsPage` both drop theirs when the party is given). A breakpoint would be the wrong
  instrument: it measures width, and the column is worthless at every width the filter holds.
- **The stacked mobile layout honors the same declaration** — a hidden column's cell stays gone
  as a card line too, at the same container threshold. A card has vertical room a table does not,
  but that room is not a reason to show what the grid already ruled unimportant (cases).
- **A table stacks where its container cannot seat it, not only where the window cannot.** The
  vendor stacks by viewport, so on a wide screen a list in an aside would stay a table of columns
  squeezed into the aside — cells overlapping, the row scrolling sideways. Under a container of
  740px the rows are the phone's cards, read row or open row alike, column importance still
  hiding (cases). The line sits past the widest aside that cannot seat a table (`NsDrawer` `Lg`,
  720px; `Xl` and `Xxl` seat one) and short of the narrowest main surface, so such an aside
  stacks and a list on a main page reads as a table on a desktop.
- **The pager compacts by its own width.** Under 600px of pager it drops its page-size label and
  the first/last arrows and keeps the select, the row counter and previous/next, so the row stays
  one line on a phone and in an aside alike. The vendor's row is one shrink-proof width, and a
  window query cannot see an aside's box; a stacked list with room for the label keeps it — the
  line is the width, not the stack (cases). Its arrows are icon-only and the vendor's, so the
  whisper reaches them by selector and names them off `aria-label`
  ([intentional-ui-cases-shell.md](../intentional-ui-cases-shell.md)).

### Order (`NsTh Sortable`)

**A heading the reader presses to order the list by its column is `NsTh Sortable`, declared per
column like `Breakpoint` and `Format` beside it.** Per column because widening the offer later —
every heading that declares a `For` — costs no screen a line, while narrowing it afterwards would
change every list that had come to rely on it. Nothing else is asked of a screen: the heading's
own word is the control's name, so there is no string, no glyph and no handler at a call site.

- **Ascending on the first press, descending on the second, back to ascending, one column at a
  time** — and pressing another heading takes the order over at ascending. The gesture a data
  table and a spreadsheet both make. The vendor's third *unsorted* state is left off: it is a
  press spent on a state a reader cannot tell from the order the rows arrived in.
- **Unsorted is that arriving order**, the one the list message's own handler settled. The table
  imposes no first order of its own, and a column declaring itself sortable does not become the
  ordered one.
- **Only a grid holding EVERY row of its list orders** — the in-memory half of `CanExport`. A
  server-paged or scrolling grid holds a slice, and ordering a slice reads as ordering the list; a
  grid typed into is writing its rows rather than listing them. There the heading stays plain
  text rather than the markup being refused: one column declaration serves a screen whichever
  list the column ends up on. **A server-side order is its own question** and this is not it.
- **The mark is an arrow on the pressed heading and `aria-sort` on its cell** —
  `NsIcons.MoveUp`/`MoveDown`, with no other heading carrying a glyph at all. Both are read off
  the one state, so nothing is written twice and nothing is shown to the eye that is withheld
  from a screen reader. The word itself is the accessible name ([actions.md](actions.md)).
- **What is ordered is what the CELLS SHOW** (`TableColumn.Read`, the export's own reader): an
  enum orders by its own word, a boolean by Sí/No, a stamp in the reader's clock. A list ordered
  by something other than what is printed in the column reads as wrongly ordered.
- **Text orders case- and accent-insensitively in the reader's culture** — the model-wide
  collation of [data.md](../data.md): a list ordered by a stricter rule than the read that
  answered it reads as wrong. Equal values keep the order they arrived in.
- **A blank cell is LAST in both directions.** An empty cell is an unknown, not the smallest
  value there is — "sin backup" is not the oldest backup. A cell a screen fills with words of its
  own is not blank and orders by them.
- **An order and the list's own filter do not reach each other**: both narrow the same rows in
  hand, so a filter press keeps the order and a heading press keeps the filter.
- **The order is computed once per list, column, direction and culture**, not on every render: a
  held list of a few thousand rows re-sorted on each parent render is the cost. "The list" is the
  instance of `Rows.Items` and its length, so **a host that edits a row in place hands the grid
  a new list** — the same list with a changed cell keeps the row where its old value put it.
- **The file Exportar writes is the order on screen** ([exporting.md](../exporting.md)).
- **Stacked, the list has no headings to press**: a card draws no header row, on a phone or in
  a container under 740px alike, so the order offered there is the one already in effect.

### Inline editing (`RowEditor`)

**A way IN belongs to the HOST, so the form is what takes it away.** Handing `NsTable` a
`RowEditor` is what offers inline editing, and inside an `NsForm ReadOnly` or `NsForm Disabled`
the offer is off — the `+`, the pencil, the delete and any open editor together — because every
one of those controls is drawn here rather than by the screen that supplied the fragment. The
door a page opens from chrome of its own (`NsTable.Add()`, `NsListEditor.Add()`) is shut by the
same sentence, and `NsListEditor` ORs its own `ReadOnly` into it. Both hosts read the form off
`NsCollectionBase`, so a kit's own `ReadOnly` keeps meaning exactly what it always meant — its
caller's word, answered *under* the form's — and no kit names the cascade.

**An act a kit hand-draws beside that chrome answers the same word for itself.** The editor
that hands `NsListEditor` an `ItemTemplate` and draws its own Add/Edit/Delete as `NsAction`s is
outside everything the host sees, so the act is where the read lands: an act under an `NsForm`
is a way IN unless it declares it changes nothing the form holds
(`ActionItem.Writes`, [actions.md](actions.md)). The default withholds it, the act that must
survive says so once on its own item, and no kit writes the cascade either way — the names live
on `NsActBase`, the base `NsCollectionBase` shares with `NsAction`, `NsActionToolbar` and the
menu family (cases).

**Inline editing binds to the row LIVE, and Cancel exits without restoring.** That is the
design, not a defect: an inline row is a field of an unsaved document, so the unit anyone
discards is the document, never the row. It sanctions inline editing for IN-MEMORY COMPOSITION
only. **The first screen that wants a table whose commit persists per row stops and asks how
Cancel behaves there** — reusing this behaviour would lie, because the previous values were
already saved and there is nothing a document-level discard can undo.

**Taking a row out is that same edit, so the delete control asks nothing.** The press removes the
row from the model the form submits and marks the surface dirty; nothing reaches the server until
the document is saved, and leaving without saving is the undo — a confirm there would be a
question about a keystroke. **The boundary is a press that reaches the server**: a row deleted on
its own, with no document left to save after it, is a destruction and asks first — through the
deleting message's own `ConfirmSend`, never a hand-rolled pair (intentional-ui.md). The Holidays
list is on that side of it, Ajustes de Venta is not. Both row hosts raise removal with no question
(`NsListEditor.OnRemove`, `NsTable.OnRowRemove`), so the screen that deletes per row is the one
that owns the confirm.

**The document's submit answers for the row left open, and the table answers for it the way the
list does** (`IFormRow`, [forms.md](forms.md)): the row's values are already the document's —
`NewRow` appends before returning, which is this host's contract where the list's `NewItem` only
mints — so Guardar asks the row's own rule again on what the boxes hold. A row nothing refuses
is committed, the editor closes and the save goes on in the same press; a refused one stays
open wearing its own reason, under the field that reason names and otherwise as one strip on a
row of its own directly under it (`.ns-table-problem`) — never at the form's foot, and never a
toast the person has to connect back to the row. The
placement is the form's own piece asked a second time (`RefusalPlacement`), so a screen wires
none of it: a page sets `args.Problem` and nothing else. A `[Validated]` row's own declarations
are asked in that same breath, for the reason and through the walk the list's are
(`RowAnnotations`, [fields.md](fields.md)).

- **What "a new row nobody typed into" means is the HOST's answer: `NewRowEmpty`.** A row the
  screen answers true for is taken back out by the submit — through `OnRowRemove`, the door
  Cancelar already uses — and the save goes through, which is what makes the keyboard's own
  trailing row cost nothing (Enter on the last row adds one, below). Asked only of a
  never-confirmed row: reopening a row and emptying its boxes is an EDIT, and the row's own rule
  answers for that. A row's Confirmar, Cancelar, Eliminar and Agregar are DISABLED while the host's
  Runner is busy, as `NsAction` is — the method's early return is only the fallback, so no press
  is left mute — and the submit's close of the row does nothing then: the row stays as it was, and a Guardar pressed
  in that window saves nothing — the one mute `false` besides `Abort`, because closing the row would
  raise on a Runner that refuses a second run.
  **A grid that answers nothing commits or refuses every open row**, so no
  screen quietly sends a row its own rule would have thrown back — and the Stack derives nothing
  from `TRow`, where a default quantity and a blank description cannot be told from a line
  somebody meant. The counter sale is the screen that asked the question (cases);
  `NsListEditor` earns the same parameter the day a list needs one.
- **Enter in a row being typed into confirms it and the cursor goes down the column**, and on the
  last row it adds one — the keyboard writing line after line, which is what a grid is for. The
  key presses the row's OWN controls to do it (`ns-row-commit`, `ns-row-edit`, `ns-cells-add`,
  which both hosts stamp, and `ns-cells` on the rows that offer a way in), so a row the host
  refuses stays open with its reason and keeps the cursor, and no row is ever committed by a
  second path. The way in is the host's whether the bar drew it or not (above), so the last row
  of a grid a page adds to from its own chrome writes the next line like every other grid's. It
  never submits the document the grid stands in: the whole policy is one place
  ([forms.md](forms.md), *Enter*).
- **A screen with a scan box over its table declares that written rows end at their own confirm:
  `NsTable.OnRowConfirmed`.** There the next keys after Enter are the reader's, and a row opened
  below would take the barcode as its quantity. Enter then confirms the row, opens no other and
  adds none, on the last row too, and the handler is told which row it was and places the cursor;
  the row's own tick tells it the same, and so does Enter in a box the row draws without being
  open. A row refused stays open with the cursor in it, and the screen is not told; nor is it told
  of a new row, of one the arrows leave or of one the document's submit confirms. A NEW row keeps
  the answer above: whoever pressed Agregar is typing lines, so Enter adds the next. The listener
  is the declaration, so a table that says its rows end cannot leave the cursor to nobody, and
  one that says nothing goes down the column.
- **A row opened by Agregar has the cursor in its first box that takes typing**, whoever pressed
  it — the pointer on the bar, a page's own `Add()` from its chrome, or Enter on the last row —
  and whatever held the cursor before: the row a person just asked for is where the next scan or
  keystroke goes, and a lookup above the grid must not catch it. The host asks after the render
  that drew the row (`nsapp.placeOpenRow`, the same `place` Enter's add uses, so a lookup takes
  the cursor without opening its list), and the box takes one focus when both paths reach it.
  A grid that also selects draws its tick on that row too, and the tick is passed over: nobody
  types into it, and a scan sent there lands nowhere. An `Add()` the host refuses (a row open, the Runner busy) moves nothing, and a grid nobody
  added to takes no cursor when its screen loads.
- **Where no move is made the cursor stays in the row the keystroke confirmed**, on that
  row's own Editar — the arrows at either end of the grid, a last row with nothing left to add
  to, a row that ends at its own confirm on a screen that placed no cursor. Confirming a row takes its boxes off the screen with the cursor inside them, and a
  keystroke that drops the focus on the document body leaves the reader nowhere (WCAG 2.4.3):
  it is the same answer a refused row already gets, which is the row itself.
- **Up and Down make that same move either way, Left and Right stay the caret's, F2 opens the
  row the cursor is on and Delete removes it** — the row's own controls again (`ns-row-edit`,
  `ns-row-delete`), so the confirm the row already asks for is the confirm the key gets. The
  reasons are in [cases: shell](../intentional-ui-cases-shell.md), *The grid's arrows move the
  cursor*.
- **A `RowEditor` cell's field asks for no visible label (`Label=""`) and is still named.** A
  blank `Label` *hides* the label, it does not remove it: the field keeps the text it would have
  drawn as the input's `aria-label`, and that text is the column header's. Leaving `Label`
  *unset* still derives a visible label; **the two are different answers**.
- **A read column may hide by breakpoint; an edit input never**: hiding an input does not shrink
  the screen, it removes the use case — a Work Order line whose Quantity and Unit Price were `Sm`
  columns would open on a phone with nothing to type into and a Total derived from exactly those
  two. `NsTable` cascades a per-row `TableRowEdit` around the `RowEditor` fragment and `NsTd`
  drops the hide classes while it is present, so **the exception is the seam's, not a
  screen's** — no editor strips its columns' `Breakpoint` by hand, and the rows being read keep
  hiding exactly what they hid before. Stacked, the freed cells become card lines named by the
  same header, which is what "stacked if they do not fit side by side" buys.
- **Stacked, the row open for editing is a FORM: its label sits above its field and the whole row
  shares one left edge.** A row being read keeps the vendor's card line — label left, datum
  right — because a datum is read at a glance where a field is typed into; the label moves rather
  than going. It is the seam's, not a screen's: `NsTd` marks the cells of that one row
  (`ns-cell-editing`) and `ns-mud.css` shapes them, so no editor lays its own row out and every
  stacked editor reads the same way (cases).
- **In column mode (container of 740px and up), the open row's field cells align to the top.** The open
  row is a form, and a form row keeps its fields' tops flush: the vendor's cell centres its
  content, so a cell holding two stacked fields would drop its one-field neighbours by half the
  difference. `ns-mud.css` keys it on `ns-cell-editing`, so rows being read keep the vendor's
  alignment and no kit needs a class or an alignment on `NsTd`. A cell holding no field (the confirm
  and cancel pair, a computed Total) stays centred on the fields' line, as the list editor's
  actions do; so does a cell whose only control is a boolean (`NsCheckBox`, `NsRecordState`):
  `.ns-grid` pays that control the label gutter it does not draw, and a table cell has nothing
  to pay it, so at the top it would float high beside its neighbours.
- **A growing lookup's cell asks for its width floor from `md` up and for nothing below it.** The
  floor is column arithmetic, and below `md` one number cannot tell rows apart: one row has slack
  where another is already past its table. Between 740px and `md` the open row seats its fields
  in the row's own width; under 740px it stacks (next bullet) and a card line is already the
  widest a field can be, so there is nothing left to ask for and nothing to take back (cases).
- **An open row stacks with its table where the container is under 740px, whatever the window is
  doing** — the container rule of *Columns and widths*, and the row that most needs it. An edit
  input never hides, so the open row is the one thing in a grid that cannot be narrowed, and in
  an aside it does not fit any line editor in the tree: in the 688px container a `Lg` aside leaves,
  four inputs that need over 950px between them were handed 104, 74, 57 and 47, and "125.430,50"
  read "50". The shape is the phone's — same card lines, same label above the field — and only
  the QUESTION differs: the vendor's stack asks the viewport, this asks the container.
- **In column mode the whole table stops hiding while a row is open**, header and read rows with
  it (`ns-table-editing`). A `display: none` cell generates no box, so a freed editor row would
  otherwise own more columns than the header does and drop every input one column off. That is
  the band between 740px and a column's own threshold — under 740px the row has stopped being a
  row of columns — and it is still no phone's case: a 1000px container on a laptop hides a `Lg`
  column from a row it frees. **The reading list only stays shorter where nothing is being
  aligned**: stacked, a cell is a card line and the read rows go on hiding.

### Paging and scrolling (`Mode`)

- **`Mode` (`NsTableMode`, default `Auto`) decides whether an arriving page replaces the rows on
  screen or joins them.** `Page` is the pager. `Scroll` appends: the rows accumulate, reaching the
  bottom asks for the next page, and there is no pager row at all. `Auto` asks the device, never
  a width: `Scroll` on a phone, `Page` everywhere else (`IDeviceProvider.IsPhone`). The endless
  list is a touch gesture, not an answer to narrow columns, so a phone held sideways scrolls, a
  desktop window dragged small pages, and a list stacked in an aside keeps its pager. **Nothing
  about the server contract moves**: the same `OnQuery`, the same page asked for and answered,
  so no grid is edited to get any of it.
- **A table holding its rows (no `OnQuery`) pages in the drawing above 50 rows**, with the same
  pager as a server-paged one, 50 to a page; a pressed heading orders the whole list and returns
  to the first page. A table with a `RowEditor` never pages — a row being typed into must not
  move to another page — and selection and export keep reaching every held row, not the page
  shown (`NsTableHeldPagerTests`).
- **`Auto`'s answer is in hand on the first render.** The device rides in on the request and
  is handed from the prerender to the WebAssembly client (`DeviceProvider`), so no grid swaps
  branches after it paints. A client the hand-off never reached — a screen reached by navigating
  inside the app, a prerender that never asked — reads the same two facts off the browser
  synchronously (`nsapp.device`: the `Sec-CH-UA-Mobile` bit, then the user agent) and applies
  the request's rule, so its answer never depends on the hand-off. Nothing is measured: it is the
  device, not a width. A host with no device seam (a component test) answers `Page`, as a desktop
  does.
- **Scrolling keeps `Cargar más` under the rows.** A first page shorter than the viewport never
  produces a scroll event to ask for the second, and a keyboard has no floor gesture at all; the
  control disappears when the list is exhausted, or when a read failed: the failure strip takes
  its place and scrolling asks for nothing until its Retry (or, refused for good, at all).
- **Reloading in scroll mode always starts the list over**, `first` or not: the accumulated rows
  *are* the position, so a search, a filter or a sort leaves no row of the previous result set on
  screen. A page still in flight is superseded (`RunOptions.Replace` plus a generation counter),
  never waited for — the append guard would otherwise swallow the reload and leave the old rows
  standing.
- **In page mode the page asked for last is the one that answers, and the one whose answer the
  grid keeps.** Every query runs with `RunOptions.Replace`: a search typed while the previous
  page is still arriving supersedes it — a busy Runner would refuse it, the vendor swallow the
  refusal, and the grid keep rows the new filter excludes. Replacing only *cancels*, which
  settles nothing on its own: a handler is free to ignore its token and most do, so the
  superseded read runs on to its end and would otherwise be assigned by whichever read finished
  last. Its generation, compared after the await, is what drops it — and what it hands back
  instead is the answer already on screen, so a superseded read changes neither the rows nor the
  total the pager bounds itself against, and so not the page either. It cannot refuse by
  throwing: nothing in the vendor's grid catches, and the escape reaches `NsErrorBoundary`,
  which wraps the whole screen. A page whose read *failed* is no answer either: the pager goes
  back to the page shown, answered from the rows in hand with no second query, and the failure
  strip (whose Retry rereads the shown page) stands over them.

**A table a page bounds takes `NsTable MaxHeight`** (a CSS length): the table never grows past it
and its own container is the only scroller, the pager staying in place. The rule is
`ns-table-bounded` in `ns-mud.css`; a page never wraps a table in a box of its own height. A paged
grid stacked as cards is the exception: it grows to its rows, so its pager lands under the last
card. Unset, the table sizes as before (`Grow`, `Compact`).

### Selection

**Selection is `Selection` plus `RowKey`, and the act that uses it carries it.** Handing the
table a `Selection` (`NSail.Paging`, the same type a bulk message puts on the wire) and a
`RowKey` draws a tick at the head of every row and one in the header for the rows in hand;
ticks are kept by key, so a reloaded page keeps them. Once every row in hand is ticked and the
query answers more, a bar **under** the rows — never above, where its arrival would push the
rows under the pointer — says how many are ticked and offers "Seleccionar los N":
`Selection.All`, every row the list's own filter answers. The filter itself is not in the
selection; the bulk message carries its list message's filter beside it, so the server resolves
"all" by the same query that listed the rows (`DeletePriceListItems`, `AdjustPriceListItems`).
A new search (`Reload(first: true)`) empties the selection. The page's acts over it (Eliminar,
Actualizar) are ordinary header actions, disabled while `Selection.IsEmpty`.

---

## `NsTabs` / `NsTab`

- **Every tab renders; the inactive ones hide by CSS** — an unrendered tab's fields don't exist
  to validation or dirty tracking, and an error the user cannot see is the defect (cases).
- **A tab whose content holds a reported problem marks itself**, derived from the fields that
  rendered inside it, never wired per page.
- **A tab header is label text and that mark, nothing else**: no icon, no per-tab toolbar, no
  lazy-load knob. **Pages name tabs, never tab mechanics.**
- **A strip tightens before it scrolls.** Tabs that do not fit at their usual room share out the
  room there is, each word whole and on one line, and only tabs too wide at the narrowest scroll
  behind the vendor's arrows: an arrow hides which tabs a screen has, and the air around a word
  says nothing. A word is never shortened to fit. A mark takes its place from that same air, so a
  tab is no wider at its narrowest marked than unmarked and a refusal never brings arrows. One set
  of rules in `ns-mud.css` (`.ns-tabs .mud-tab`).
- **A refused submit whose fields all stand on tabs not showing brings the first marked tab into
  the strip**, and the tab that shows stays the one showing: the mark is the answer, so it has to
  be seen, and the person chooses when to go ([forms.md](forms.md), *Placing a refusal*).
- **The tab a reader is on is marked by the accent as INK and underlined by the accent itself**:
  the word reads `--ns-accent-ink` and the slider under it keeps the accent at full strength,
  which is a ground and what the accent is for ([branding.md](branding.md), The accent as ink).
- **The strip may carry acts at its far end — `NsTabs.Actions`** — the page's own acts on the
  collections the tabs hold (Nueva Venta's *Agregar*: a card on Trabajos, a line on Artículos,
  as the `Important` tone), rendered by the page only while the tab they belong to shows.
  Still never a toolbar per tab. A collection whose adds move up there draws none of its own:
  `NsTable.AddControl="false"` plus `NsTable.Add()`. **An act in the strip is not a third tab, so
  it does not wear a tab's height**: the slot hands what it holds to a box of its own
  (`.ns-tabs-actions`, [styling.md](styling.md)) which insets it inside the strip — a page passes
  plain `<Actions>`.
- **Where the tabs and the acts do not fit on one line, the acts wrap below — never the tabs
  into a scroller.** A reader who cannot see which tabs a screen has cannot reach them, and a
  tab bar only scrolls when its tabs alone are wider than it (Material's tabs; WCAG 1.4.10
  Reflow). So the acts take a line of their own under the tabs, at the far end, and every tab
  reads whole; tabs too wide by themselves, even tightened, still scroll, with the acts below
  their arrows. One rule in `ns-mud.css` (`.ns-tabs-acted`, which `NsTabs` writes when it carries
  `Actions`).
- `NsTab` takes `Title`, content, and an optional invariant `Name` — the word this tab answers
  to in an address, which never renders.
- **The shown tab reaches the query only when the screen asks: `NsTabs BindQuery`.** Key is the
  fixed word `tab`, so one screen binds at most one strip; a tab with no `Name` answers to its
  index. Off by default — turned on by screens something comes *back* to. Inert in a dialog.
  **A bound strip follows every navigation of its surface**, not only the one it arrived on: a
  link that changes only `?tab=` (a door on one tab to a sibling) and Back both show the tab the
  address names, and an address that names none shows the tab the screen opens on — so a page
  never answers its own doors. The door pushes on the main surface and Back returns to the tab
  it left; a click on the strip replaces ([surfaces.md](surfaces.md), Opening and matching).
- **Whether the panel owns a scroll is inherited, not assumed**: `NsCard`/`NsPanel` cascade
  whether their content stands on a definite height and `NsTabs` reads it — an unset `Grow`
  means "whatever my host said". A call site may overrule (cases).

---

## `NsSegmentedControl`

Two to four joined options, one always picked: **views or scales of the same thing, changed in
place** — a list and its timeline; a day, a week and a month.

- **When it is another control.** The sections of a record are `NsTabs`: each holds different
  content, where a segmented control draws the same content another way. The value of a form is a
  field (`NsRadioGroup`, `NsSelect`, [fields.md](fields.md)): it is saved, and a view is not.
  Another page is an `NsLink` ([intentional-ui.md](../intentional-ui.md), the golden rule).
- **The caller holds the pick**: `Options` (`NsSegment`: a value, its word, an optional icon),
  `Value` and `ValueChanged`, which reports another option and never the one already picked. A
  view that belongs in the address is written with `SetQuery` ([surfaces.md](surfaces.md)).
- **`Label` names the group** for a screen reader and is not drawn. In a page's header the control
  stands in `Lead`.
- **The picked option wears the soft accent with the accent as ink, and a line under it**: the
  accent at full strength is the main act's, and colour is never the only signal
  ([styling.md](styling.md)). Nothing about a pick changes a width, so the options stay where the
  hand left them.
- **The words stay unless the caller names a width** (`Breakpoint`, the container's): below it an
  option with an icon draws the icon alone at the same height, its word still its name and its
  bubble, and one without keeps its word. A word the surface cannot hold is cut in «…» and its
  bubble says it whole.
- **The arrows move and do not pick** ([keyboard.md](keyboard.md)): each view costs a read.

---

## `NsListEditor`

The editable collection whose items are **heterogeneous** — a table promises homogeneous
columns, and different fields per item make the columns a band of blanks.

Two templates, `ItemTemplate` (only what THIS item has) and `ItemEditor` (each control labelling
itself), plus the collection chrome **built in**: title bar with its `+` — `NsTable`'s bar and
`NsTable`'s rule, above — `Footer`, `ReadOnly`.
**The lifecycle is the `RowEditor`'s to the letter** — `NewItem` (`Func<TItem>`, which **mints
and returns, nothing else**: the list is what appends it to `Items` and what takes it back out
if it is cancelled, so a host wiring only the two templates still adds and still backs out),
`OnCommit`/`OnRemove` carrying `RowEditEventArgs`, an `args.Problem` keeping the item open.
**The open row places that refusal itself**, by the house's two rules: under the field of the row
the issue names, as one strip on the row's last line for anything the row renders no field for,
never a toast (intentional-ui.md, Refusal placement). The row's fields announce themselves to the
list the way they announce themselves to a form, so a screen wires none of it — a page sets
`args.Problem` and nothing else. An edit of the field it stands under lifts it, the next
Confirmar lifts it, and so does the submit of the document the list stands in — which **settles
the row left open before it validates**, exactly as it settles the table's (Inline editing,
above): `OnCommit` runs again on the values on screen, so Guardar confirms a row nothing refuses
(the editor closes, the document saves in one tap) and is refused by a bad one in the row's own words, under the field they name (intentional-ui.md). A
page writes nothing for that either. **Once the fields have stacked, the commit pair reads
after the last of them**, the way `NsTable`'s row editor seats Confirmar/Cancelar in the last
cell.
**`OnRemove` is the delete control's** — it renders only where there is a handler to take the
item out — and is raised on a cancelled new row as a notification (cases), with no question in
front of it (Inline editing, above). An item is a flex row that **wraps**, and a folded item's
**reading takes the line before its Editar/Eliminar**: they trail it, under it when it needs the
row's whole width — the list's own layout, nothing a caller passes. Reference:
`TendersEditor`.

**A second way IN rides the bar, it does not replace the first.** `OnAdd` is exclusive with
in-place editing by construction (`ShowOnAdd`), so a collection that keeps hand entry and also
fills itself from somewhere else cannot express the second door as the `+`. That door is
`Actions`, a fragment the title bar renders **before** the add control: the pull sits beside
`+` and `+` keeps the edge, so nothing a caller already wired moves. **Everything in it is a
way IN, so `ReadOnly` takes it with the `+`** — no caller repeats that rule, and a read-only or
disabled form says the same thing over the list's own word (above). No screen in the tree uses
the slot today; it and its rule are pinned by `NSail.Components.Tests`' `ListEditorHost`.

---

## `NsTimeGrid` / `NsTimeBlock`

A day range crossed by the clock, blocks placed by start and duration; **knows no domain,
computes no pixel in C#**. One column per day; below the `Breakpoint` only the focused `Day`
survives. **The track is always the whole day (00:00–24:00) inside the component's own vertical
scroll**; `DayStart`/`DayEnd` are the *frame*, never a window that removes hours. `Now` is
handed in (cases). **`Fits` turns that frame into a ceiling rather than a fixed height**, for
the grid that IS a screen's content: it comes down to the room its surface has left and scrolls
the day inside, so nothing around it ever becomes a second scroll owner. A grid mounted in a
card or among a form's fields leaves it off and stands at its frame (cases).

**A day that qualifies as a whole — closed, borrowed — is `Tints`**: `DateOnly` →
`NsTimeTint(Color, Label)`, drawn as the column's wash rather than as a block, so it takes no
lane, widens no frame and takes no click of its own. It wears a background block's dashed edge
in its color so it reads as a stretch of time; the label sits at the hour the frame opens, and
the wash itself answers the pointer on bare closed time with the day's name, while every block —
positioned, with a z-index — stays above it and keeps its own click and hover.

**What belongs to a day and to no hour is an untimed entry — `Items`** of
`NsTimeGridItem(Day, Label)`, drawn at the head of its day, above the hours, pinned with the day
names. A block over the whole day is not the way: it takes a lane, halving the day's blocks, and a
background block covers the free time a click books. Which of the three it is: **a block** has a
start and a duration; **a tint** qualifies the whole day and names nothing in it (closed,
borrowed); **an untimed entry** is a thing under way or due that day, several to a day. Past
`Limit` (three unless set) a day says how many are left and a press unfolds them in place.
`OnClick` makes each entry a native button; without it none is one. A grid too narrow for its
days shows the standing day's alone, and a `Fits` grid never gives them more than a share of the
window, each day scrolling its own past it. What is pinned is no part of the track the grid opens
on: its height is marked `data-ns-pinned` for `nsapp.scrollToFraction`.

**`OnClickAt` hears a click on bare time**: the column's date plus the time of day at the click's
height on the whole-day track, floored to the minute — snapping it to a slot is the caller's.
Whatever the column draws over that time (a tint's wash, the now line, an hour line) is still bare
time; **a block's click never also reaches the grid** — every face of `NsTimeBlock`, clickable or
not, stops it at its edge. A click the browser cannot measure (a keyboard activation, a failed
read) reports nothing rather than a guessed hour. The column is no button and takes no tab stop,
so a listener offers its own keyboard path to the same action; a grid without `OnClickAt` wires
no handler at all.

**A color reaches a `style` only through `NsColorText`**: the `Color` of a block, a tint and an
untimed entry
are strings a model can carry, so each is written only if it is a hex, an `rgb()`/`rgba()` of
numbers or a bare keyword. Anything else — `hsl()`, `var(--x)`, text with a `;` or a `url()` —
is dropped without a message and the block, the wash or the entry is drawn uncolored.

**A block draws only the lines it can draw WHOLE, and always draws the first.** A block's
height IS its time, so it is the one box that cannot be clipped anywhere convenient: what a
half-hour block on a dense grid has room for is one line, and a second one rendered into it is
sliced through its glyphs. So the block owns its own line height rather than inheriting the
theme's leading, wraps the caller's content in a box capped at a whole number of those lines
(`.ns-time-block-lines`, `round(down, 100%, line)` in `ns-mud.css` — the grid computes no pixel
in C# here either), and its `min-block-size` is one line plus its own frame so the first line is
never the one dropped.

- **`ChildContent`'s ORDER is the caller's declaration of what it will lose**, since what a
  short block gives up is its trailing lines, last first. The first line is the one that must
  matter — a time and what was booked, never a detail.
- **Anything a block might not draw lives somewhere a click can reach**: `Tooltip` and whatever
  `OnClick` opens. Hover is not enough on its own (a touch device never hovers), which is why
  the Hoy card's dropped `Confirmada · Lagos 1034` is still on the status dot, in the block's
  colour and the legend under the grid, and in the actions dialog.
- **The rule is the block's, so it is the same rule on every grid**: the Calendario keeps every
  line it has room for and loses only what it could never have drawn whole, and free-interval
  (`Background`) and overlay (`ReadOnly`) blocks pass through it unchanged.

---

## `NsTimeline`

Rows of bars over a range of days, `From` through `To`; **knows no domain, computes no pixel in
C#** — every position is a grid line counted in days and rows, and how wide a day of each scale and
how tall a row is lives in `ns-mud.css`. **The timeline owns its scroller on both axes**: a range
wider than its surface scrolls sideways inside it, never the page, with the label column pinned;
rows taller than the room its surface has left scroll down inside it, with the dates pinned, so no
bar is left without its date. That room is a ceiling (rows that fit are the box's height) and what
the surface has after everything else on it: `ns.js` measures it against the scroller around the
timeline and follows it as that changes. Under the dates and five rows it stops giving way and the
surface scrolls the rest; on a surface that does not scroll of its own the ceiling is the window's,
under the app bar (cases).
**A pinned name covers the today line and the links**, a group's as a task's: over the label
column at the row's full height, and over the rest of a group's name longer than it, which is
never cut. Past the name, the lines cross the group's row.
**A group's name stays under the dates while its rows scroll**, until the next group's pushes it
out; what the keyboard reaches is scrolled clear of it. Its row is taller than an item's, on a
ground of its own, and the names of its items are indented under it; those of a group with no name
are not.
**The names' column is wider where the surface has room**, measured on the panel, dialog or card
around the timeline and never on the window; on a phone or beside an open aside it is the narrow
one. Both widths and the one that parts them live in `ns-mud.css`; a surface that is none of the
three has the narrow one.
The caller computes every date: working days, holidays and scheduling are not the timeline's.

**`Scale` says what the dates name, and the days get narrower with it**: `Days` (the default) names
every day under its month, `Weeks` every week by its first day, a Monday, under its month, and
`Months` the months alone. A week the range cuts at its start is named by its first day drawn: its
Monday is a day the timeline does not draw. The name of a whole month reads whole in the three, and
a range that fits its surface fills it. Only the width of a day changes: a bar, a mark, a link and
the today line stand on the same days. **A bar is never narrower than a mark**, centred on its days,
so one of a single day is still seen and pressed. The control that picks the scale is the screen's
(`NsSegmentedControl`, above).
**A new scale leaves the day in the middle in the middle**, or as near as the ends of the range
allow, and the rows where they were scrolled (cases).

**A mouse drags the timeline from its rows**, on both axes: from an empty part, or from a bar or a
mark that does not move. The pointer is an open hand there, closed while it drags. The names and
the dates start no drag, so an item's name can be selected and a group's that folds is pressed. A
press that moved less than the threshold in `ns.js` is a click; past it, the release clicks
nothing. A finger scrolls the timeline natively, and the scrollbars stay as the way without a drag.

**It opens on `Now`**, centred beside the labels, or on `From` when `Now` is null or outside the
range, when it first has a size: one drawn in a tab nobody has opened waits for the tab. It opens
again only when `From` changes, so a filter, a reload over the same days or a visit to another tab
leaves the scroll where the person put it. Neither the height nor the opening day is a parameter.

`Groups` is `NsTimelineGroup(Label, Items)`, a header row each (a blank label draws none) over
one row per `NsTimelineItem(Id, Label, Start, End)`: a bar from its first day to its last
inclusive, or with `Mark` a single-day mark on `Start`. **An item outside the range keeps its row
and draws no bar**; one reaching past an edge is cut at it. `Links` are
`NsTimelineLink(From, To, Style)` by item id, from the end of one to the start of the other,
`Solid` or `Dashed` — what each kind means is the caller's; **a link whose either end is not drawn
draws nothing** (an id not handed, an end or a start outside the range). `Now` is the day of the
today line, handed in like `NsTimeGrid`'s; null draws none.

**`OnFold` lets the groups fold**: the name of every group with items becomes a native button with
an arrow and `aria-expanded`, and a press reports the group, which the caller tells apart by its
`Id`, never by its name. The timeline folds nothing: the caller hands the group back with `Folded`
changed. With nobody listening `Folded` does not count and every row is drawn; a group with no items
or no name never folds. Which groups start folded, a control that folds them all and remembering it
are the screen's.
**A folded group is one bar on its own row**, from the first day of its items to the last, cut at
the range's edges as an item's; with no item in the range there is none. It wears the group's
`Color` and `Tooltip`, or the house's primary and the name. It does not drag; a press on it asks to
open. **A link to an item inside reaches that bar**; one with both ends inside is not drawn, and
several between the same two bars in the same direction are one line, solid if any is.
**The group pressed stays in view with the focus on its name** (`ns.js`), and the days do not move.

**`OnClick` makes every bar and mark a native button**, named by the item's `Label`. **`OnMove`
hears a movable item (`Movable`) dragged along its row and dropped**: the item and the day its
first day now falls on, in whole days, measured by the browser (`nsapp.fractionAcross`). The
timeline moves nothing — the caller redraws with the new dates. A drop on the item's own first
day, on another row or one the browser could not measure reports nothing, and an item not
movable, or with nobody listening, does not drag. **In `Months` no item moves**, whatever its
`Movable` says: a day is too narrow there to be dropped on, so the drag is the timeline's. A drop
waits for the measure of its grab, a
round trip away on a slow circuit, so a quick drag is not lost. The drag takes no tab stop and no
key reports a day, so a listener offers its own keyboard path to the same move.

**A day that qualifies as a whole is `Tints`**, `DateOnly` → `NsTimeTint(Color, Label)` as
`NsTimeGrid`'s: a wash of its color from under the dates to the last row, across the groups' rows
and under every line, bar and mark. It answers no pointer, so a bar is dragged over it and dropped
on it as on any other day, and **the name is on the date**: after the full date on hover, and in
text a screen reader reads. Where the scale draws no date for the day, the nearest one says it: a
week's date its own day and then each named day of the week, and in `Months` a month's name each
named day of the month. A day outside the range draws nothing, and which days are shaded is the
caller's.

**An item's `Color` and a tint's reach a `style` only through `NsColorText`**, as a block's does; an
item without one wears the house's primary, and a tint without one draws no wash and keeps its name.

---

## `NsMonthGrid`

The whole weeks of a month, each day with its entries; **knows no domain, computes no pixel in
C#, reads no clock**. `Month` is any day of the month drawn and `FirstDayOfWeek` is Monday unless
the caller names another; days of the months beside it complete the first and last week, muted. The
arrows that change the month are the screen's.

`Items` are `NsMonthGridItem(Day, Label)`, drawn in their day in the order handed. Past `Limit` a
day shows the first ones and says how many are left. **An entry outside the days drawn shows
nowhere.** `Now` is the day marked as today, by a ring and a weight and never by color alone; null
marks none. `Tints` qualifies a day as a whole, as `NsTimeGrid`'s does: a wash under its entries
and its label beside its number. **An entry's `Color` and a tint's reach a `style` only through
`NsColorText`**.

**`OnClick` makes every entry a native button and `OnDayClick` every day's number and count of
entries left**, each reporting its own alone; with nobody listening nothing is a button. A day is
spoken by its full date and how many entries it has, listened to or not.

**Too narrow for seven columns of text, the seven columns stay and each day shows its count
instead of its entries.** The width asked is the grid's own, so a side panel on a wide window
narrows as a phone does. There the day's button takes the whole day and no entry can be pressed,
so a screen listening to `OnClick` listens to `OnDayClick` too and shows the day's entries from it.

---

## `NsDashboard`

The host rendering the cards each module contributes, gated per card and ordered by weight; the
contract stays vendor-free (`IDashboardContributor`, `DashboardItem`). **A card that renders
nothing takes its cell with it** — no card opts in. **`Empty` is what `NsDashboard` shows when
the gate left it no card at all**, rendered only after the gate has answered — an empty state
shown in front of cards that were about to arrive is the one-arrival rule broken.
`NsSubjectDashboard` has `Empty` too — the host that decides the subject's cards are all denied
is the one that says so, so a portal never stands blank under its title. Its gate answers for one
subject: with no subject it asks nothing and draws no `Empty`, and a new subject's pending gate
takes the last one's `Empty` away.

**`Silent` is what it shows when the gate left it cards and every one of them drew nothing** —
the host's own sentence for a page that would otherwise stand blank under its title, kept apart
from `Empty` because `Empty` answers the permission model and a product may already spend it on
something else (a portal). Which card stayed silent is decided inside the card's own render, so
the two halves of the decision sit where each can be known: `NsDashboard` draws `Silent` only
once **every card's read has answered** — `NsPartial.Handoff` counts the reads in flight against
a cascaded `DashboardReads` — and the stylesheet hides it while **any** card holds an element,
asking the same slot the collapse asks (`ns-mud.css`, `.ns-dashboard-silent`). A read counts from
the moment it starts, so a card reads in `OnInitializedAsync` or `NsLoad`'s `OnLoad` before any
other await, or its silence is taken for an answer. A host that gives no `Silent` renders exactly
what it rendered before. `NsSubjectDashboard` has no `Silent`: its cards draw no collapsing
cell to be silent in.

**The per-card gate is two checks, not one.** `DashboardItem.CardType`'s own authorize
attributes answer "may this session ever send this card's message" — coarse, because it cannot
see field constraints. A card whose actual send is narrower than that (a portal's own party, an
org-wide read a constrained grant can never satisfy) names a `DashboardItem.Eligible` —
`Func<SecurityManager?, Session?, bool>`, evaluated against the real `SecurityManager` and
`Session` `NsDashboard` resolves for the render — and `Allowed` drops the card when it answers
false, same as the coarse gate. A card with no `Eligible` is exactly as allowed as before; null
means the coarse gate's word is final.

**A `DashboardItem` with a `PageType` gets a door, and the door is the CARD's, not the grid's**:
the host resolves the address and the destination's title, gates them by the page's own
authorize attributes, and **cascades a `CardDoor`** — `NsCard` draws it at the end of its
header's row ([actions.md](actions.md)). A card's markup says nothing about being on a
dashboard, and nothing is positioned against a card's box.

**Every door opens on `Main`, with no exception a card can declare** (`CardDoor.Target`). A
dashboard card is a screen the session stays in, never one it passes through — the rule is the
link's own, written in [intentional-ui.md](../intentional-ui.md) under *Targets* — so
`NsDashboard` mints the same target for every card rather than leaving a knob for one to
override.

**Cards are merged by `Name`, not concatenated** (`DashboardItem.Merge`), so an app that mounted
a kit's cards **reorders, resizes, hides or re-gates one by naming it and only the field it
changes**. Which fields take the last value and which the first, and the registration order that
drives it, are the drawer's rule, written once in [navigation.md](navigation.md) — as is the
mount rule: a kit calls `AddDashboard<T>` from its own `Add<Kit>Dashboard()`, apart from
`Add<Kit>Components`, because **the kit offers and the app decides**. `AddDashboard<T>` registers
under whichever contract the class implements.

`NsSubjectDashboard<TSubject>` is the same host **about one row**, and **`TSubject` names which
dashboard**, so two subject dashboards cannot collect each other's cards. It merges the same way:
both hosts go through `NsDashboard.Allowed`, which merges before it gates. **It calls `Allowed`
with no `SecurityManager`/`Session`**, so an `Eligible` on a subject-dashboard item is answered
by the permissive default (`security is null || session is null || …`, every existing `Eligible`
lambda's own guard) and never actually narrows anything there — today no subject-dashboard
contributor declares one; a card that means to needs its own field check inside the card, the way
a card without `Eligible` at all already has to: `NsPartial.CanSend<T>(field, subjectId)`, which
answers no when no grant can admit that subject (permissions.md, The client consumes policies).

**A card reads through `NsPartial.Handoff`, never `Send`** — the prerender resolves the read and
persists the answer (the one read a region still sends there, *NsLoad*), the WebAssembly client adopts it, and the page load costs one query per card
instead of two. A subject card passes its subject as the scope. **One key is one answer for the
copies of a card**: a card drawn twice (the same card in two hosts) is persisted once and adopted by each copy on its first read, for as long as one copy stays
mounted — the state takes one write per key, and the second one throwing would empty every handoff
of the page; the guard is `NsPartial`'s, so a host mounts what it likes. A copy that reads again
sends, and its read outdates the arrival's answer: a copy mounted after it sends too, as does a
card mounted after every copy is gone. **The handoff is take-once, so where the card reads matters
as much as how**: a card with no subject reads once on mount — inside `NsLoad`'s `OnLoad` where it
has a region, in `OnInitializedAsync` where it does not — and a subject card keeps
`OnParametersSetAsync` but guards on the subject a read has STARTED for, claimed before the await.
Both hosts rebuild the parameter dictionary on every render, so anything else asks twice anyway
(cases). **A card shows nothing until its read has answered**: a zero, an "empty" or a "clear"
painted while the read is in flight is a claim, and a false one — the region below is what holds
that for a card that has one, and the header holds the cell meanwhile. Held by an architecture
test (`CardHandoffTests`), whose exemption list is one card that defers deliberately (cases).

**A card RE-READS when what it shows is saved somewhere else** — its region's `ReloadOn` names the
events (*NsLoad*), or, where the handler must filter one, `Subscribe<TEvent>` in `OnInitialized`
reloading its own region (`TillCard` is the shape). A card is the surface that
goes stale invisibly: the save happens on another screen, usually an aside or a modal opened
over the dashboard, which leaves the main route and the card standing with no return trip to
re-read on. Card by card and never one general `ISaved` on the host: each card hears the events
of **what it shows**, so one save wakes the two cards it moved and not twenty. It **re-reads**;
it never takes the new value out of the event's payload, which is a second source of truth for a
figure the books already own. Held by `CardSubscriptionTests`, whose exemption list is for a card
no door in the repo can move — with its reason beside the name.

**Where the door lives in another kit, the event belongs to the kit whose ledger moved.**
`DebtorsCard` is Accounting's and may not reference Sales or Optical, yet a cobro reaches the
books through Cobrar Venta and Cobrar OT as well as Nuevo Cobro. What those doors publish is
Accounting's own `BooksPosted` — payload-free, because what changed is a balance nobody holds —
beside their own `SaleSaved`/`WorkOrderSaved`. `StockChanged` is the same shape for Products.
A door that cannot be trusted to remember is better reached through a seam it already has to
pass: `TillGate.Through` publishes `BooksPosted` for every act that settles against a drawer,
so the four cobro doors and the next one say it without knowing they do.

---

## `NsLoad`

The region around content that had to be READ — a list, a card's figures, a counter. Three
states and no fourth: **not read yet** (nothing), **read** (`ChildContent`), **could not be
read** (the reason, and a Retry where a second try can pass, in the content's own place). So
a table, a card or a counter inside one exists only when a read produced it, which is what
keeps "no records" an answer about the data instead of an answer about the network.

- **`OnLoad` is the read, and the region runs it** — on a `Runner` belonging to that one read,
  which is what turns a `BusinessException` into a `Problem` and everything else into
  `SystemProblem.Unhandled()`, after logging that exception at Error
  ([surfaces.md](surfaces.md)). The failure is reported handled there, so nothing else answers
  it: **a load failure is never a toast** (it fades, and it carries no retry), and never the
  app-wide splash.
- **Pass `args.CancellationToken` to whatever the read sends** (`ReadEventArgs`). A read the
  region has superseded — a filter moved, a Retry pressed on top of a slow one — is cancelled,
  and the token is the only thing that stops it costing a round trip. It cannot corrupt the
  region either way: each read catches its own refusal in its own object, so the one that was
  replaced has nowhere to draw a failure over the rows the newer one brought back. **A replaced
  read's refusal reaches nobody** — not the region, not the surface, and not the host's
  `OnProblem`: a screen told "could not read" about an answer the region threw away acts on a
  failure that is not on screen, which is the same lie the region exists to stop
  (`NsLoadPagedListTests`).
- **The prerender sends no region read but a handoff.** A page rendered `InteractiveWebAssembly`
  is rendered twice, and the server's render sits under the splash until the client's first one:
  a read sent there is read again by the client and holds back the document's first byte. So in
  the prerender (a render mode assigned, the renderer not interactive yet) `NsPartial.Send` inside
  a region's read refuses to go out and cancels it, and the region stays not read yet, drawing
  nothing; `NsPartial.Handoff` still sends and persists, and the client adopts it. The same holds
  for `NsForm`'s `OnLoad` and `NsPage`'s `OnCreatedAsync`, which runs up to its first `Send`, so
  what it set before that is set for the prerendered markup. It is decided at the send because
  only the read knows which of the two it calls. A static render (no render mode, e.g.
  `[ExcludeFromInteractiveRouting]`) is the page's whole life and reads as always. A read that
  bypasses `NsPartial.Send` (an injected client, `Mediator` called directly) is not covered, which
  is one more reason to send through it (`PrerenderReadTests`).
- **A Retry is offered only where a second try can pass** — `Problem.IsRetryable()`, and
  `isRetryable` on the React side, by HTTP's own retry semantics: no response, a 5xx, 408 or
  429. Every other 4xx (`Forbidden`, `Unauthorized`, `FeatureUnavailable`, `NotFound`,
  `Conflict`, `RuleViolation`, input problems…) and `TenancyProblem.Suspended` — a 503 whose own
  contract says no retry changes it — draw the reason alone: a button that can only repeat the
  refusal is not an act. The same rule holds for `NsForm`'s load, `NsTable`'s failure strip and
  React's `NsLoad`.
- **The Retry re-runs `OnLoad` alone.** Nothing around the region reloads, and the page is not
  re-created.
- **`Reload()` is the same act from the screen's side** — a filter moved, a `*Saved` event
  arrived, a row was deleted. A screen keeps an `@ref` and re-reads through it, so its own
  re-reads and the user's Retry are one path with one failure surface.
- **A region declares what invalidates its read.** `ReloadOn="[typeof(PartySaved),
  typeof(ConsentSaved)]"` re-reads through `OnLoad` on each publish of one of them, as `Reload()`
  does, and lets go of them when it goes away: the subscription is part of declaring the read, so
  no screen has to remember to write it. `ReadOnce="true"` says instead that no door of the running
  app can change what the region shows during the visit — a legal notice is read once; a session's
  avatar, a consent, a card's figures are not. The retry still re-reads either way, and declaring
  both is refused at render. A handler that must filter the event (only the session's own party)
  keeps its own `Subscribe` and calls `Reload()`. A region that declares neither reads as before:
  the Stack does not refuse it, and whether a product does is its own architecture rule
  (`NsLoadTests`).
- **Nothing to read is not a failed read.** A load that legitimately finds nothing — an entity
  that does not exist yet, a search nobody matched — returns normally and the content renders
  its own empty state. Only a throw is a failure (the same distinction as the form's
  blank-by-design model, [forms.md](forms.md)).
- **A read that never happened is not one that came back empty either.** A load that returns
  early because it had nothing to send with — no active organization on a card scoped to one —
  produced no figures, so the content may not print any: it says which of the two it is
  (`DailySalesCard`). Zeros for a day nobody asked about read exactly like zeros for a day that
  had none.
- **The words are the sender's**, resolved through `ProblemManager.GetMessage` — the Stack
  invents no wording, so a reason that reads badly is fixed in its own kit's strings.
- **NsTable's own page reads follow the same rule.** A page whose `OnQuery` failed or was cancelled
  is not an answer: scroll mode appends nothing and does not advance, paged mode keeps the pager on
  the page shown, and the grid draws a failure strip instead of "No records", with a Retry where
  the refusal it reported is retryable.
- **A page answers `OnQuery` by assigning `Rows`, awaited or not.** The answer travels as the
  parameter, which moves when the page renders; a handler that returns without awaiting anything
  (a filter that refuses its pair and sets `DataPage<T>.Empty()`) inside a typed value's or a
  click's dispatch leaves that render queued, and the table waits for it before it reads `Rows`
  — in page mode, scroll mode and the export alike. A page never yields to pay for it
  (`NsTableSynchronousAnswerTests`).
- A failed read **replaces** the content rather than sitting above it: a filter that could not
  be applied leaves the previous filter's rows on screen, which is its own lie.

**Not every screen reads through one yet**: a screen that still loads from
`OnCreatedAsync`/`OnParametersSetAsync` gets the floor `NsPage` provides, not a surface of its
own. **A screen being touched for any reason converts**; a list page and a dashboard card
are the two shapes that earn it first.

- **A card's read inside `OnLoad` is still a `Handoff`, not a `Send`** — the region owns the
  three states and the retry, the handoff owns which side asks. `NsLoad` reads once, from its own
  `OnInitializedAsync`, so the two answer different halves and neither replaces the other: pass
  `args.CancellationToken` by name (`Handoff(message, cancellationToken: args.CancellationToken)`
  — the second positional parameter is the scope). The Retry re-reads for real: the prerendered
  answer was taken on the first pass and there is nothing left to adopt, which is what a retry
  should mean.
- **A PAGED list keeps its `OnQuery`: the pager asks for the page and the region reads it.** A
  grid with a server query renders what that query returned, so the read cannot move out of
  `OnQuery` — what moves is where it happens. `OnQuery` writes down the question and calls
  `Reload()`; `OnLoad` sends what is written down and nothing otherwise, which is what keeps the
  arrival to one round trip: a region that read the first page itself would have the grid ask for
  it again as it mounted. The question is spent by the read for the same reason — a Retry
  re-renders the grid, and a fresh grid asks for its page as it mounts. The screen's other
  re-reads (a filter, a `*Saved` event, a deleted row) stay on the table's own `Reload`, which is
  the only path that reaches the grid's query at all; the Retry is the door back from a failure,
  where there is no grid left to ask (`FittingMeasuresPage`, `FittingMeasuresPageRegionTests`).
  **The grid is on screen from the moment it ASKS, not from the moment its answer lands.** The
  flag that routes a re-read is raised in `OnQuery`, beside the question, and lowered only when
  the region reports a refusal — raised after the read instead, it leaves the length of a round
  trip in which a re-read takes the region's door, supersedes the read in flight and finds the
  question already spent: no rows, a mounted grid nobody asks again, and every later gesture
  repeating the no-op. The flag is the one thing on these screens that can go stale, so what
  lowers it has to be exactly the refusal that took the grid away — the rule above, that a
  replaced read's refusal reaches nobody, is what this recipe stands on
  (`NsLoadPagedListTests`).
  **Whether the rows arrived is a browser's word**: the grid lets the page's queued render land
  before it reads `Rows`, but whether the region's read has written them by then turns on how
  that read completes, and a unit test's mediator answers it the way no server does
  (`FittingMeasuresListReadingTests`). What a unit test can measure is the read and the question
  — one read on arrival, one on the Retry, and a re-read dispatched into the window that still
  ends holding its rows.
