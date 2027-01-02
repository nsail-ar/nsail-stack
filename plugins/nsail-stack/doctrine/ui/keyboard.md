# The keyboard contract

NSail is usable from the keyboard alone, on every screen. This page is what each control owes a
person who never touches the mouse, and the rule that makes it measurable: **a screen is done
when its walk is green.**

## The walk

A product's browser suite walks every page its route table lists — routes come from the table and
`MetadataProvider`, never a hand list — pressing Tab through the whole page, and asserts:

- every interactive element (button, link, field, tab, menu item, row action) is reached, in
  visual order;
- the focused element is visible: a ring that is drawn, not only a `:focus` rule;
- there is no trap: Tab and Shift+Tab leave every region, Esc closes every popover, menu and
  dialog and returns the cursor to what opened it, and Esc over a lookup's open list closes the
  list and leaves the surface behind it standing — the next Esc clears the value the lookup
  holds, if it holds one, and the one after closes that surface (a menu the
  pointer opened is the exception, [menus.md](menus.md)); on a page, an Esc nothing open answers
  presses the page's own control declaring it, and nothing where none does;
- Enter and Space activate what a click activates.

A screen that fails the walk is not done. A red that is not a one-line fix becomes a story
(`p1`, with the page and the key pressed) and is named in the walker's known list, with its
number, in the product that walks; nothing is silenced.

## The contract per control

| Control | Keys |
|---|---|
| `NsAutocomplete` and every lookup | the box is a tab stop; a browsed lookup opens its list with the first row highlighted, a `Lazy` one shows the create entry alone until something is typed; Arrow Down / Arrow Up move the highlight; Enter picks the highlighted row and closes the list, except on a searched term (`Lazy` or `OnSearch`) with several answers, where the first Enter leaves the list open to walk and the next one picks (one answer is taken by the first Enter, which in a `.ns-cells` row then also confirms the row and opens the next, or opens none in a table whose written rows end at their own confirm, [hosts.md](hosts.md)); a searched term Enter found no answer for stays in the box until the next character replaces it, unless Backspace, Delete, an arrow, Home, End, select-all or a press in the box comes first, which edits it; on a lookup's create entry, quick add or offer (the last rows Arrow Down reaches, in the order drawn, each enabled control of the offer a row of its own, past the line a list holding more answers than it shows draws and the line a term no row answers draws, which no key reaches) Enter does what its click does — opens the create route, adds the typed text, presses the offer's lit control, opening a menu with the cursor on its first control, which rows arriving after do not take, whose first Esc or Tab out returns it to the box — and picks nothing; the walk holds the same in a `.ns-cells` row, where the arrows and Enter are the row's again once the list is closed; Esc closes it and picks nothing, and with the list closed the next Esc clears a held value (the surface's Esc is the one after); a focused lookup holding a value has its text selected, so Delete or Backspace empties the box in one press and a character typed over it replaces it (a reader's burst included); the box emptied and left clears the value, and a term typed and left unpicked goes back to the held value; the (x), drawn only while a value is held, clears and puts the cursor back in the box; a `ReadOnly` or `Disabled` lookup has neither the (x) nor those keys; in the no-value mode (`OnPick`) every pick empties the box with the cursor in it, and there is no value for the (x) or those keys to clear; there a reader's Enter ends its entry even while its search is out, the keys after it are the next entry, and the entries are handed in the order they were scanned, and a term with several answers and none picked is replaced by the next scan as one with none is; the cursor staying in the box is the browser walk's ([fields.md](fields.md), *keyboard-complete* and *Every lookup can be emptied*) |
| `NsSelect`, `NsMultiSelect` | the readonly box is a tab stop with `role="combobox"`; Arrow Down, Enter and Space open the list, Esc closes it. In `NsSelect` alone (the WAI-ARIA select-only combobox): letters typed in quick succession make one prefix (a pause starts a new one) that marks the first option whose text starts with it, case and accents aside, opening the list if it was closed; Home and End mark the first and the last option the same way, and the arrows mark too; only Enter or a click chooses, and Esc leaves the value as it was. `NsMultiSelect`'s other keys are the vendor's |
| `NsDateField`, `NsDateTimeField`, `NsTimeField` | typed in the box; the picker opens from the keyboard and Esc returns the cursor to the box |
| `NsTable` | a sortable heading, a row action and a pager control are buttons or links, never a bare element with a click handler; a clickable row has a key for what the click does |
| `NsMenu`, `NsNavMenu` | the trigger is a tab stop; Enter or Space opens (Arrow Down walks a menu already open); a menu opened by key is dismissed by Esc and Tab from inside its list; one opened by a click, from the span around the trigger; either, from a field a block of it holds; Arrow Right or Enter on a submenu's row opens it; a menu or submenu opened by key puts the cursor on its first row, or on its first control where it holds no row, which rows its search draws after do not take, and an Esc that closes it returns the cursor to the trigger or row it came from ([menus.md](menus.md)) |
| Dialogs, drawers, `NsWizard` | focus lands inside on open, stays inside, and returns to what opened it on close ([forms.md](forms.md), *Focus on open*; [focus.md](focus.md) for the return) |
| `NsTabs` | the tab strip is one tab stop; arrows move between tabs |
| `NsSegmentedControl` | the group is one tab stop, the picked option; the four arrows move between the options, round at the ends, and pick none; Enter or Space picks the one reached; Tab and Shift+Tab leave the group from any option, and coming back lands on the picked one ([hosts.md](hosts.md)) |
| Toggles (`NsCheckBox`) | Space toggles |
| `NsPasswordField` | the eye is a button in the tab order and Enter / Space reveal |
| `NsTimeGrid`, `NsTimeBlock` | a block with a click is a native button, so Tab reaches it and Enter / Space press it; an untimed entry is one where the screen listens to `OnClick`, and takes no tab stop where it does not; a day's count of entries left, and the fold it turns into, is always a native button; a column's bare time is time, not a control: it takes no tab stop and no key reports a time on it, so a screen listening to `OnClickAt` offers the same action through a control of its own ([hosts.md](hosts.md)) |
| `NsTimeline` | an item with a click is a native button, so Tab reaches it and Enter / Space press it; so is the name of a group that folds, where Enter / Space fold or open it and the focus stays, and its folded bar takes no tab stop, the name being the keyboard's way; the drag that moves a bar takes no tab stop and no key reports a day, so a screen listening to `OnMove` offers the same move through a control of its own; the mouse's drag of the timeline itself has no key of its own, the scrollbars being the way without a drag; the control that picks the scale is the screen's, and a tab stop as any other ([hosts.md](hosts.md)) |
| `NsMonthGrid` | an entry, a day's number and its count of entries left are native buttons where the screen listens to them, so Tab reaches them and Enter / Space press them; nothing else in a day takes a tab stop; a grid too narrow for the entries' texts leaves one stop a day, its number ([hosts.md](hosts.md)) |

An interactive element is a native button, link or field. A `div` with a click handler is not
reached by Tab and does not answer Enter.

## Walked where it can be

The Stack proves in bUnit what the DOM expresses: the keys the vendor binds in Blazor
(`KeyboardContractLookupTests` for a browsed lookup, `NsAutocompleteReaderEnterTests` for a
searching one, `NsLookupCreateKeyboardTests` for the create entry, `NsAutocompleteQuickAddTests`
and `NsAutocompleteOfferTests` for the other two, `NsAutocompleteClearTests` for the (x) and
the keys that clear, `NsSelectTypeAheadTests` for `NsSelect`'s keys — the type-ahead, Home and
End as ns.js hands them to the house, a letter that joins the prefix marked as a repeat, and the
arrows, Enter, Space and Esc driven through the vendor's interceptor in process), and the
structure a Tab stop needs — a native element, no `tabindex="-1"`, not disabled
(`KeyboardContractSelectTests`, the sortable heading in `NsTableOrderTests`, a row's actions in
`NsTableActionsChromeTests`, the pager's controls in `NsTablePagerShrinkTests`, the date box in
`NsDateFieldTests`, a menu's trigger in `NsMenuTests`, the toggle in
`NsCheckBoxDirtyTrackingTests`). The controls that lack that structure are the Known reds below,
each pinned as it is. A time grid's listening column is pinned without one, being no control
(`NsTimeGridClickTests`), and so is a timeline's track (`NsTimelineTests`); a month grid's buttons are pinned in
`NsMonthGridTests`. A key the vendor reads through its key interceptor has two halves: the browser half (its JS listener, and ns.js taking a key from
it) never runs in bUnit; the C# half answers a key handed to the interceptor service in process
([testing.md](../testing.md), *bUnit*). The browser half, the visible ring and the whole-page
order are the browser walk's, in each product.

## Known reds

| Control | What | Why it stays |
|---|---|---|
| `NsPasswordField` | the eye is outside the tab order | the vendor draws its adornment button with `tabindex="-1"` and offers no parameter for it; a test pins the vendor's `tabindex="-1"` and fails the day it changes; the `p1` story's number goes here |
| `NsTextField` with `Copy` | the copy button is outside the tab order | the same vendor adornment as the eye; the box selects its whole value on focus, so Tab then Ctrl+C copies it; a test pins the vendor's `tabindex="-1"` |
| `NsTextField` with `Camera` | the camera button is outside the tab order, and no key opens the camera | the same vendor adornment as the eye; the keyboard's way to a code is the box itself, typed or a reader's burst, which the camera only stands in for; a test pins the vendor's `tabindex="-1"` |
| `NsTable` | a clickable row is a bare `tr` with a click handler: Tab does not reach it, Enter does not open it | the row click is the vendor's; a test pins the row without a tab stop; the `p1` story's number goes here |
| Grid cell Enter | a date typed in a cell and followed straight by Enter commits the previous value: `advanceCells` presses `.ns-row-commit` with the box still focused | the chord's blur-then-press in `activate` does not cover it; the `p1` story's number goes here |

## Owed

Not red, not yet proved: every key on `NsMultiSelect` (a bUnit case through the interceptor
still to write), ns.js handing a letter, Home or End typed in an `NsSelect` box to the house
instead of the vendor, and measuring the pause from the moment the field finished answering the
last letter (in a closed box the first letter renders the whole list before it is answered), the
date-and-time and time boxes' structure, the vendor's own answer to a menu's keys (bUnit pins
the house's: the face's Enter and a block's Esc and Tab, in `NsMenuTests`), dialogs and wizards,
tabs, and a picker typed into and followed straight by a chord (the blur-then-press in
`activate`). Each is the browser walk's or a bUnit case still to write; none is claimed by the tests
above.
