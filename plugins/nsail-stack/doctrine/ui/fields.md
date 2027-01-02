# Fields, lookups and files

The contracts of the input components. Read the part for the control you are placing.

The rules that decide *which* control and *what* it may say — intent over vendor, the combo
that comes full, the helper that is one line — stay in
[intentional-ui.md](../intentional-ui.md). The record behind them is in
[intentional-ui-cases-controls.md](../intentional-ui-cases-controls.md), under the same section names; a rule
marked *(cases)* has its story there.

---

## The catalog

`NsTextField`, `NsSearchField`, `NsPasswordField`, `NsSelect`, `NsMultiSelect`,
`NsAutocomplete`, `NsRadioGroup`, `NsDateField`, `NsDateTimeField`, `NsMoneyField`,
`NsColorField`, `NsFileUpload`, `NsMultiFileUpload`, plus `NsField` — field chrome alone
(label, outline, helper, problem line), for a field operated through composed controls
rather than one input. `NsFileUpload` and `NsRadioGroup` are built on it. They inherit
`NsFieldBase`, `NsAsyncFieldBase` or `NsLookupBase` (`NSail.Components`).

- **`NsFieldRefusal` is the catalog's one member with no chrome AT ALL** — no input, no label, no
  outline, only the refusal line — and it exists because **being rendered is what anchors an
  issue**: a member a composed editor edits without rendering a field for it (an attendee list
  whose rows are `PartyRef` while the refused member is a `List<Guid>`, so the list cannot share
  its `TValue`) has nothing to announce it, and its refusal falls to the form's foot as the
  generic "Valor inválido", prefixed by the member's label when that is translated. The editor places it; the **PAGE** writes its `For` against the model
  member, because `FieldIdentifier` resolves the object the member hangs off and an expression
  written inside the editor would name the editor. Clean it renders nothing, so the member costs
  the surface no height until something refuses it, and the words it does draw announce
  themselves (`role="alert"`): with no input there is no `aria-describedby` to hang on anything,
  so the clipped twin below is withheld too. Where the member IS rendered as an input, every
  other row of this catalog is the answer and a screen writes nothing
  ([forms.md](forms.md), *Placing a refusal*).

- **`NsRadioGroup` is for a closed, unchanging option set small enough to show whole** — the
  Items/ItemValue/ItemText projection is the same one `NsSelect` reads (an `IOption` sequence
  from `GetItems<TEnum>`, or a caller's own projection), so a screen swaps one for the other
  without touching how the list is built. A choice of how a screen draws what it shows is no
  form's value: that is `NsSegmentedControl` ([hosts.md](hosts.md)). `MudRadioGroup` draws no
  floating label of its own, so it composes `NsField` for that chrome rather than the raw vendor
  input `NsSelect` wraps.
- **Masks**: `NsTextField` takes a `Mask` in NSail's own vocabulary (`0` digit, `a` letter,
  `*` either, everything else a literal), presentation only — the bound value stays raw. The
  patterns are the consuming kit's knowledge (`PartyMasks`). **A date field wears none**, and
  that is a rule rather than an omission: see the typing contract below. A masked box also
  carries no select-on-focus marker: the mask engine owns its caret. An empty `Mask` is no mask.
- **`NsTextField` copies its value behind `Copy`** — one boolean, for a value shown once and
  carried elsewhere by hand (a generated password, a token, a link). An end button writes the
  bound value — raw, as a `Mask` leaves it — through `navigator.clipboard.writeText` and is
  named `Components.NsTextField.Copy`; once pressed it turns into the check, named
  `Components.NsTextField.Copied`, until the value changes. The answer sits where the press was,
  never a toast. The box stays typeable and an empty box draws no button, like the password's
  eye. A browser that refuses the clipboard (an http origin, a `Permissions-Policy`) leaves the
  button unchecked and the page standing: the value shown once must not go with an exception,
  and the box selects it on focus for a copy by hand. The button takes the end slot a `Suffix`
  would print in, so a box with both and a value draws the button.
- **`NsTextField` reads a code from the camera behind `Camera`** — one boolean, for a box a
  reader ends with Enter (a scan box). Where the browser has its own `BarcodeDetector` (Android
  Chrome) an end button, named `Components.NsTextField.Camera`, opens the rear camera over the
  screen (`nsapp.scanStart`, `ns.js`); the first EAN-13, EAN-8, UPC-A, UPC-E, Code 128 or QR it
  reads closes it and is entered as a reader's burst is: written to the box, then committed as by
  Enter (`OnCommit` and `OnEnterCommit`). A browser without the detector, or whose detector reads
  none of those formats, draws no button and gets no decoder of the house's instead — the box is
  what it was; an http origin that is not localhost is one of them, the detector and the camera
  being a secure context's alone. A refused camera, or one the browser could not open, is said
  under the box in its helper line — in the refusal's place when one stands — never a toast, and
  the box stays typeable; the next keystroke clears it. The camera is a modal: the cursor lands
  on its close button, stays inside, and Escape closes it before any surface behind
  (`EscapeHolds`) and before a page's own Esc control (`.ns-camera`, read by `ns.js`); every way
  out — a read, a close, a failure — hands the cursor back to the box.
  Two hands place it then, the vendor's trap handing it back to the button that opened the camera
  and the field's own, so the field's waits for the render that removed the camera and is the
  last. The camera is stopped by the field's id, never by its video, because a stop must still
  reach it after the render that removed the video — a field disposed mid-read is stopped the
  same way.
  The button takes the end slot a `Suffix` would print in; `Copy` with a value keeps it. The
  surface is one component, `NsCamera`, which `NsAutocomplete.Camera` opens too (below).
- **`NsTextField` prints its `Suffix` after the box behind `SuffixOutside`** — one boolean, for a
  fixed half too long for the box's end (a mail domain), which inside the box covers what is
  typed. The suffix is words after the box, seated on the input's baseline, in a row that wraps it
  under the box where both do not fit (`.ns-suffix-row`, `ns-mud.css`): neither is squeezed or
  cut. The typed text is right-aligned, so it reads against the half that follows it, and the
  input is described by the suffix's node ahead of any refusal, so a screen reader hears the
  fixed half with the field. The end slot stays the box's own: `Copy`, `Camera`, `KeyHint` and
  the reading spinner keep it. Off by default — a short suffix (a currency, a unit) stays inside
  the box, left-aligned text and all.
- **`NsHelp` says its paragraph with `Key` or `Text`.** `Key` is a **global** localization key,
  because the component cannot see the page whose prefix would scope it; `Text` is already
  resolved — a per-row fact that changes with the data — and doubles as the button's name; a
  `Text` wins over a `Key` given beside it, and an empty one falls back to the `Key` and the
  house's `Common.Help` name, so the button never goes unnamed. An optional `Icon` replaces the
  `?`, `Severity` tones the glyph (Error red, Warning yellow, Info its ordinary colour), since the
  paragraph does not render until it is asked for, and `Class` reaches the wrapper.

### Dates

- **`NsTimeField` takes typing on `NsDateTimeField`'s hour contract** (below), without the date box: `0930`, `930` and `9:30` are one time, and the clock dial stays as the mouse path. An emptied box hands back null where the bound type is nullable and keeps the held hour where it is not.

- **`NsDateField` hints its own shape**: the placeholder is the culture's field order in the
  language's letters, derived from both and hardcoded in neither.
- **A date box belongs to the browser until the field is left.** A mask on a MudPicker drops the
  vendor's own `onchange` wiring and drives **every keystroke through `oninput` into .NET**, so
  each key is a round trip that rewrites the whole box and a key typed while one is in flight is
  overwritten by the reply — a typed date that silently does not stick, under load, at any pace,
  Server render and WebAssembly alike. Unmasked, nothing is bound to the input event at all and
  the whole text arrives once, on change. What a mask would buy is delivered at **parse** time
  instead, by `DateTextConverter`, the one seam both date fields read and write through:
  - The separators need not be typed: the shape already says where they fall, so `07082026` is
    the same day as `07/08/2026`, and so are `7/8/2026` and `07/08/26`. The **field order is the
    culture's and is never negotiable** — the same digits are a different day under `es-AR` than
    under `en-US` — but the separators are, since the order is what carries the meaning.
  - **Once left, a readable box says its date in the culture's shape**: `07082026` becomes
    `07/08/2026` under `es`. While the person types the box holds exactly what they typed; the
    rewrite is the leave's, never a keystroke's. The vendor rewrites its text only when a date is
    handed in, so both date fields draw an internal `DateBox` that sets the text without reading
    it back. Unreadable text stays as typed, under its refusal.
  - Text the field cannot read raises **its own refusal** (`Problems.UnreadableDate`, naming
    the shape) and is **left standing in the box**, so the person can see what to fix. The
    vendor's alternative is its own English sentence over a box wiped blank.
  - **A refusal writes nothing and blocks the submit.** The vendor raises the same
    `DateChanged(null)` for a box somebody emptied and a box holding words, and only the
    converter can tell them apart, so the field writes the value through **only when nothing was
    refused** — a non-nullable binding would otherwise take `default(DateOnly)` (0001-01-01) or,
    on `NsDateTimeField`, today at the hour already chosen: a date nobody entered, under a
    visible refusal saying no date was read. The model keeping what it held is only half the
    answer, because Guardar would then save that other date as though it were the one on
    screen — so the refusal is also posted to the `EditContext` through `NsFieldBase`'s
    `GetOwnProblem`, the seam `Required` already travels, and `Validate()` answers false for as
    long as the box holds text nobody can read. **`GetOwnProblem` is the seam for any field
    whose own input can be unreadable**, not a date one: override it, call
    `NotifyOwnProblemChanged()` when the answer changes, and never hand a page an unreadable
    input as a value. A consequence worth knowing before writing an e2e: a form whose ONLY edit
    is an unreadable date is never dirty, so `NsSubmit` never lights up at all — reproducing the
    blocked save in a browser means landing a real edit first (`WorkOrderPromiseMovedTests`).
  - The other fields on that seam are `MailCopyAddressesField` (Directory) and `NsUrlField` —
    for the latter, the form is `novalidate`, so the native gate a `type="url"` input used to
    carry is the field's own rule now, read off the field's KIND rather than off a declaration
    because a URL box is a URL box wherever it stands. **Three rules come with owning a kind's
    gate.**
    - **A rule standing in for the browser's is MATCHED to it, never tightened**: what the
      browser took is already saved in some install, and a stricter box holds every Guardar on
      that screen over a value nobody came to edit. `Uri.TryCreate(..., Absolute)` plus the text
      carrying the scheme it parsed as is that reading — `IsWellFormedUriString` is not (it
      wants the escaped canonical form and refuses a space, a brace, a backslash Chromium
      normalizes), and `TryCreate` alone is loose the other way (it reads `//acme.com/x` as a
      path under a `file` scheme the text never carried, which Chromium refuses). **Where a
      match is impossible, the gap is a named class and its cost is written down** — here two.
      A scheme no door opens (`WebAddress.OpensScheme`: `https`, `http`, `mailto`): `tel:`,
      `ftp:`, `javascript:` and `data:` are absolute URLs a `type="url"` takes, and the value
      is drawn back as a link by whoever reads it, so an install holding one opens the screen
      clean but cannot save it until the link is fixed. And a domain no parser can read: Chromium takes `https://acme example/x`,
      `http://ac me.com`, `https:/acme.com` and `C:\x\y` as valid, `Uri` refuses all four
      (measured, Chrome 154 and Playwright's own build). Kept refused, because the house's one
      URL box is a link that travels literally into a message somebody receives — so the cost
      stands for that class alone: an install holding such an address opens the screen clean but
      cannot save it until the link is fixed.
    - **A refusal names its own motive, not the kind's.** `Problems.UnreadableAddress` says to
      write the address whole, which is a lie over `https://acme example/x` — that one is whole.
      The second motive gets the second row (`Problems.UnreadableAddressDomain`), the scheme the
      third (`Problems.UnreadableAddressScheme`): a field owning a gate owes as many sentences as
      the gate has reasons to refuse.
    - **A refusal read off `Value` rather than off a keystroke posts through `GetOwnProblem`
      ONLY**, never through a `GetErrorText` of the field's own: the date boxes' unreadable text and
      `MailCopyAddressesField` can draw theirs straight because it is empty until somebody
      types, while one computed from the value is true on the render the form opens on — drawn
      straight it greets the person refused over what the model brought, and refuses every
      letter of a scheme being typed. `NsFieldBase` already holds the moment for both halves.
  - The converter must reach the picker **before** the value does — Blazor assigns parameters
    in source order and the vendor writes its box as `Date` lands. **Never write `Text` back
    while the person types**: that is the clobber. Its `TextChanged`, which the vendor raises
    only when the box is left, redraws, re-posts the refusal and — for readable text alone —
    sets the culture's shape through `DateBox`; that write is the one `Text` takes.
- **`NsDateTimeField` is two boxes and ONE field, so a refusal marks both of them and says its
  sentence once.** A red date box beside a grey time box reads as the hour being fine when what
  was refused is the instant the pair spells together. The time half takes the vendor's own error
  class and an `aria-invalid` splat rather than the vendor's `Error` parameter: `Error` also
  renders the helper container under that box, with an empty line in it (measured,
  `NsDateRefusalSubmitTests`), and the words belong to the date box above — one field, one
  message, however many boxes it wears.
- **`NsDateTimeField`'s hour box takes typing on the date box's contract**, through its own
  seam, `TimeTextConverter`: no mask, the text read when the box is left, onto the date already
  held. The clock is 24 hours in every language, so the separator need not be typed — the
  minutes are the last two digits (`1430` is 14:30, `930` is 09:30). Text that is not an hour
  (`25:99`, `tarde`) raises **its own refusal** (`Problems.UnreadableTime`), is left standing,
  writes nothing and blocks the submit through `GetOwnProblem`; when both halves are refused,
  the date's sentence is the one said. **A box emptied and left keeps the hour held** and takes
  it back: the value always holds an hour, and the vendor hands the empty box over as null, which
  would land as midnight — an hour nobody entered, saved under no refusal. **An hour picked on
  the clock is the value**, as a day picked off the calendar is. Three vendor traps shape the
  wiring. `MudTimePicker`'s `Time` setter re-applies on every render, so the hour carries its own
  optimistic bet — the date half's, null while a refusal stands so the refused text is what the
  box keeps. The clock writes its box before it raises `TimeChanged`, so a readable text in the
  box places that bet as it arrives: the redraw it causes would otherwise hand the setter the
  held hour, which overwrites the pick and is then reported as an echo. And while
  its box holds unreadable text that setter raises `TimeChanged(null)` on every render, so the
  callback is bound with **no receiver** and the field renders only when it has something new to
  show; an ordinary callback renders after each raise, which is the next raise. `NsTimeField` is the
  same contract without the date box.
- **`NsDateField` takes no bound and derives one.** A field whose bound member declares
  `[NotFuture]` (`NSail.Messaging.Runtime.Validation`) hands the vendor a ceiling of the house's
  own `BusinessDate.Today`, so the calendar never offers the day the submit will refuse — the
  required mark's shape, one declaration read by both ends. A member declaring nothing keeps the
  vendor's unbounded calendar, and a value **already past the bound still displays**:
  MudDatePicker reads the ceiling when a day is picked or typed, never when one is handed in
  (measured, `NsCodedRefusalTests`), so deriving it cannot quietly empty a row on file. There is
  no `Min`/`Max` parameter here on purpose (the one bound a parameter carries is another field's, below) — the difference from `NsMoneyField` below is whose
  rule it is: money's bound is the **caller's** (a range no annotation can express, said on the
  field), a date's is the **message's**, and a page that wrote it beside the declaration would be
  keeping a second copy of it.
- **A Desde/Hasta pair bounds itself: the later field takes `NotBefore="@_filter.From"`** (and
  `NotBeforeLabel` for the words). Its calendar starts at that day and a day before it is refused
  under the later field — «No puede ser anterior a Desde», `Problems.NotBefore` — through the
  same own-problem seam as an unreadable date, so the submit holds too. Being read off the
  value it posts through `GetOwnProblem` only (the rule above): a day typed or picked in the
  field is refused at once and lifted when the earlier field moves, while one nobody touched
  (a Desde moved past a filled Hasta, a page opened on an inverted pair) is held until the form
  asks, never drawn on open. This is
  the bound that is **another field's**, which is why it is a parameter where the message's own
  stays derived. An inverted range read as an empty report is a lie about the data.
- **A `DateTimeOffset` binds as an instant read on the reader's clock.** Both date fields show the
  day and hour of that instant in the host's local zone (`TimeZoneInfo.Local`, the zone
  `BusinessDate.Today` and the `[NotFuture]` ceiling already use), never the wall clock of the
  offset stored with it, and what they hand back is the picked local wall time with that zone's
  offset — so an untouched value saves the same instant. A reader east of UTC therefore sees the
  next day for a late-evening UTC value. A business date stays `DateOnly` (`data.md`): the
  offset is for instants, not for dates.

### Numbers and money

- **Every numeric box reads and writes the READER's notation.** The vendor's `Culture` defaults
  to `CultureInfo.InvariantCulture`, under which a Spanish keyboard's decimal comma is a
  THOUSANDS separator: "0,5" arrives as 5 and "−0,25" as −25. `NsNumericField`,
  `NsPercentField`, `NsDurationField` and `NsMoneyField` all pass `RegionCulture.For(Language)`
  — the app's language mapped to a region once, never a `CultureInfo` per field and never the
  server thread's. A new field over a vendor input that parses text owes the same parameter;
  the box is plain `type="text"` with `inputmode="decimal"`, so no browser locale stands between
  what is typed and what the converter reads (measured, `NsNumericFieldCultureTests`).
- **…and reads the one separator key the keyboard has.** A numeric keypad carries a single
  separator and it is a DOT, whatever the reader's notation is, so under es-AR a graduation typed
  "-2.25" reached the vendor's parser as −225: the dot read as a grouping, and the receta that
  travelled to the taller ground a lens nobody prescribed (nsail#2165). All four boxes pass
  `FigureConverter<T>`, which rewrites a dot to the notation's own decimal separator before the
  vendor parses — so both keys reach the same figure and the box still writes the reader's comma
  back. It rewrites only a dot that cannot ALREADY be read: nothing happens under a notation
  whose decimal separator is the dot, a figure already carrying its decimal separator
  ("48.600,25") is grouped and reads as it stands, and in a notation that groups WITH the dot a
  group — three digits, the figure ending there — keeps the one reading it has, so an importe
  typed "48.600" is still forty-eight thousand six hundred (measured, same class). The vendor's
  `DefaultConverter` is sealed, so the converter wraps one; it is an `ICultureAwareConverter` for
  the same reason that one is, which is what lets a Mud form component fill its `Culture` and
  `Format` from the field's own two parameters — the notation is still said once, on the field.
- **`NsMoneyField` takes `Min`/`Max`, and the bound is the caller's rule** — a screen that
  already knows the range (Autorizar's covered amount, bounded by the order's own total; a
  product's `Price`, floored at zero) says it on the field instead of only after the send. Both
  are **assignment sentinels**, the shape `NsNumericField.Step` set: unset keeps the vendor's
  default, because `TValue` may be a non-nullable numeric with no null to compare against, so a
  null check would read "no bound" as "bound to nothing". The bound reaches the input as
  `min`/`max` **and** as the spinbutton's `aria-valuemin`/`aria-valuemax`, so it is announced and
  not only drawn, and the vendor clamps a figure typed past it rather than handing the value back
  out of range (measured, `NsMoneyFieldBoundsTests`). The field words nothing — the refusal's
  sentence is the sender's, from its own kit's strings, and the server refuses the same range for
  every other caller.
- **A numeric box draws spin buttons only where its value has a step.** `NsMoneyField` and
  `NsPercentField` draw none: a price has no step, a percent is a fraction under `Format="P"` so
  the vendor's default step of 1 would move it a hundred points, and in a slot as narrow as
  `.ns-money-slot` or a grid column the buttons cover the right end of the figure. `NsNumericField`
  keeps them because its caller sets the `Step` they take (a diopter steps by 0.25), and
  `NsDurationField` because its figure is a count of hours, so the vendor's step of 1 is one
  hour. Inside a grid the arrow keys are the grid's either way — the buttons answer only a
  pointer.
- **A figure in the install's own currency wears no code.** `NsMoneyField` renders `N2` in the
  reader's grouping — character for character what every total, saldo and list cell writes
  beside it — and shows a code only when its `Currency` is set; a figure written as text takes
  the same rule from `NsMoneyText.Of(amount, currency)`. A caller sets it only for an amount in
  ANOTHER currency: `CurrencyRef.ForeignCode` (Accounting) answers the code for any currency but
  the functional one and null for that one, so a document that can be counted elsewhere — a
  settlement, a supplier's price list, a fixed selling rule — hands its currency's `ForeignCode`,
  and every other document hands nothing. Never `Format="C"`: it prints the region's sign
  whatever the amount is really in.
- **`NsNumericField` takes no bound and hands the vendor none.** A measure's range is the
  *message's* rule, like a date's, and the declaration already refuses it at both ends — the
  validator draws the catalog's sentence under the field on the Save or when a box typed into is
  left, never on the keystroke (`PrescriptionRangeAttribute`, Optical; *The required mark is
  derived, never written* below).
  **Being a `Range` is what lets the bound be READ; only `ICodedValidation` is what makes the
  field SAY the rule** — `RefusalWords` words every attribute from the catalog, so a plain
  `[Range]` is refused with its bounds ("Tiene que estar entre {from} y {to}") and a coded one
  says the rule itself.
  The Issue carries the `{from}`/`{to}` the attribute declared, and a refusal that carries
  both reads `Problems.OutOfRangeBetween` ("Tiene que estar entre {from} y {to}"); the bare
  `Problems.OutOfRange` answers an `AddOutOfRange(field)` minted with no bounds. **A bound a
  person should READ in the rule's own words is said by a row of the kit's own** — scoped
  (`Problems.OutOfRange.{member}`, which wins over both) or under a code of its own — which is
  the same ladder Directory's Característica takes. That is why the
  precedent above is a `Range` *and* coded: the floor is that no field ever draws a member's
  name or a pattern, and a specific sentence is what a code buys on top of it.
  The vendor's `Min`/`Max` are withheld on purpose:
  they **clamp** a typed figure to the bound (measured, `NsMoneyFieldBoundsTests`), which is
  right for money — the caller's own ceiling, agreed before the send — and wrong for a
  graduation, where a slipped +45 quietly becoming +30 is a wrong lens nobody was told about.
  A refusal in words is the answer there; clamping is silence. A product's `MinimumStock` is the
  second caller and takes the same side: -5 clamped to 0 would be a stock alert nobody knows is
  off, so `[NotNegative]` refuses it in words.
- **`NsNumericField` writes a measure ungrouped, with the decimals it really has.** The culture
  above settles the separator; the vendor's *format* defaults to none, so a measure would come
  out of its `decimal(18,3)` column wearing that scale — a minimum stock of ten reading
  "10.000", which is ten thousand in es-AR. The field formats through `NsQuantityText.Format`:
  every decimal the figure really has and no zero it does not. Two constraints decide that
  format and neither is cosmetic. It keeps as many decimal places as a `decimal` can hold (28)
  because **MudNumericField parses the text it wrote back into the binding when the field is
  left**, so a format that rounds the box rounds the value. And it **never groups**, unlike
  `NsMoneyField`: a factura's number rides this same field as a `long`, and "12.345" is not the
  voucher 12345. A quantity written as text takes the same rule from `NsQuantityText.Of(quantity)`
  — the twin of `NsMoneyText.Of` — so a saldo in a list cell, a stock hint and the same figure in
  a field never read as three figures, and a screen never keeps a private reading of its own.
  **The boundary is reach, not the kind of surface**: an app's Web host references that app's
  Shared, so `WorkOrderTicketDocument`'s printed measures take the seam like a cell does. It ends
  at a **kit's** WebApi, which references no component project and spells the measure `"0.##"` of
  its own (`SaleTicketDocument`, `VoucherDocument`, `SaleTicketPdfEndpoint`'s share of an Ajuste —
  the same figure the screen beside it says), and at `BusinessProblem`, whose `"0.####"` lives in
  `NSail.Types`, under the components rather than beside them.
- **A measure whose domain writes it a certain way passes that reading through `Format`.** Unset
  is the plain measure above, which is what a DNP, a segment height and a stock want — the ticket
  the bench reads prints them through `NsQuantityText.Of`, so the box beside it reads the same
  way, and a figure *derived* from two of them (`EyesEditor`'s DNP total) reads by that seam too
  rather than by the scale its own sum happens to carry. A graduation is the other case: it is
  signed to two decimals on every receta in the country, so Editar Receta's sphere/cylinder/Add
  boxes and the cristal's stocking window carry `DiopterText.Format`, and `EyeFormat` and the name
  a lens variant is bred under read through the same member — one notation, one place, whoever
  prints it. What a site passes is a **named domain reading and never a literal format string in
  a page**: a literal is a screen's private reading with extra steps, which is the thing this
  whole rule exists to refuse. A named reading owes the field every decimal its column can hold —
  the vendor parses the text back into the binding — so `DiopterText` may round to two only
  because every diopter column is `numeric(5,2)`.

### Password and color

- **`NsPasswordField` scores what is typed behind `Strength`** — one boolean, never a
  component of its own: the verdict has no meaning apart from the value it scores, so it rides
  the field and lands in the same under-field zone as the hint. Weak/Medium/Strong come from
  `PasswordScore.Measure` (`NSail.Components`, vendor-free and pinned by its own test); the
  bar is always drawn, empty and quiet while the field is empty, so the box never changes size
  as the first character goes in or the last comes out. **It is advice and never a gate** —
  NSail has no password policy, and giving it one reaches `SetPassword`, the invitation flow and every seeded account.
- **`NsPasswordField` says a secret is on file behind `IsStored`, inside the box.** A write-only
  credential never travels back, so the box opens empty on every visit and "nothing is stored"
  looks exactly like "the secret is stored and not shown". While the flag is on and the box is
  empty, the label stays floated, the placeholder reads `Components.NsPasswordField.Stored` (the mask alone, no word)
  and a check at the end of the box carries `Components.NsPasswordField.StoredHint` (the whole
  sentence, leave it empty to keep it) as its whisper (`NsTooltip`) and its label, and the input
  carries the same sentence as `aria-description`, since the check is a sibling no reference from
  the input reaches; the glyph takes
  the field's ink, since the status ink is a list's channel ([styling.md](styling.md)). There is no helper row, so a narrow settings
  grid keeps its row height; the mask alone cannot hold the sentence and an icon alone is
  invisible at a glance. An explicit `Helper` or `Placeholder` still wins, and once something is
  typed both go. It is one boolean rather than a per-screen string so no screen copies the
  sentence by hand; the server side of the same contract is a derived `HasXxx` on the settings
  type ([settings.md](settings.md), *A secret is write-only*) and a save that reads a blank field
  as "unchanged" (Storage: unless the target moved).
- **A read-only picker reads as read-only.** `NsSelect`, `NsMultiSelect`, `NsDateField`, `NsTimeField`,
  `NsDateTimeField`, `NsColorField` and `NsAutocomplete` draw no vendor end adornment (arrow, calendar,
  clock, palette) when the field is `ReadOnly` or under an `NsForm ReadOnly`, and focus does not light the border or the label
  (`ns-mud.css`, off the field's `aria-readonly`): a mark that opens nothing invites a click that does nothing.
  A `Lazy` lookup's passive glyph is not the vendor's adornment and stays (see the glyph rule below), and a browsed
  lookup keeps its end while it reads (the spinner has no other home). The focus rule is wider than the pickers:
  it hangs off `aria-readonly`, which every read-only field carries on every box it draws (both of an
  `NsDateTimeField`), so a text, money or duration field at rest does not light on focus either.
- **`NsPasswordField` draws an eye that reveals what is typed.** A pasted secret is long and a box of
  dots cannot be checked before it is saved, so every password box carries an end button that
  flips it between password and text (`Components.NsPasswordField.Show` / `.Hide` as its label).
  It reveals **only what is typed**: a stored secret never travels back, so an empty box under
  `IsStored` has nothing to show and keeps its check, and the eye comes with the first character;
  a disabled or read-only box draws none. The reveal is the field's own state, never a parameter
  and never kept past the page.
- **`NsPasswordField` always carries an `autocomplete` token**: `current-password`, or
  `new-password` under `IsNew` or `IsStored` — a stored third-party secret is never this site's
  login, and a box the browser fills with it stops being blank, which the save reads as a
  replacement (settings.md); a caller's `Autocomplete` wins.
- **`NsDurationField` refuses a span `TimeSpan` cannot hold** as its own field problem and keeps
  the model's value; the refusal lifts on the next readable keystroke or when the page writes
  another value behind the field — a read that lands is not a reason to keep blocking Save.
  `NsMultiSelect` is an `NsFieldBase<IReadOnlyList<TValue>>` like any field;
  the vendor re-raises a selection the model hands it, so a set equal to the held one is an echo,
  never an edit (forms.md).
- **`NsColorField` takes a typed hex, not only a dropdown pick.** The box holds a plain
  6-digit hex — no alpha channel — matching what every caller already stores; text that
  isn't a color never reaches the model (`NsColorText` is the second line behind the
  vendor's own filter). *Accepted debt: the box itself keeps showing the refused text on
  screen — the vendor never calls back into `TextChanged` for text it rejects, so nothing
  tells the field to redraw over it.*

---

## What the box holds is what the form submits

**A text-shaped box commits every keystroke, and there is no knob that says otherwise — except
`NsSearchField`, whose `Debounce` defaults to 300 ms.**
`NsTextField`, `NsTextArea`, `NsEmailField`, `NsPhoneField`, `NsUrlField`, `NsPasswordField`,
`NsSearchField`, `NsNumericField`, `NsMoneyField`, `NsPercentField` and `NsDurationField` each
hardcode the vendor's `Immediate` on. With it off the input carries **no `oninput` handler at
all** and the value reaches the model on `onchange`, which for a text input is the blur: a
Nombre typed and Guardar pressed without leaving the box is refused as `Obligatorio` under a
field visibly holding the text, and the second press saves it (nsail#1937). There is no knob
for the other answer — a field that commits late cannot be written.

**What commits live is not what is judged live: a field shows its refusal only once the person
has left it after typing into it, or the form has submitted.** Typing validates nothing out loud —
reward early, punish late. Leaving a text-shaped box the person typed into since it took the
cursor validates it (`LeftFields` on the `EditContext`, read by `NsDataAnnotationsValidator`), and
a submit validates every field. A focus and a blur alone judge nothing: an autofocused, empty,
required Nombre left by the first click would draw its line and move that click's target down
before its mouseup, so its `Obligatorio` waits for the Save (`NsDeclaredRefusalMomentTests`).
After a submit every field re-validates per keystroke; after a leave only the one it refused
does, so the refusal lifts the instant the value is right, with no second blur. A box left clean
stays quiet when retyped. A field that commits a whole value per act (a pick, a tick) has nothing
to wait for and is judged at once. `Immediate` stays for what reads the value live — a strength
bar, a filter, a total: only when the refusal is drawn changes.

- **The parameter does not exist, so neither does the mistake.** It was dropped from
  `NsFieldBase` rather than flipped — a knob nobody may set to the wrong value is a rule
  enforced by a review ([principles.md](../principles.md), *Remove the possibility*). It was
  dead on `NsSelect` and `NsAutocomplete` anyway: a select's value comes from a pick, and the
  lookup binds the selected ITEM, not the text its search is typed into.
- **The vendor wires `oninput` INSTEAD of `onchange`, never both.** For a text input this is a
  superset of the gestures — typing, paste, cut, undo, autofill and the numeric spinners all
  raise `input` — and `onblur` still runs, so a figure still formats when the box is left. What
  it costs is a test: bUnit's `Change()` now names an event the element has no handler for
  ([testing.md](../testing.md)).
- **A figure box is safe to hear every keystroke, and a date box is not.** A decimal is typed
  through a state that reads as a whole number, so what matters is that the vendor keeps drawing
  the half-typed separator rather than reformatting over it — measured, in both notations the
  house reads. The date boxes commit on the leave instead, and that is a rule rather than an
  omission: `MudPicker.ImmediateText` is their version of the same knob and it stays off,
  because `DateText` reads `15/8/2` as the year 2002 — a picker hearing every keystroke would
  commit a real wrong date and redraw the box over what is being typed (the round-trip trap the
  *Dates* section above measures in full). `NsColorField` is on the leave for the same reason: a
  half-typed hex parses as a real other colour. Those — `NsDateField`, `NsDateTimeField`,
  `NsTimeField`, `NsColorField` — are the whole exception, and they are the pickers.
  A key chord that presses a control (`ns.js` `activate`) leaves the focused box first, as a
  mouse press does, so a typed date is committed before Ctrl+Enter submits; the cursor then
  returns to the box, never the document body.
- **`NsSearchField` waits for the typing to settle.** Its `Debounce` is 300 ms so a reactive
  filter queries once per burst; `Debounce="0"` is the opt-in for instant. Bound inside a form,
  a value typed and submitted inside that span has not reached the model yet, so a search box
  that is a form member sets `Debounce="0"`; one that filters a list keeps the default.

### `ValueChanged` answers what the value IS; `OnCommit` answers that the person is DONE

**A handler that takes the value somewhere else, or sends it, hangs on `OnCommit` and never on
`ValueChanged`.** The binding moves on the keystroke by the rule above, so a handler on it runs
once per character: a chip list took one mailbox per letter and spent its cap of three on
`a`, `n`, `a@`; a price cell typed from 1500 to 2350 published 2, 23 and 235 on the way, each a
real price; a barcode row sent thirteen saves for one EAN (nsail#1937). `OnCommit` is raised
when the entry ENDS — Enter pressed, or the box left — carrying what the box holds.

- **It lives on `NsTextFieldBase`, which only the typed family inherits.** Not on `NsFieldBase`:
  a select's and a lookup's value arrives whole from a pick, and the pickers above commit on the
  leave already, so a knob there would be one that means nothing
  ([principles.md](../principles.md), *Remove the possibility* — the same reading that deleted
  `Immediate`).
- **Enter is not an ending in `NsTextArea`**, where it is itself text (`CommitsOnEnter`) — and
  inside a composer, where it sends, the key is the Enter policy's and not this seam's
  ([forms.md](forms.md), *The composer*).
- **`OnEnterCommit` is the Enter alone** — the same value `OnCommit` carries at the same moment,
  withheld on the leave, for an act only a deliberate key should fire: a reader's burst ending on
  Enter opens the record its term names, where a box merely losing the cursor must open nothing.
  A debounced box cannot answer that through `ValueChanged`, which is still carrying the
  keystroke BEFORE the one Enter ends — a span the Enter lands inside — so `NsSearchField` tracks
  its text undebounced for any box answering `OnCommit` or `OnEnterCommit` (`HoldTyped`) and
  leaves every other caller on the vendor's untouched path. A list reaches it as `NsPageHeader.SearchCommitted`
  ([surfaces.md](surfaces.md)).
- **A field that TAKES the text takes it at the end of the entry, and the submit is not that
  end.** The heading above is about a box whose value IS the form's — a chip list's entry box is
  not: what it holds becomes a chip, and until it does, the submit saves without it. So
  `MailCopyAddressesField` takes a mailbox on Enter or on the box being left, so an address still
  standing in the box when Guardar is pressed rides on the click's own blur landing first — the
  very race this section exists about. **It is the design and not a gap**: a half-typed mailbox is
  not a mailbox, and taking one per keystroke is what spent the field's cap of three on `a`, `n`,
  `a@`. A new field of this shape owes the same reading, and owes the person a visible gesture —
  a chip appears — rather than a silent save.
- **The Enter that ends the entry is not the form's.** A text input inside a form with a submit
  button saves the whole document on Enter — the browser's implicit submission — so the very
  keystroke that takes a mailbox into the list, or a scanned code into a line, would also press
  Guardar. A box with something hanging on `OnCommit` takes the key: `TakesEnter` stamps
  `data-ns-commits` on its input and the keyboard layer prevents that default for it (`ns.js`,
  the same listener that answers an open combobox's Enter). The mark is read off the DOM at the
  keystroke rather than written in the markup, because which boxes answer Enter is a property
  of the box and not of the render. It is one read of the one Enter policy, which is where what
  Enter does everywhere else is written ([forms.md](forms.md), *Enter*).
- **It is inert without a handler.** Every field in the house that only binds is untouched by
  the seam: the leave and the Enter stay the vendor's own business there — what that field's
  Enter does is the FORM's question, answered by the policy and not by the box.
- **It carries what the box holds, and an ended entry is not remembered.** The text typed is
  kept only because a box bound by `Value` alone — `PolicyConstraintsEditor`'s reference id,
  which reads the text only once it parses — never has the keystroke written back to it, so
  `Value` is not what the box has. It is dropped the moment the entry ends: the vendor text
  boxes, unlike the pickers, say nothing when a value is pushed INTO them, so a member the
  screen moves itself reaches the box unheard, and a field still holding the old text would
  commit it on the next leave — a value nobody typed, over one somebody did.
- **A bUnit suite proving a take or a save acts through the end of the entry** — `Input(…)` then
  `Blur()` or `KeyDown(Key.Enter)` — and `AwaitedActTests` (enforced in the products' repository) gates those two acts like the other
  four ([testing.md](../testing.md)).

---

## The required mark is derived, never written

**A field whose bound member declares `[Required]` marks itself, and no page says so twice.**
`NsFieldBase` reads the attribute off the member the binding expression already names for the
label, so the asterisk cannot drift from the declaration it is about — no screen marks three of
its required fields and leaves the fourth bare.

- **The mark reads exactly what refuses.** The derivation is scoped to the `EditContext`'s own
  model **plus whatever a member opened to it** (`[Validated]`, messaging.md) — which is what
  `NsDataAnnotationsValidator` validates and what `MessageValidator` walks on the wire, from one
  reading (`ValidatedModels`). A `[Required]` on a **row** model nothing opened — a sale line's
  `Description`, a channel's `Value` — is enforced by neither end, so it is neither marked nor
  refused; a model a message opened is refused at both ends and marked like the message's own.
  **A `[Validated]` collection opens every one of its elements the same way**: `ValidatedModels`
  reaches each row rather than the list, so a field inside an `NsListEditor` or editable
  `NsTable` row marks and refuses exactly as a message's own field does, with no second
  `EditContext` of its own. The server's refusal names the row by its index
  (`Addresses[1].Street`, messaging.md), which `NsForm`'s own field resolver reads by indexing
  into the collection; the row has to be rendered to carry it — a closed row claims no field, so
  its refusal falls to the host's foot like any other unplaced issue (*Placing a refusal*,
  forms.md).
  **A row host asks the row's own bound before the row is allowed to close, never after.**
  `IFormRow.Settle` runs before the document's own `Validate()` (forms.md), so a row the ambient
  validator would otherwise refuse has already unmounted by the time that pass runs — a value
  blocked in silence, the one answer a refusal may never give (*What the box holds is what the
  form submits*). So the commit of a `[Validated]`-opened row validates it right then, the same
  walk and the same wording `NsDataAnnotationsValidator` uses — `RowAnnotations`, asked by both
  hosts so one open row owes one rule — and keeps the row open under its own reason when it
  refuses, the same contract an `OnCommit`-decided refusal already carries extended to one a
  plain declaration decides. A row no member opened with `[Validated]` takes none of this.
  **A SERVER-only rule — one a `[Validated]` reaches that no DataAnnotation mirrors — therefore
  answers at the host's foot and never on a row**: the submit settled and closed that row before
  anything was sent, which is the same reason the row's own rule is asked at all.
- **The same reading answers for a bound, not only a mark.** `NsFieldBase.Declared<T>()` hands a
  field whatever attribute its bound member declares, under that same scope: `NsDateField`'s
  calendar ceiling comes off `[NotFuture]`, and a text box's `maxlength` off `[MaxLength]` or
  `[StringLength]` — both, and any subclass of either (`[SearchTerm]`), since the wire words them
  as one refusal (`MessageValidator`). A field that draws anything from a declaration draws it
  from the declaration that will refuse.
- **A bound the box draws refuses the next character, never the value on file.** `maxlength`
  stops typing and pasting past the declared length and leaves what is already in the box
  alone, so a value longer than the bound — a column that used to be wider, a record from an
  import — still displays whole and still submits (`NsDeclaredLengthTests`). A derived bound
  that truncated would destroy data on a screen nobody edited, which is why the date ceiling is
  held to the same measurement.
- **A length bounds the boxes whose value IS their text, and no others.** The seven string boxes
  (`NsTextFieldBase.MaxTypedLength`); never the figure family, which holds a FORMATTED number a
  character count would measure the group separators of — a number is refused by its range
  (messaging.md). A masked box carries no cap at all: the vendor's mask input draws none, and the
  declaration bounds the raw value while the box holds the formatted text, so a cap there would
  stop the typing short of the value's own last character.
- **Only an annotation that CAN refuse is derived from.** `RequiredAttribute` passes any non-null
  boxed value, so on a **non-nullable value type** — `[Required] int Number`, a `bool`, an enum, a
  `Guid` bound as `Guid` — it is already satisfied at the type's own default and refuses nothing at
  either end. `RequiredMembers` derives the mark only for a reference type or a `Nullable<T>`;
  those other members are marked by the `Required` parameter or not at all, since an asterisk no
  validator will honour is the same lie as a refused field left bare (`NsFieldRequiredMarkTests`).
- **`Required` survives as the override, for what an annotation cannot express**: a requirement
  that holds only sometimes (`CreateStorePage`'s `Required="@(_model.Kind == StoreKind.External)"`)
  and a non-nullable binding whose "empty" is a sentinel `RequiredAttribute` never rejects (a
  `Guid` bound as `Guid` — `Guid.Empty` boxes non-null). It is also the only half that feeds the
  field's own client-side required check — which is what keeps the mark and the refusal minted
  together on exactly the types the annotation cannot see; on the derived half the validator
  already refuses, and adding it there would only draw the same word twice.
- **A rule the member cannot declare is handed to the field by its caller (`Rule`)**: the value
  in, the key of the problem it refuses out, or null. It exists for a rule that lives in a kit —
  a channel's address format — on a member the Stack's annotations cannot carry, which
  otherwise reaches the screen only as the server's Problem, one submit after the browser's own
  refusals. The field holds no version of the rule: the caller hands its one copy, and the key
  is the one the server's Problem carries, so both ends word it alike. It is posted to the
  field's own store beside `Required`, so it is drawn and lifted at the same moments
  (`NsOneRoundRefusalTests`).
- **The first Save, or a leave that refused, raises that own check; from then on it tracks the
  value.** A form nobody has submitted draws nothing from a field nobody has typed into and left
  — a create form opens clean though every required field in it is empty, because the refusal
  belongs to Save or to leaving a typed-into box it refuses, and not to the keystroke
  (intentional-ui.md, *Refusal placement*). Once the form HAS asked, or the field was left and
  refused, the field follows its own answer without being asked again: a value landing in a
  refused field takes the message back on the spot, and emptying a field that was answered puts
  it back, neither waiting for a second Save. The field re-asks its store on the parameter set
  the binding's write triggers, which is the first moment the new value is visible and the only
  one that also catches a value a SCREEN wrote into the model behind the field; a seam hung off
  the pick alone would miss that one. **The declared half
  keeps the same gate**: `NsDataAnnotationsValidator` hears every field change — it must, since
  the dirty flag that lights Guardar rides that event — and revalidates the member only once the
  form has requested validation once or the person has left that field and it was refused. The
  leave of a box typed into reaches the validator through `LeftFields`, never through a
  field-changed notification: leaving a box is no edit, so it must not light the dirty flag nor
  lift an anchored refusal. A box commits on the
  keystroke (*What the box holds is what the form submits*), so without that gate a CUIT was
  refused from its first digit, a mailbox until its `@domain` closed and a figure box while it
  stood empty to be retyped (`NsFieldRequiredLiftTests`, `NsDeclaredRefusalMomentTests`).
- **`For` names the member for NSail and never reaches the vendor.** It is how a field bound by
  `Value` plus `ValueChanged` — a shared editor's, a row cell's — says what it is bound to, and the
  label, the mark and the refusal's field identifier are derived from it. Handed on to the vendor
  control it is a second refusal moment the house does not own: `MudFormComponent` reads the
  member's `ValidationAttributes` off that expression and refuses them on every value change,
  staging the attribute's own **English** into the same `EditContext` — the untranslated text
  `NsDataAnnotationsValidator` exists to replace, under a box still being typed into. The figure
  family never passed it; none of them do now.
- **A refusal leaves the screen with whatever raised it.** Anything holding a
  `ValidationMessageStore` of its own — a field, a product type's tab — empties it before letting
  go, on dispose and on a rebind to another form. The store stays registered in the
  `EditContext`'s field state after its owner drops it, and `Validate()` counts the messages of
  every store there, so a refusal left behind by a field "Soy yo" took away, or by the extension
  tab a type swap discarded, holds every later Save and the gate returns mute: a clean, complete
  form and a dead button, which is the worst failure there is (principles.md). The same clear is
  what lets a field come BACK clean — it owes the form nothing until the next Save or a leave
  after typing, so an orphan message is all it would have had to draw
  (`NsFieldRefusalLifetimeTests`).
- **A page that repeats what the model declares is dropping a line, not keeping a belt.** The
  requirement is declared where the refusal lives — on the message — and a rule the handler alone
  knew is moved there rather than marked by hand (`CreateSale.PartyId`).
- **The mark answers for the SCREEN, and a screen may ask for more than the wire.** What it may
  not do is mark a field it will then accept empty. A screen that hides the required member —
  `RegisterPractitionerForm` composes a `[Required]` `DisplayName` out of `Nombre`/`Apellido` and
  renders none of it — marks the fields that compose it and refuses them there, because the
  hidden member's own refusal has nothing to draw under and would stop the submit in silence
  (measured). A screen that renders the required member marks that one and leaves the fields
  feeding it alone. **Where one of the composing fields already suffices, only that one is
  marked**: `PartyIdentityEditor` composes the display name out of `Nombre`/`Apellido` wherever
  the kind is chosen and marks `Nombre` alone, because a name alone composes a name — a mark on
  `Apellido` would be one editor imposing on all six doors that render it a refusal not one of
  their messages carries, which is the other half of the same rule. **That ceiling is a SHARED
  editor's, not a form's**: `RegisterPractitionerForm` marks both names and is right to, because
  it answers for one message and may ask that message for more. Two doors of the same alta can
  therefore differ on the asterisk — each is answering for its own screen, which is what the
  rule says the mark does.

---

## The label floats on the value, never on the text the field resolved

A label wider than its field, floated or resting, wraps onto as many lines as it needs and never
ends in «…» (`ns-mud.css`, the field-label rules): each line past the first pushes the input down by
one line, a textarea included, so the value never sits under the label; the outline's border still
spans the whole box. Nothing of a field reaches below its outline: the notch's hidden legend
clips the label it lays out (`ns-mud.css`, the notch rule), so a long label at rest costs no
height under the box and never needs `ShrinkLabel` to hide it. A label that fits keeps one line and the field its height. A wider nature
(`NsItem Wide`) stays the first answer wherever one exists. **The field's baseline stays its
value's line, however many lines its label takes**: the outlined label is the box's caption,
which a table never takes its baseline from, so a row aligned on the baseline
(`NsStack Align="Baseline"`) seats a button beside the field on its value, not on its label.
The box fills its field by a fill keyword, never `width: 100%`: in a wrapping flex row (a list
editor's open row) a percentage-width table offers the whole line as its content size, and the
field beside it with no basis of its own breaks onto a line of its own.

**A field that HOLDS an answer floats its label, whether or not it can read that answer as words
yet.** The vendor decides the label's rest position from the box's own TEXT, which is right for a
field whose text IS its value and wrong for the three that RESOLVE one: `NsSelect` and
`NsMultiSelect` name their value out of `Items`, `NsAutocomplete` out of the row `OnLoad`
fetches. A wrapper that fills either from a read — `AgendaLocationSelect` and the two dozen
pickers shaped like it — therefore holds its value for at least one render before it can name
it, and a label left at rest is a label standing where the name is about to be painted: the
words land under it and the label then travels off them.

- **The declaration is `NsFieldBase.HoldsValue`** — read by `NsSelect` and `NsAutocomplete`,
  and answered by `NsMultiSelect` off its own selection, since a multi-valued field's value is
  a set rather than a `TValue`. A binding left at its default (null, `Guid.Empty`, 0) is a
  question nobody answered, so the empty create form still rests its label inside the box.
- **It only ADDS an arm.** A value the list already names floats on the text as before — a null
  an option NAMES ("Sin lugar") is an answer like any other — and so does a field carrying a
  placeholder.
- **Not CSS.** `ns-mud.css` restates the vendor's shrink geometry once, under
  `:-webkit-autofill`, and that is for a state C# genuinely cannot see: the browser writing a
  saved credential straight into the DOM. A state the component knows is declared in C#.
- **An autofilled field keeps its own surface and ink.** The browser paints its tint on the
  `<input>` alone, so an adornment beside it (the password's eye) would read as a second box;
  the tint is the browser's own value and no sibling can match it. One `:-webkit-autofill` rule
  in `ns-mud.css`, beside the geometry, paints nothing: it holds the input's background where it
  was and writes its text in the field's ink, for every Ns `<input>` the browser fills.
- **A search box reads `Common.Search` by default (*Buscar* / *Search*).** `NsSearchField.Placeholder`
  replaces it; `NsPageHeader`, `NsNavMenu` and `NsTree`, which draw one, forward
  `SearchPlaceholder`. The text comes from a key, never a literal.
- **A stepper's figure is `NsNumericField.Stepper`.** Between a caller's own − and + buttons the
  box is sized for a few digits, centered, and draws no spin buttons of its own — two ways to
  step one value side by side is one too many. Typing still writes it.
- **A box that ends on a key can draw it: `NsTextField.KeyHint`.** The key mark sits at the
  trailing edge while the box is empty — the mark `NsSearchField` draws for its chord, same
  classes — aria-hidden and never in the placeholder, which is the input's name fallback. It
  is a reminder, not a claim: Enter is answered by `OnCommit` whether or not it is drawn. Beside
  the camera's button the mark moves inside the input's edge (`ns-search-scans`), never over it.
  While the caller's read is out (`Reading`) the reading spinner takes the mark's place.
- **A permanent suffix is the one shape the derivation cannot reach, and it floats the label
  regardless of value, text or focus.** A `Suffix` or unit prints exactly where a long label
  would otherwise rest at empty, unfocused rest, and no value is coming to lift it. Two shapes
  answer it, and the difference is who owns the suffix: `NsTextField.ShrinkLabel` is an **opt-in
  parameter** where the CALLER composes the suffix (`MailAddressField`, cases), and a caller
  reaches for it only once widening the field, shortening the label or printing the suffix
  outside the box (`SuffixOutside`, which leaves the resting label nothing to print over) is not
  an option, never to fix a label a value's own derivation would already float; where the suffix
  is the COMPONENT's own and therefore permanent on every instance, the component floats always
  and no caller is asked — `NsDurationField` wears its unit on every instance, so it has no empty
  state a label may rest in and nothing is left for a screen to get wrong.

---

## The message: a field reserves nothing, and what arrives is read whole

**A field reserves no line for its refusal.** MudBlazor renders the helper container only when
there is text in it, so a form nobody refused spends no height on the possibility. **The message
that does arrive stands in normal flow at the foot of the field's own control box** — real
height, honest wrap, nothing laid out over anything — and the row it grows pays for it.

- **It wraps to as many lines as its sentence needs, at rest.** No hover, no focus, no tap, at
  every width: a reveal gesture answers the pointer and abandons the phone, which is the surface
  where every field is narrow (the same reason `NsHelp` opens on click). A refusal clamped to its
  field's width reads as its own first half, and the half it loses is the one that says what to
  fix.
- **The growth is downward and only downward.** The vendor lays `.mud-input-control` out as a
  flex column with the helper container as its last item, so the input's own top does not move;
  `.ns-grid` is `align-items: flex-start`, and so is an open `NsListEditor` row's fields box, so
  the fields sharing the line keep their tops flush with it. Nothing above the row shifts — what
  shifts is what stands under it.
- **The grid reserves no foot.** A message in flow grows the grid that holds it, so nothing hangs
  past its bottom edge for a panel's scroller to clip or grow a scrollbar over.
- **The house styles the message nowhere.** Everything a stylesheet could say about it is said by
  not saying it: a class or a rule arriving on that node is a clamp coming back
  (`NsReservedGeometryTests`). A box wider than the field is refused for the same reason it
  looks tempting — it could only be drawn over the field beside it, and a message occluding the
  control the user is being asked to fix answers worse than the clip it replaces.
- **One message per field, however many rules it broke** (`NsFieldBase.GetErrorText` takes the
  first the `EditContext` holds): the strip answers one question at a time, and the length a
  refusal may spend is its own sentence's, never a list's.
- **A hint yields the strip whole, box and words.** A field carrying both `Helper` and a refusal
  shows the refusal and nothing else: both stand in flow, so a hint kept invisible would hold an
  empty line open beside the very message it stepped aside for. It costs no movement either —
  `.mud-input-helper-text` and `Typo.caption` are the same `.75rem/1.66` box at the same 3px
  offset, so a one-line refusal lands exactly where the hint stood.
- **A hint's word longer than its field breaks inside the field's column.** `.ns-field-helper`
  is `overflow-wrap: anywhere`, so an address or a path — often the one example the hint exists
  to show — reads whole inside the field rather than run past its edge into its neighbour or the
  panel's clip; a sentence of ordinary words still breaks only between them. The box never
  widens to hold the word: wider than the field is the reading the zone refuses.
- **Whoever posts into the store words it from the same ladder.** `NsDataAnnotationsValidator`
  is not the only one: a component holding a model the form's own validator does not reach
  (`ProductTypeEditor`, a product type's tab) validates it itself and adds to a
  `ValidationMessageStore` of its own. The words come from `RefusalWords` (`NSail.Components`),
  which is that validator's own ladder: the failing attribute is handed to
  `MessageValidator.IssueFor` — the one switch that words the wire's Issue — and the catalog
  answers that code, scoped row first. An absent row shows the KEY, never the attribute's own
  English, which a screen has no sender to quote. The validator, `RowAnnotations` and
  `RefusalWords` all build their context with the component's own service provider, so an
  attribute that reads a service (messaging.md) refuses on the screen and is found failing by
  the ladder the same way; a store that validates with a provider hands `RefusalWords.For` the
  same one, or a service-reading attribute that refused is not found and its `ErrorMessage` is
  drawn. A store that posts `result.ErrorMessage`
  straight draws the attribute's English on an es-AR screen (measured).

### What a screen reader hears

- **A screen reader is handed the words by a second, invisible node.** The container the eye
  reads is named by nothing, and naming is all an assistive technology goes by. `NsFieldHelper`
  renders the refusal again inside `.ns-field-described` — clipped out of sight but left in the
  accessibility tree — and the field hands its own input the id of that node to be described by,
  so the input announces WHY it is invalid instead of only that it is. **The words being in the
  DOM twice is not a second placement**: one node is the report, the other is never read by an
  eye and exists only to be pointed at. Visually hidden means *hidden from the eye, present to
  the tree* — `display:none`, `visibility:hidden` and `aria-hidden` each remove it from the tree
  too, and a reference into any of them announces strictly less than silence.
- **The reference rides in `NsFieldBase.InputAttributes`, splatted onto the input with
  everything else the field splats** — the autofill hint, the accessible name, the mostrador
  focus. Every shape reaches its own input the same way, the four `MudPicker` shapes
  (`NsDateField`, `NsDateTimeField`, `NsTimeField`, `NsColorField`) included: a picker composes
  a MudInput it does not hand parameters to, and the splat travels through both layers
  untouched. The vendor's own `HelperId` is not used — on the error path it stamps the id onto
  **no element at all**, so the words it draws stay unnamed either way and the house has to
  render the node it points at regardless. Both measured, not read: `NsReservedGeometryTests`.
- **A shape that splats it renders the node it names.** `NsCheckBox` gets the described node and
  no hint — a box and its label are one line and a hint under them would be a second — because a
  reference into a node that is not there announces strictly less than the silence it replaces.
  `NsField`, which drives no input of its own, carries the reference on its control box instead.
- **The collection is read at render, never refreshed when a parameter is set.** A refusal
  arrives from the `EditContext`, which re-renders the field without setting anything on it, so
  attributes built at parameter time would still be describing the clean field.

---

## Lookups

Which combo a screen uses — full or `Lazy` — is the core doc's rule, not this page's. "Full" is
a `*Select`, or a non-`Lazy` `NsAutocomplete` where typing to filter still helps.

- **The open list and the closed field are allowed to say different things, and `ItemTemplate` is
  where that is declared** — on `NsSelect` as on `NsAutocomplete`. `ItemText` names the value and
  so names the CLOSED box; `ItemTemplate` draws the option. A figure the operator chooses ON — a
  balance, a count — belongs on the option alone: a field that kept it would go on saying a
  number from whenever it was picked (`ProductVariantLookup`).
- **The end adornment is a button and carries a name** (`AdornmentAriaLabel`): the chevron that
  opens a browsed lookup's list, and the text field's copy and camera (a `Lazy` lookup's camera
  is the same button). The chevron and the camera
  are icon-only at every width and the vendor draws them, so they are two of the four faces the
  whisper reaches by selector and names off `aria-label` ([actions.md](actions.md)). The copy
  button is icon-only and the vendor's too, and the whisper does not reach it yet: a known gap,
  not a rule.
- **A `Lazy` lookup's end holds one passive mark: the (x) while it stands, the lookup glyph
  otherwise.** Material 3's text field has one trailing icon slot and a clear icon is one of its
  uses, so a held name keeps the width a second mark would cut from it. The glyph is drawn
  whenever the (x) is not: on an empty field, on one holding a value read-only or disabled, and
  on one whose box was emptied while its value waits for the box to be left — the vendor draws
  the (x) off the box's text. The glyph is not a button: the list is what a term answers, so a
  press has nothing to open, and a button there focused the box and opened nothing. What it says
  is what the field IS, once the placeholder is gone, or the field reads as a plain text box. It
  is `NsIcons.LookupSearch` — a magnifier over list lines, never the plain `Search` of a text
  filter — drawn by the field as a passive end adornment with no name (the label and the
  placeholder name the field). The vendor's adornment is always a button, so the glyph is not
  one of those: `ns-mud.css` draws it on the box (`.ns-lookup-lazy`) from the custom property
  `NsAutocomplete` puts on its span. No screen omits it or swaps it — the field has no parameter
  for it; a search-first lookup whose end is bare is a defect. A disabled field greys it with the
  rest of the box, in the vendor's own disabled ink (`.mud-disabled`).
- **A `Lazy` lookup that asks for the camera (`Camera`) carries the text field's**: the same
  named button, the same `NsCamera` surface, the same strings and the same `BarcodeDetector`
  gate (`NsTextField`'s `Camera`, above). The button is the vendor's adornment, which a `Lazy`
  field leaves free, so the end's passive mark stays beside it; a browsed lookup's adornment is
  its chevron and draws no camera. A code the camera reads is answered as a reader's code and
  Enter (below): one answer is taken, several are left in the open list, none says so and is
  replaced by the next scan. A lookup that does not ask draws no camera and asks the browser nothing.
- **A scan box is a lookup in its no-value mode (`OnPick`)**, never a second control. Set, the
  field holds nothing: every pick — Enter on one answer, a click, an arrow and Enter, a quick
  add, a code the camera read — is handed to `OnPick`, and the box comes back empty with the
  cursor in it for the next code, so no (x) is ever drawn and the glyph stays. The box is
  emptied by the render after the pick, and a reader's next burst can land before that render
  reaches the browser, typed onto the spent text: the field cuts the spent text off the front of
  what the box reports, the vendor's own search included, so the burst is answered whole. A
  code the camera reads never came from the box, so no spent text is cut off it; once its wait
  starts it is an entry like a reader's (next). **A reader's Enter ends its entry even while that
  entry's search is still out**, because a reader scans faster than the search answers: the keys
  after it are the next entry, the ended one is cut off the front of the box the same way, and
  each entry is handed only after the one before it, so a burst is handed in the order it was
  scanned. The cut goes by place, never by text: the same code scanned twice is two entries
  handed twice, and a code that opens with an ended one is cut once, never down to its tail. A
  pick's place holds both texts the box can show for it, the term typed and the item's reading,
  and the longer is cut first, since a reading often opens with its term. A line break inside
  inserted or pasted text ends an entry the same way (no key types one into the box), and every
  line of such a text is an entry, the last included. A one-line box turns the break into a
  space before it reports its text, so the page reads the insertion before it lands and hands
  the box's text, breaks included, to the field (`nsapp.lineEntries`, ns.js). An entry
  the box still shows when its answer lands is answered as a single code is (below), and with
  several answers and none picked the next scan replaces it, as it does a code with none; one the
  box has moved past is handed with one answer and dropped with none or several, so it never merges
  into the next. A held lookup keeps the rule below: the key typed after its Enter abandons the
  wait.
- **A lookup that is reading says so at its end, with the house's one spinner.** While a search,
  the resolve of a held value or a quick add is out, the end's mark turns into `NsIcons.Progress`
  — the glyph a page's title and a running action show, in primary — and nothing else: no bar
  under the box, no second spinner. A browsed lookup's chevron takes the glyph in its own button
  (named `Common.Loading` meanwhile); a `Lazy` one's drawn glyph does, and the (x) steps aside, so
  the end still holds one mark. It waits a beat before showing (`SpinnerWait.Delay`, on the app's
  `TimeProvider`), so an answer that lands at once does not flash it: a large catalog is where a
  person needs to tell slow from nothing found. A scan box built on `NsTextField` searches on its
  caller's side, so the caller says the read is out (`Reading`), and the field draws the same glyph
  after the same wait, on the box and passive (`ns-search-busy`): the vendor's end slot is a
  button and the spinner answers no press. It stands where the `KeyHint` mark does, which steps
  aside, as a `Suffix` does; beside a camera or copy button, which keeps its gesture, never over
  it. Typed text ends before it. A box whose caller passes `Reading` is wrapped from its first
  render, so a read going out never rebuilds the input under a reader's burst.
- **Every lookup can be emptied, and says how.** The Clear (x) shows while a value is held and the
  box has text, on every lookup and `Required` ones included (emptying one is how the form says it
  is required), and no screen switches it off. The keys are the same everywhere: Esc closes an
  open list and, pressed again with the list closed, clears the value; a focused lookup holding a
  value selects its text, so Delete or Backspace empties the box; **emptying the box and leaving
  it clears the value**, while text typed and not picked goes back to the value held when the box
  is left. The value is only decided when the box is left or a row is picked, so retyping a new
  term never un-answers the field halfway. `NsAutocomplete` owns all of it and no caller decides
  any of it (there is no `Clearable`): the (x) puts the cursor back in the box; the box is left
  when it blurs with the list closed, or when the list closes after the focus left, since a blur
  toward the open list is a row being reached; the vendor selects the reading on focus, and
  `ns.js` selects it again before a Delete, a Backspace or a typed character lands on exactly that
  reading (`data-ns-held`), so a reader's burst replaces it too. The Escape that clears is the
  field's while it holds a value: its span stops the key, a hosted dialog's listener is withdrawn
  (`EscapeHolds`, while the box has focus) and a page's Escape control yields to it (`ns.js`,
  `ESCAPE_AROUND`), so a filled lookup costs one more Escape to leave a surface and never loses
  the form under it. `ReadOnly` and `Disabled` draw no (x) and clear on no key.
- **That placeholder is the posture's own, composed by the field** (`NsAutocomplete`,
  `GetPlaceholder`), so no lookup and no screen writes one to get it: `Lazy` with nothing given
  carries the same prompt the fallback label composes (below), a caller's own `Placeholder` wins,
  and a browsed field carries none — it has the chevron instead. It reads at rest because the
  vendor floats the label off a placeholder, so the word is there before the box has focus; once
  a value is held the placeholder is gone, and the glyph says lookup wherever the (x) does not
  stand.
- **A list that holds more answers than it shows says so under its rows.** The list draws the
  first ten rows of what a search answers (the vendor's `MaxItems`, left at its default), and when
  the answer held more, a line under them — `Common.MoreResults`, «Hay más resultados: seguí
  escribiendo para acotarlos.» — so a cut answer never reads as a complete one. It is the Stack's
  wording for every lookup: a box that draws its own list reads the same key. The line is status,
  not a row: the arrows never reach it and Enter never acts on it, and it sits above the create
  entry, the quick add and the offer, which stay the list's last rows. How many rows a server
  answers is each lookup message's own cap.
- **A search that answered no rows says so in the open list**, quoting the term:
  `Common.NoMatch`, «Ningún resultado para «7799000004787».», on every lookup, whether the term
  was typed and paused on or ended by a reader's Enter. It is status like the line above, never a
  row the arrows or Enter reach, and the create entry, the quick add and the offer still follow
  it as the list's last rows. It is drawn only once the search for the text the box holds has
  answered — never on an empty box, never while that search is out — and an answer with rows
  takes it away.

- **A picker answers to the form's writability the way a field does, and reads it off
  `NsPickerBase`.** A `*Lookup` or a hand-rolled `*Select` is not an `NsFieldBase` — it
  *composes* one — so the box draws read-only under an `NsForm ReadOnly` on its own while the
  picker's own `ReadOnly`/`Disabled` parameters stay whatever the screen wrote, and everything
  gated on them goes ungated. So the pair lives on `NsPickerBase` together with the same
  cascade read and the same `IsReadOnly`/`IsDisabled` derivation `NsFieldBase` gives a field:
  a picker gates on those two and never on the bare parameters, and a picker on `NsPartial`
  inherits that base rather than declaring the pair itself.
- **A lookup's questions never share a Runner.** The SEARCH answers "what can
  I pick" and the RESOLVE (`OnLoad`) answers "what does the value I am already holding read as"
  — two independent reads that overlap the moment either costs a round trip. Sharing one Runner
  loses both ways: a resolve starting under a live search throws out of `OnParametersSetAsync`,
  and a search starting under a live resolve cancels it after the field recorded the value as
  asked, leaving a box that can never fill again. The same split, and the same reason, as
  `NsPage`'s own load Runner ([surfaces.md](surfaces.md)). **A cancelled resolve files no
  answer** — it learned nothing, so the mark that says "asked" comes off with it.
  The QUICK ADD runs on a third Runner for the same reason: every search opens by cancelling
  the search Runner, and the Enter that takes the quick add is a key the vendor answers too, so a
  search raised while the caller's alta is open would cancel the token the alta was handed.
- **The SEARCH half of the same rule: an out-of-order answer never wins the vendor's own last
  write.** Two searches can be in flight over real latency, landing in whichever order the
  network hands them back rather than the order they were asked in, and the vendor redraws its
  list from whatever a superseded call returns with no regard for that order. A term compare
  alone catches a call for a term the box has moved past, but not one for a term the box has
  typed FORWARD AND BACK ONTO AGAIN while that same-termed call was still out cancelled — so a
  search answers with the field's last good read, never its own, once EITHER the term no longer
  matches the box or its own cancellation fired.
- **A pick leaves no list behind it, however slow the search under it was.** The vendor closes
  its popover inside the selection, but an OPEN already under way — the keystroke before the
  pick, whose search is still out — runs to completion after that selection is over and raises
  the list again on the very row just chosen, with nothing left to close it: the answer read
  through the list it came from, and no way out but a click elsewhere. So every pick is marked and
  the open the vendor raises for it is closed. **What keeps that mark off a list somebody wants is
  where it is READ, not when it is taken:** it answers an open as the open LANDS, and every other
  way of opening a list asks the vendor for a search first — a press on the box, the chevron, a
  typed term — which drops it. The only open left that can read it is one whose search began
  BEFORE the pick, and that is the one nobody asked for.
- **A pick the FIELD makes closes the list itself**, the vendor being told nothing but that the
  value changed: the single answer a search-first Enter takes (*A SEARCH-FIRST box answers its own
  Enter*, below), and the quick add's row, which is pressed INSIDE the open list. The same close
  settles the search such a keystroke BEAT — the vendor's pending interval dies with it, so the
  debounced search for the text the key just resolved never asks and never opens a list over the
  row it took.
- **And no list either, however the close and the box's own refocus are ordered.** A pick made
  with the mouse ends with the vendor focusing the box it was made from, and `OpenOnFocus`
  answers that focus exactly like a click — the same list over the same answer, raised by the
  pick's own hand-back of the cursor. The vendor marks that focus to swallow it itself and loses
  the mark to the box's own blur, raised by THE SAME GESTURE at the option's mousedown: the two
  handlers are queued together and the one that resumes last decides, which is why an idle box
  got away with it and a loaded one did not. So the open is refused at the source instead — the
  field withholds `OpenOnFocus` for that one focus, never a blur or a moved cursor to get the
  list down ([forms.md](forms.md), *Focus on open*: a focus that is not a gesture is answered by
  swallowing the open). **The mark stands until the field is used again, and that is what spends
  it** — not the focus it was taken for, so a walk that leaves with the mouse and returns with
  Shift+Tab is refused every time it repeats: the next SEARCH, which every other way of opening a
  list asks for first — a press on the box, the chevron, a typed term — or the next KEY the box
  takes, which is the Tab that carries the cursor out of a field somebody is done with and the
  whole answer after an ENTER pick, where the cursor never left and no refocus was ever coming.
  A key spends it BEFORE the field resolves an Enter of its own (*A SEARCH-FIRST box answers its
  own Enter*, below), or the pick that keystroke makes would spend the mark it just took. Only
  a pick takes the mark: the (x) and the clearing keys are no pick, and a mark taken there would cost the
  empty box it leaves the create entry, which is the only list a `Lazy` field has to show.
- **The open list is sized by its RESULTS** — floored at the field it drops from, bounded by a
  measure, never capped at the box the field stands in. The vendor caps its popover at the
  anchor's own width by default, and in a line editor the anchor is a table cell, so one word at
  the tree's one `MudAutocomplete` answers for every lookup and no caller says anything
  (`RelativeWidth`). A reading past the measure **wraps** — the whole option stays on screen —
  against the 28rem the row's text box carries in `ns-mud.css`: the aside's own content width,
  the narrowest surface a lookup opens on.
- **A grid cell holding a lookup that declares `Grow` asks for that basis at every width, and
  the ROW is what answers whether it can be paid**, since an auto-layout table otherwise leaves
  that column whatever the others did not take and the chosen row's SKU stops reading. Both
  halves of that sentence are load-bearing: a lookup declares `Grow` when its reading is long,
  and a minimum a row cannot pay for is *added* to the table rather than redistributed inside
  it — which takes the row's own confirm past the edge. So the cell **demands** the basis from
  `md` up (a `min-width`, which the container can always pay for there and which keeps the
  column growing past the basis with the surplus) and **asks for nothing below it**: between
  740px and `md` the open row seats its fields in its own width, since one minimum cannot tell a
  row with slack from one already past its table, and under 740px it stacks, where a card line
  is already the widest a field can be ([hosts.md](hosts.md)). The container picks whether the
  cell asks; it never decides what the row is made of (cases).
- **Enter over an open list belongs to the list, and the form never sees it.** A text box inside
  a form implicitly submits it on Enter — the browser's own default action, on the KEYDOWN — and
  the vendor picks the highlighted option from the keyup after it, so without a guard every
  lookup standing in an `NsForm` would save the whole document on the keystroke that was only
  choosing an article. The prevention is a document keydown listener in capture (`ns.js`,
  `onDocumentKeyDown`) and not markup, for `NsLink`'s reason: `@onkeydown:preventDefault` is
  decided when the element renders, and whether an Enter deserves preventing is a property of the
  keystroke — whether a list was open at THAT instant. What it reads is the box's own combobox
  state, which the vendor marks expanded while the list is open and, on a lookup, **only while it
  has options**: a closed, empty or already-settled box hands Enter back to the policy around it
  ([forms.md](forms.md), *Enter* — where the till's Fondo inicial still saves and a document's
  field does not), and a button that
  carries the same attribute — an expander's chevron, a menu's face — keeps its own activation,
  since the guard reads the element the keystroke landed on. The same rule covers `NsSelect` and
  `NsMultiSelect`: the vendor stamps both words on their own input too, so nothing in the guard
  names a component (`NsComboboxExpandedMarkTests` holds all three).
  A plain field under an open `NsDropdown` has no such attribute: the dropdown's wrapper carries
  `data-ns-dropdown-open`, which the guard reads the same way ([menus.md](menus.md)). A lookup
  whose arrows stand on one of its entries stamps `data-ns-entries="reached"`, which the guard
  reads too: that Enter is the entry's (*keyboard-complete*, below).
- **A SEARCH-FIRST box answers its own Enter, because the reader's code arrives before any list
  does.** A reader is a keyboard: it types the whole code and ends it with Enter inside a fraction
  of the vendor's own debounce, so at that instant no search has been asked, the list is closed
  and the vendor — which picks the option it is HIGHLIGHTING — has nothing to pick. The code
  resolved to nothing and the hand was holding a reader that did not work. So a lookup that searches by the term (`Lazy`, or a browsed one with `OnSearch`)
  reads that keystroke itself and answers it the way the scan box over a grid answers one
  (`ProductScanField`): **one** answer is taken, with no arrow-down; **several** are left in the
  list to choose from — **open, with the first row highlighted and the focus still in the box**,
  so arrow-down walks it and Enter picks (the vendor takes its highlighted row on the Enter's key
  UP, so the field withholds that key-up from it, raising the withholding before it awaits the
  answer because the key-up does not wait), because an exact code that also spells other articles
  is a choice and not a match; **none** leaves the text in the box, which is what the
  caller's own offer and the create entry quote, and the open list says so (`Common.NoMatch`,
  above). **That unanswered text stays until the next entry replaces it**: what is typed, scanned
  or inserted at its end is a new text, searched alone, because a reader sends its next code with
  no gesture of its own and two codes read as one find nothing. It holds whether the answer landed
  before the Enter or after it, and for a code the camera read; an Esc that closes the list has
  already given the box back, empty or reading the value it holds, so the next scan is alone in it.
  **A gesture in the text edits it instead**: Backspace, Delete, an arrow, Home, End,
  select-all or a press in the box, and what is typed next goes where the caret is. Typing speed
  never decides, since a slow reader and a fast hand look the same. A text that was not ended with
  Enter is continued, whatever its search answered, and in a lookup that holds a value so is one
  with several answers, which the next keys refine. The page empties the box under the first
  character (`data-ns-unanswered`, ns.js), so no render writes over a burst; text that lands with
  no key down is cut by the field. **The one answer it takes closes the list,
  whichever side of the pick that list is on** — the pick promise above read on the one path the
  vendor cannot keep it on, since it was never told a selection happened. Where the key WAITED for its answer the list opened on the
  way in and is already up at the pick; where the key BEAT the vendor's interval nothing is open
  yet and what is pending is the vendor's own debounced search for the same text, whose answer
  would open over the row just taken. One close answers both: it takes the vendor's pending
  interval with it. Several answers keep their list open; that list IS the choice. The text it
  resolves is held off the vendor's own text event and never read
  back off the term a search is about — the whole point of the keystroke is that no search has
  started for it (`NsTextFieldBase.HoldTyped`'s reason). **One Enter, one wait:** the same
  gesture asking again while the wait runs takes nothing, and its key-up is withheld too; an Enter
  on another text waits on its own; a key typed after the Enter abandons the wait at once — it
  takes nothing and asks nothing for the old text — except in the no-value mode, where that key
  starts the next entry and the wait goes on (above). A lookup with a local list has no search and
  leaves Enter to the vendor, which answers off the list already open.
- **A lookup is complete only when it is keyboard-complete.** On a searching lookup whose term
  has several answers: type, Enter, Arrow Down/Up, Enter picks, Esc closes the list and never the
  surface it stands in — a routed aside or a hosted dialog stays, and only the next Esc closes it
  (the box stops the key while its list is open, rows or entries alone, and holds the dialog's
  Escape: [menus.md](menus.md)). One answer is taken by
  the first Enter, and inside a `.ns-cells` row that same Enter then confirms the row and opens the
  next, or none where the table's written rows end at their own confirm ([hosts.md](hosts.md))
  (`nsapp.confirmRow`, ns.js), so the row is confirmed once, after the take and never before
  the product is resolved. The grid's policy leaves EVERY Enter in a searching box to the box,
  on a posture the box stamps from its first render (`data-ns-row-enter`) and never on its state:
  a reader's burst can land its Enter before the render that writes `data-ns-commits`, and the
  row would be confirmed, and refused, on a box still empty to the policy. So the box gives the
  row's Enter itself: after the take, or at once where there is nothing to resolve (an empty box,
  one settled on its article); several answers and none confirm nothing. A settled list — one on
  screen answering the text — leaves Enter to the vendor, which picks the highlighted row and
  leaves the row open for the next Enter; an answer already in hand that no list shows yet is
  not settled, and its one row is the key's to take. A local list resolves nothing and its
  Enter stays the grid's. The create entry, the quick add and the caller's offer are the list's
  synthetic last rows, walked in the order they are drawn, and each enabled control inside the
  offer is a row of its own, in document order: Arrow Down from the last option the
  vendor can reach (the only row of an empty answer) lands on the first of them and moves on
  through the rest, Arrow Up walks back and, from the first, returns to the last option — on an
  empty answer it stays where it is — and Esc closes the list without choosing. Enter does what
  the reached entry's click does: the create entry opens the create route, the quick add adds the
  typed text, and the offer presses its lit control (`nsapp.lightOffer` and `nsapp.pressOffer`,
  ns.js — the offer is the caller's fragment, so only the page can count and press its controls).
  The walk holds the same in a `.ns-cells` row as on a form: the vendor marks the box expanded
  only while the list has options, so the box stamps its own `data-ns-entries` — `open` while
  the list draws an entry, `reached` while the arrows stand on one — and the grid leaves its
  arrows to an open list and its Enter to a reached row, which neither confirms the row nor
  moves down the column. With the list closed the arrows and Enter are the grid's again. An
  offer's menu opens with the keyboard in it: Enter presses the menu's face as its click does,
  and the page puts the cursor on the popover's first control — the search where there is one —
  and the next keys are the menu's. The cursor stays in that search while rows the search
  answers with arrive, and only an arrow moves it onto them, Arrow Down to the first: a click
  arms none of the vendor's focus on the first row, which a keystroke on its trigger would, and
  the search spends what a keystroke armed ([menus.md](menus.md)). Its first Esc,
  or a Tab out of it, closes the menu alone (from its own search too, [menus.md](menus.md)) and
  returns the cursor to the box, text unchanged, since the box is what reached the offer. An Esc a list open inside the menu
  answers leaves the menu and the cursor where they are, and the next one is the menu's; a Tab
  closes that list and the menu with the one key, since the cursor leaves both. The Esc after
  closes the lookup's list. Reaching an entry is not a pick — the bound value never moves — its
  Enter is the field's and never the form's, and a lookup that offers none of the three grows no
  such row. The vendor clamps at its last option,
  so the field reads its highlight after each key (`NsAutocomplete.Walk`); the vendor's highlight
  leaves the last option while an entry is reached, so one place is lit, and a one-row list needs
  a second Arrow Down to reach it. A row the caller disables (`ItemDisabledFunc`) is skipped on the
  way, the vendor having left it out of what its arrows reach. The entries stay a link and
  buttons, not `option`s of the box: a combobox names its active row by `aria-activedescendant`,
  which the vendor owns.
  A browser `CreateTarget` opens its tab as the click does and leaves the form standing.
- **That held text is also what the field hands the vendor BACK as its `Text`, and it is what
  carries a half-typed term across a redraw.** The vendor refreshes its own box from the value it
  holds on every parameter set it is not FOCUSED for, and the text event above is dispatched into
  the field, so every keystroke redraws it: a term given to a box nobody is in left with that
  first redraw, and the debounced search went out empty — which is the one search a `Lazy` lookup
  answers with nothing (nsail#2695, paid for twice by focusing the box first). A `Text` in the
  parameter view is what the vendor withholds that refresh for, so the box becomes the field's to
  write: every item the field RESOLVES writes the reading itself, which is the same string the
  refresh wrote, and only where the item changes — a term being typed changes none, and a write
  mid-typing is the one `NsDateField` refuses to make for exactly that reason.
- **No answer of a search that key does not own is read as its own.** A search already out for
  the text is **waited** for and never asked again: a field has one Runner for its searches, so a
  second ask cancels the first, and the first is the call the vendor redraws its list from — it
  would come back empty, taking the choice away from the operator on the keystroke that was asking
  for it. And where none was out, the ask the key makes itself is the one the vendor's own debounce
  **cancels**, firing for the same text a tenth of a second later: a cancelled ask files no answer
  and hands back the field's last good read, so taken as this key's answer it resolves nothing on
  the very code it was asking about — or, in a box that answered once already, the article of the
  term before it. That answer is waited for too, and it is the one the search that cancelled ours
  brings.
- **The mark that takes Enter from the form is the STATE, never the posture** (above,
  `data-ns-commits`): it is on while there is a term in the box that no list on screen answers and
  that is not the reading of the article the box already holds — a code ended with Enter in a
  filter bar or in a one-field dialog must not send the question on the keystroke that was only
  finding the article. Empty, settled or locked, the key goes back to the policy around it: the
  same three states the combobox read hands it back in, by the same criterion every other field's
  mark is derived with — a box with nothing hanging on this key has no second meaning for it to
  collide with. Eaten there it would die where it used to work, and the question a filter bar IS
  would be sent by the Enter in every box of it but this one. The grid's mark is the posture
  (`data-ns-row-enter`, above) because there the box answers every state itself, including the
  ones that hand the key back.
- **A row the rules cannot settle alone opens its own second level, inside the list.**
  `ItemTemplate` seats an `NsMenu` with a `Content` face on that option, and the same row is
  also handed to `ItemDisabledFunc`: the face IS the row — `.ns-lookup-list` makes the trigger
  span it, and the menu's own activator stops the click — so a click anywhere on the reading
  opens the answers instead of picking past them, and the whole choice stays one gesture. But the
  vendor's own keyboard selection never looks at `ItemTemplate` at all — arrow navigation and the
  index Enter confirms pick straight from the item list, past the menu — so a row that wires only
  the template still falls, unasked, to the keyboard. `ItemDisabledFunc` on that same condition
  is what the vendor already excludes from both, and `ns-mud.css` gives the row back its mouse
  affordance and reading, which the vendor's disabled styling would otherwise mute. The value
  then arrives from OUTSIDE the field's own pick, which is exactly what the belt in
  `OnParametersSet` closes the open list for. The core doc's rule is that such a question lives
  here and never under the field. **A field nobody may write to asks nothing**: `ReadOnly` and
  `Disabled` govern the row's second level too, not only the box — the contract is the picker's,
  and moving the question into the list does not hand it to the list.
- **The prompt is composed, never written per entity.** The item type's concept
  (`Metadata.KeyFor(typeof(TItem))` — "Directory.PartyRef" → "Personas") formatted into the Stack
  template `Common.SearchPrompt` ("Buscar {0}" → "Buscar Personas"). It is the LABEL where no
  translated member key names the field, and the PLACEHOLDER of a `Lazy` box that was given none
  (above) — one prompt, two places it can be the only word. A specific member key still wins, and
  so does a `Placeholder` a caller wrote. There is no `*.Search` key family and no suffix
  anywhere; a concept with no translation composes nothing (an untranslated key is not a prompt).

### The create entry

The rule — **creation lives inside the dropdown, never beside the field** — is the core doc's.
Its contract: one entry, the dropdown's **permanent last item**, in every state (before typing,
with partial matches, on empty results).

- The entry is gated by the destination page's own authorize attributes, through the same
  single gate as the nav menu.
- **It is not offered on a picker nobody may write to.** `NsLookupBase.CreateRoute` is null
  wherever the lookup reads itself read-only or disabled, so the dropdown's entry, the
  `QuickAdd` escape hatch and the empty set's door below go together — one sentence, one gate,
  and no facade repeats it.
- Its label is composed (`Common.CreateNew` + the concept), never written per entity.
- **It can carry the text typed in the box**, so the create page opens with it. A facade asks by
  overriding `NsLookupBase.GetCreateParameters(text)`, which answers its `CreateParameters` plus
  the parameter that text is, and by passing `CreateRouteFor="GetCreateRoute"` beside
  `CreateRoute`. What the text means (a name, a mail, a code) is the facade's answer, never the
  Stack's; a facade that does not ask opens the plain route.
  - It is **what the box shows** when the entry is taken, by click or by Enter, its ends trimmed:
    not the term of the last search, which is an older text while the next one is still out. That
    is why the field asks for the route, instead of the facade keeping `OnSearch`'s text.
  - It carries **none** when the box is blank, or when it shows the reading of the value it holds,
    which nobody typed.
- Header fields and line-editor rows alike, zero per-row chrome.
- **It is never smaller than the rows it follows** (cases).
- **The `QuickAdd` entry reads in the list's type.** It stays a button, but the button's case,
  size and weight are handed back to the row, and the term it quotes keeps the case it was typed
  in (`.ns-lookup-quick-add`).
- **A lookup adopts the save it asked for, and no other.** The entry's href carries a token the
  lookup minted (`source=`); the create page holds it from its query and every event it
  publishes wears it (messaging.md, Headers), so two fields of one concept on one screen never
  both take the row either of them created. **A save that names nobody — a grid's own create
  page, a handler's event — is adopted by no lookup at all**, deliberately.
- **The adoption counts as editing the field.** The round trip lands on the same page the
  screen routed away from, and that page's own `EditContext` must learn the field changed —
  the same notification a click on a real option gets from `NsFieldBase.SetValue` — or the
  form's own submit never enables.

### The list's third entry, the caller's own

`NsAutocomplete.Offer` is a fragment a facade may seat where the `QuickAdd` button sits, and it
answers the case `QuickAdd` cannot: **an offer about the text in the box whose answer needs a
question one send does not ask.** The counter's scanned code is the case it was built for — a code
matching nothing is taught by naming an article AND one of its units, which is two questions
(`AvailableProductLookup`/`BarcodeLinkMenu`).

- **The Stack decides WHERE, the caller decides WHEN.** The entry renders with the list's rows and
  without them — what it is about is the text, not the emptiness — and wears the same geometry the
  create entry restates: a caller brings content, never padding. Whether there is anything to offer
  is the facade's own answer, because only the facade knows what its search came back with: a
  fragment that renders nothing leaves the list as it was — no row is drawn, and the arrows walk
  past where it would stand (`NsAutocomplete.Draws` reads what the fragment writes). A list
  holding more answers than it shows draws its line above the offer (*Lookups*), never under it.
- **It is a row to the keyboard too** (*A lookup is complete only when it is keyboard-complete*,
  above): each enabled control inside it — a button, a link, a menu's own face — is its own row,
  walked in document order, and Enter presses the lit one as a click on it does. A disabled
  control is no row. A menu with a face of its own is that face (`.ns-menu-activator`), not the
  vendor's wrapper around it, which wires no click for a custom face ([menus.md](menus.md)), and
  Enter opens it with the keyboard in it. An offer whose fragment draws something but holds no
  control is one row, reached and doing nothing on Enter.
- **The text it quotes has to still be in the box.** The Stack withholds the entry while the box is
  empty and while the search for what is in it has not answered — `QuickAdd`'s own two conditions,
  and this is the entry that WRITES: a `Lazy` field emptied never reaches the facade's `OnSearch`
  at all, so what the facade computed for the last term it searched would otherwise stand as an
  offer to write a code nobody can read on screen any more.
- **It is the FACADE's render, so the facade renders it.** The field redraws its own list off what
  the search returned, and that is not a render of the component that owns the fragment — a facade
  setting state inside its own `OnSearch` calls `StateHasChanged` or the entry stays as it was
  drawn before the search answered.
- **The offer answers with a WHOLE value, or it has no business being an offer.** What the caller's
  second level hands back is one of the rows this field's own search would have returned — the
  offer's own list is that search, narrowed the same way — so the pick sets the value in place and
  the field asks nothing more. The alternative, re-running the search after the act and letting
  the operator choose again, needs the vendor to redraw a list it has already answered, which is
  a seam the Stack does not own (`MudAutocomplete.OpenMenuAsync` refreshes only a list still open,
  and nothing here can promise it is). Where the row the offer got back is still missing an answer
  the field's own option would have asked for — a price only a supplier settles — the facade draws
  THAT option in the entry the offer just vacated rather than handing the value over half-made: the
  entry is a seat in the open list, so the question left standing is asked where the operator is
  already looking.
- **The writability sentence is the same one**: an offer is a way in, so a picker nobody may write
  to renders none, exactly as it renders no create entry and no `QuickAdd`.
- **The refusal is the offer's own to catch, not the ambient toast's.** The click that runs the
  write closes the entry's own nested vendor menus on its way out (`BarcodeLinkMenu`'s article,
  then its unit), so a refusal left to `Surface.OnProblem` rides a teardown the operator has
  already stopped looking at. The offer catches its own `BusinessException` and answers with an
  `Alert`, the same way `ConfirmSend` answers a refusal with no field to anchor under.

### The door, for a set that is empty

`NsNoOptions<TItem>` — the one place creation leaves the dropdown, because a dropdown with no rows
is a place nobody opens (core doc's rule and its exception; cases). Contract:

- **Rendered by the picker, not by the screen.** A picker that preloads a short list knows both
  halves — that the reading came back, and that it came back empty — and draws the door under
  its own field. `StoreSelect` and `TenderMethodSelect` carry it today; any picker with a create
  route adopts it in three lines. A screen writes nothing.
- **`CreateRoute` is the raw app route** and nothing else: the same shape
  `NsAutocomplete.CreateRoute` takes (there is no box here, so no typed text to carry),
  gated by the destination page's own attributes through the
  same single gate, resolved at the anchor against the surface the field stands on.
- **Both sentences are derived.** The concept is `Metadata.KeyFor(typeof(TItem))` — the same key
  the search prompt and the create entry read — and the act is `Common.CreateNew`; the fact is
  the Stack template `Common.NoOptions`. A type whose concept nobody translated renders
  **nothing at all**, rather than a sentence with a hole where the name goes.
- **Only while it is true.** Not before the reading returns (empty is then "not yet"), not on a
  read-only or disabled field, and not for a session the gate would refuse the door to.

---

## Files

**One file is one field; a set of them is a different field.** `NsFileUpload` holds ONE value
(`@bind-Value`, `Guid?`); `NsMultiFileUpload` holds an ordered set (`IReadOnlyList<Guid>`).
They take **the same parameters** (the list field adds `MaxTotalSize`, `Content` and
`UploadLabel`) — the list field's `Value` is simply the list — and `Preview` decides whether what
is held is shown. **No parameter turns one into the other** (cases).

- **A field line carries exactly ONE action icon.** Without a preview it is the upload trigger
  while empty and the **clear** once filled (replacing is clear-then-browse). **With a preview
  the image is a second surface**: the clear moves onto it (top-right, circled) and the line
  keeps the trigger, so replacing is in-place.
- **Picking over a value REPLACES it.** The single field never holds two, never lists, never
  shows a second clear.
- **No vendor chrome in the presentation, whoever draws it.** The vendor is the picker and
  nothing else; its selected-files template is suppressed. Reference case for **no `Mud*` chrome
  leaking through an `Ns*` component**, pinned by class name in the component tests. The house
  draws the files, or the page does with `Ns*` pieces (`Content`, below).
- **A page draws the files itself (`Content`, list field only) when lines or cards are not how it
  shows them** — photos in a grid beside documents in a list — because drawing them outside the
  field would show each one twice. The field then draws none of its own, no empty state either,
  and `Preview` has no effect; the button, the picking, the checks and the refusals stay the
  field's. **Removing a file is then the page's gesture on the same value**: a new list without
  the id, and reordering likewise. The field does not see that edit, so the component that makes
  it reports it, `SurfaceContext.SetDirty(this)` ([forms.md](forms.md)), and offers it only while
  the field is writable.
- **`UploadLabel` names the list field's button** where «Subir» does not say enough («Subir
  archivos»): the text drawn and the name announced. Blank keeps the house's word.
- **Multi always shows the trigger.** Unless the page draws them, the files without a preview are
  a list, each line with its own clear; with one they are thumbnail cards, each with its own
  clear. One selection is one edit.
- **The order IS the value.** A multi field with a preview reorders by drag and drop and raises
  `ValueChanged` with the new order. **The cover is `Value[0]` — there is no cover flag, ever.**
- **The list field is founded by its consumers, never in advance.**
- **Deletion rides the SAVE.** Clearing removes an id from the value and nothing else; the
  submit carries the final set and its handler diffs. *Accepted debt: an abandoned form leaves
  an orphan asset; no sweep exists.*
- **The house's empty states show the shape of what will land there** plus the trigger, so the box
  does not change size when the first file arrives — the dashed frame carries `NsIcons.Image` as an
  **illustration**, the one case `ns-mud.css` sizes a glyph outside the three steps.
- **`MaxSize` defaults to 5 MB and is per control**; `NsMultiFileUpload` also caps one selection
  with `MaxTotalSize`. A file over either is refused *on the field*, named, with the limit in
  the unit a person reads (KB under 1 MB), never dropped silently; every refusal of a selection
  stays shown. `Accept` is per control and is **enforced, not a hint**: a file whose extension or
  leading bytes fall outside it is refused, and the stored content type comes from the Stack's
  allow-list, never the client. A wildcard never admits svg/html — name them to allow them. An extension the allow-list does
  not know is admitted only when named or fitted by a token, stored as `application/octet-stream`.
  A field with no `Accept` keeps the client's type: declare `Accept` on anything served back.
- **Where bytes go is `IFileStore`, not the field's business.** The app's registered store
  answers for ordinary screens; a screen whose files belong to somebody other than the
  session's organization hands its own `Store`. `FileStore` remembers a saved file's name and
  content type for the scope, never its bytes. A store that cannot build a preview URL from an
  id answers null and the field shows no image.
