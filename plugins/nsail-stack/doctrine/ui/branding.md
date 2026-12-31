# Branding and theming

What a brand is, who supplies it, and why the client never resolves it twice.

The rule a page lives by — **change the `Brand`, never the vendor theme** — stays in
[intentional-ui.md](../intentional-ui.md). The record is in
[intentional-ui-cases-shell.md](../intentional-ui-cases-shell.md) under *Branding and theming*.

---

## The model

Branding is a vendor-agnostic, **serializable** object in `NSail.Components` (`Branding/`):
`Brand` — `Name`, `Typeface`, `DefaultDark`, two `BrandTheme`s (`Light`/`Dark`); `BrandTheme` —
per-scheme `Logo`, the accent and its states, the surface ladder, text, `Lines`, `LinesInputs`
and status colors, **hex strings only** (3, 4, 6 or 8 digits). **A colour that is not a hex never
reaches a stylesheet**: `NsTheme` and the vendor theme read the brand through `Brand.Checked()`,
which paints that slot as its scheme's default — not repaired, not thrown, since a page that fails
over one malformed slot costs more than the slot. `IBrandProvider` (async) supplies the active brand, the
async contract existing so a provider can resolve branding per organization. **Components never read
Mud palette types from app code.** Default look: warm grays in the house chrome's hue —
near-black in dark — with orange `#F68E1E`, in the device's scheme until the reader or the brand
picks one (`DefaultDark`, null for the device).

**`Typeface` is a key into `Typefaces`' catalog, never a scheme pick** — one family for both
light and dark, like `Name`, so it sits on `Brand` and not on `BrandTheme`. `Typefaces` is a
curated, self-hosted list of OFL families (`NSail.Components.Mud/wwwroot/fonts/{Key}.ttf`,
its license beside it as `{Key}-OFL.txt`), reachable at the one convention every reader uses —
`Typefaces.AssetPath(key)`, a web-root-relative path — rather than a per-tenant URL a kit would
have to resolve and store. `BrandMudTheme` sets it on `Typography.H1`-`H6`'s `FontFamily` only
when a key resolves, which is also the whole of the scope: the vendor's own unset `FontFamily`
inherits the body's, so a brand that picks nothing keeps the house typeface with no branch of
its own. **Only the heading ranks carry it — never `Body1`, `Body2`, `Caption` or `Subtitle`** —
because the brand name itself renders through `NsText`'s `As="Title"`, which is `Typo.h6`: one
family on H1-H6 is both the titles and the name, and nothing below them. `NsTheme` emits the
`@font-face` the browser loads it from, keyed the same way.

**A brand is picked in exactly two colours — `Chrome` and `Accent` — and only from the
catalogue.** `BrandSchemes.All` is a curated list of `BrandScheme` pairs (warm, cool, neutral,
dark and light chromes, the house's among them); an editor offers each as a swatch preview of
the app — band, a button, a selected tab — and never a free colour field, because a free pick
is what leaves text and marks unreadable and every derivation added to rescue one is another
rule that can still lose. `BrandScheme.Wear` lays a pair on a `BrandTheme` with its derived
states and inks, as a save does; `BrandSchemes.Nearest` maps a brand stored from a free pick to
its closest scheme, for the migration that retires it (a slot that does not parse takes the
house's, so the readable one decides), and the tenant is shown which one it got. A tenant stores
the pair, never a key — `Brand` carries colours — so the editor marks `BrandSchemes.Of(chrome,
accent)`, which compares hex by value (any case or length) and is null for a pair in no row, where
`Nearest` always answers. The catalogue carries a row for every pair a product writes when nobody
picks, so a brand saved with its defaults is marked and never moved. **Adding a scheme is a row and
its display name**: `BrandSchemeTests` holds every row, in both lit schemes, to what the band
draws — its ink and its quiet ink, `AccentOnChrome` on the band and on its wash — and to the
button label and the accent's ink on every rung; `BrandThemeContrastTests` sweeps its ladder. The
raw accent against the chrome is not a floor: what the band draws in the accent as a mark or a word
reads `AccentOnChrome` (below), and the faces it fills with the raw accent — a nav entry's count,
the skip link — carry their label at the button's floor, and a filled face that carries its own
label needs no contrast against the ground it stands on (WCAG 2.2 SC 1.4.11). Everything else is either a scheme constant or
derived. The derivations below still run over any hex: a row stored before the catalogue stays
until its migration, and `Brand.Checked()` admits any hex the API takes, so the floors are swept
over the cube and not only over the rows.

- **`Primary` is the stored name of the `Accent`.** Above the Data entity — `BrandTheme`, the Sdk
  model, `EditModel`, the editor — the colour is `Accent`; `BrandingHandler` maps at the edge, so
  no column moved for the name. `Secondary` and `Tertiary` are not in `BrandTheme`, the Sdk or
  the editor: a brand is two colours. In Data they are abandoned columns, carried over untouched
  on save so an old row still satisfies the `NOT NULL` it was written under.
- **Chrome does not derive from the accent** — mixing a yellow accent into a dark surface reads
  brown. Nothing derives from the accent but the accent's own states.
- **The surfaces wear the chrome's hue, never the accent's** — the two picks stay independent of each
  other, so an orange accent over steel-blue surfaces and the same orange over black ones are
  both a brand. A grey or black chrome leaves neutral greys.

**The palette is one fact in one place, and that place is `BrandTheme`.** `RowHover`, the four
status colours and the ink each of them is read in when it is FILLED are **scheme constants**:
they are not stored, they do not travel, and no editor offers one. **The surface and ink ladder
is a mask** — `Background`, `Surface`, `SurfaceRaised`, `Lines`, `LinesInputs` and the three inks
(`TextDisabled`, the refused rung, with the two above it): each rung's luminance is a constant of
the scheme, and its hue and a capped chroma are the chrome's (`BrandTone.Tint`). It is derived at
paint from `IsDark` and `Chrome`, so it is stored nowhere and travels only as those two, and
because the tint holds luminance, every contrast floor below is met on any chrome's greys.
**`Lines` and `LinesInputs` are two rungs and not one** because they answer two different
questions: `Lines` is decorative (a table row, an outlined paper), told apart by its own padding
too, so it owes nothing past a hairline; `LinesInputs` is an outlined field's border at rest, a
boundary with nothing else to tell it from the surface beside it, so it owes the large floor
(3:1) a free-standing line reads as a glyph for. Dark owes the same floor and not a lighter one —
an empty field with no visible edge is the same defect whichever way the scheme runs — so
`LinesInputs` is its own rung in both, a light line on the dark surface rather than a repeat of
`Lines`' own dark value. A decorative line drawn as part of a block outlined in `LinesInputs`
wears that rung with it: the sign-in card's divider shares its providers' outline
([styling.md](styling.md), A button's fill). The Sdk model carries the accent, its three states, `TextOnAccent`,
`Chrome` and the chrome's two inks; the Data entity carries `Primary`, `Chrome` and the two
abandoned columns. `SessionBrandProvider` starts from `BrandTheme.DefaultDark()`/`DefaultLight()`
and lays the row's picks over it — so **an install that saved a brand under an older palette
shows the current one on its next paint, with no UPDATE to run**, and there is no second copy to
drift. `BrandPaletteTests` (Architecture, enforced in the products' repository) keeps it one copy.

**A severity at full strength is a band, so its text is read against the fill and never against
the card** — `TextOnError`/`TextOnWarning`/`TextOnSuccess`/`TextOnInfo`, one per severity per
scheme, handed to the vendor's four `*ContrastText` slots. Left unset the vendor draws every
filled face in its own white, which on the dark scheme's `Info` is 2.21:1 — a block of colour
with a ghost of text on it. Each is near-black or white, whichever clears AA on that fill: **no
one ink serves all eight faces** (light `Success` and light `Error` read on white and every dark
fill reads on black), and no luminance RANKING picks them either — `#ef5350` ranks dark, which
would put white on it at 3.49:1. They are constants and not a `BrandTone` derivation because the
fills are constants too: there is no free pick here to derive against, and a palette value that
moves past the floor has to turn a test red rather than quietly drag its ink along.

**The same four constants read as a WORD are a criterion they do not meet, and the answer is a
step beside them rather than a move of them**: set as text on a card, light `Warning` read
3.32:1 and light `Info` 3.70:1, so the status channel leans each one into the scheme's ink
instead — `--ns-status-*`, `BrandTone.ToneLean`, the rule in [styling.md](styling.md). Re-tuning
the constants would repaint every filled face above to fix a word.

**`Background` sits a gentle, perceptible step under `Surface` in BOTH schemes — never a tonal
gulf, and never nothing.** Dark reads `#161513` against `#1c1a18` (1.05:1); light reads `#faf9f8`
against the white `Surface`/`SurfaceRaised` sit at (also 1.05:1) — white being as far as a light
rung can rise, which is why light spends its whole step on `Background` rather than on the
surfaces. Elevation carries the rest in both: dark's ring (`BuildElevations`) is the lit top edge
a black shadow cannot cast on a near-black surface, light's falls away over a pale surface and
leaves the shadow to do the work. A step any bigger reads as a hard edge of tone — two different
pages rather than one lifted off the other — which is what put a header card on Nueva Venta
(nsail#1815) to patch a gulf the ladder itself should never have opened.

**Main and aside are the same two rungs, and the step between them is the whole of the
difference.** The main surface's ground is the canvas (`Background`, what `NsPanel` paints
nothing over); the aside's is `Surface` (`ns-mud.css`: "the aside IS the content surface") — the
very step just described, never a tone of its own. A component tuned on the canvas therefore
reads the same standing in the aside, in both schemes, with elevation (the dark ring, the light
shadow) carrying the rest of the difference. **The condition that holds it: no component paints
its own ground.** A field, a tab strip and a table standing alone inherit whatever they stand on
(`ONE FRAME PER TABLE`, [styling.md](styling.md)); `NsCard` and `NsPaper` are the components that
DO paint one, which is why they belong to a section that earns separation from its siblings —
never to a plain group of fields with nothing beside it to be told apart from.

**`SurfaceTint` caps a rung's chroma, never its lightness** — `BrandTone.Tint` solves for the
mask's own relative luminance regardless of `cap`, so a rung only reads as near-white when its
OWN mask sits that close to white, backing its chroma off through the same narrow sRGB gamut the
light `Surface`/`SurfaceRaised` masks already sit in. A rung whose mask has gamut to spare rides
the cap at full strength instead, which under a vivid chrome is the difference between a tinted
canvas and a coloured page.

**The body floor is held on every rung of that ladder, the canvas included.** `Background` is a
ground text is set on and not only what the cards stand on: `NsPanel` paints nothing of its own
([styling.md](styling.md)), so every word inside a chromeless panel — a screen's muted figure, an
explanatory paragraph, a totals label — is read on the canvas and on nothing else. Both inks
above the refused rung clear 4.5:1 on the canvas, the card and the raised sheet, in both schemes,
and `BrandThemeContrastTests` sweeps the three; measuring the surfaces alone is how a muted rank
under the floor once reached three screens at once. The refused rung is the exception and its
comment in that file says why — it owes a CEILING, which the canvas's extra step would break.

---

## `BrandTone`: what is derived

What is derived is derived by `BrandTone` (`NSail.Tones`, in `NSail.Types`), *the* helper — one
implementation with four entries, never two parallel ones:

- `BrandTone.Accents(accent)` answers the states: hover, pressed, focus and `TextOnAccent` —
  whichever of dark and white text reads better on the accent by WCAG's ratio, which is what
  keeps a yellow brand and a sky-blue one readable. **Disabled is not among them**: a refusal is a
  state of a CONTROL, not of the accent — every button, glyph and menu row wears it and only a handful are ever the brand's
  colour — so it is a scheme constant, `BrandTheme.TextDisabled`, on the ink ladder's third rung.
- `BrandTone.Ink(chrome)` answers the two inks the band is read in, from the chrome's own
  luminance: dark ink on a light chrome in EITHER scheme, so the content's white text never
  crosses onto a pale bar.
- `BrandTone.AccentInk(accent, ink, grounds)` answers the accent worn as a WORD — the soft rung's
  label, a link, the active tab, the chapter a reader is on — on every ground that word is drawn
  on (below).
- `BrandTone.Tint(rung, chrome, cap)` answers a rung of the ladder in the chrome's hue: the
  rung's relative luminance is kept and solved for, the hue and chroma are taken in OKLCH (where
  an equal chroma looks equally coloured at every hue), the chroma capped — `SurfaceTint` for the
  surfaces, the lower `InkTint` for the inks — and backed off wherever sRGB cannot show it, so a
  pale steel never clips to cyan.

**It lives in the Stack because a paint has to reach it too**: a helper only the API edge can
call leaves every later derivation a stored column or a CSS blend, and a CSS blend cannot see how
bright a colour is. `NSail.Tones` and not `NSail.Colors` — that name shadows QuestPDF's `Colors`
inside every `NSail.*` namespace.

**Derived at save, never at paint**, for what IS stored: the accent's *states* are derived at the
API edge rather than in a column, because they are a pure function of the stored accent and four
more columns could only drift away from it. **`AccentSoft` — `NsAs.Important`'s fill — is derived
later still**, in CSS (`--ns-accent-soft`, `color-mix` over `--mud-palette-primary`): a tenth of
whatever accent the row picked, so it can never freeze one tenant's colour into another's
buttons, and mixed against `transparent` so one value reads on a card, a raised sheet and the
canvas alike. **The status channel's toned readings are derived there too** (`--ns-status-*`,
`color-mix` over a severity and `--mud-palette-text-primary`): the ink the lean goes toward flips
with the scheme, so one declaration serves both and neither needs a constant of its own.

---

## The accent as ink

**The accent is a GROUND — a fill, a glyph, a slider — and never a word.** Painted as text it is
the brand at full strength on a surface the brand had no say in: the active tab's label read
2.33:1 and the Manual's open chapter 1.87:1, which put the one word on each screen that says
where the reader is at the bottom of the legibility ladder. So **every place the accent has to be
a word reads one token, `--ns-accent-ink`** — the soft rung's label, an inline link or markdown anchor in a content region, the active
tab, the wizard's current step, the guide's open chapter — and a rule that sets `color` from
`--mud-palette-primary` is a defect (`AccentInkTests` sweeps the stylesheet for one; the single
exception is `.text-primary`, which tints an `NsImage`, and an image is a mark).

**The vendor's own classes owe the same floor once a screen reaches for them** — a text button's
`Color.Primary`, the `mud-primary-text` icon/label utility, the keyboard focus ring, an outlined
field's focused border — so `ns-mud.css` routes all four through `--ns-accent-ink` too, read off
the vendor's own selector rather than restated per call site. **Scoped to the content regions
only** (`.mud-main-content`, `.mud-dialog`, `.mud-popover`, `.ns-drawer` — the aside panel, which
wears the vendor's drawer class for its slide-in and is content, never the band — and `.ns-bare-frame`,
the frame `NsFullLayout` draws with no `Menu`, a card on the background): inside
`.mud-appbar` and `.ns-nav-drawer` the same four read `--ns-accent-on-chrome` instead, for the
reason below — `--ns-accent-ink` is an answer about a card and would land on a chrome of any
luminance.

**That ink is derived in code and not in CSS, which is the one thing it does not share with the
status channel's lean above: a severity is a CONSTANT, so a fixed fraction of it can be mixed in a
stylesheet, and an accent can be any hex. It is NOT `AccentHover` either.** Over the light scheme the house
accent's wash is `#faecdc` and its hover `#f79c39`, which reads 1.85:1 on it. A CSS blend (55%
accent, 45% the scheme's ink) fails the other way, because it never asks how bright the accent is:
4.53:1 for the house orange, 3.3:1 for a pastel pick, 2.97:1 for black over the dark scheme. **A
stored accent can be any hex, and none is ever an illegible one**, so the derivation
branches on the pick's own luminance, which `color-mix` cannot do. `BrandTone.AccentInk` leans the
scheme's own ink toward the accent as far as 4.5:1 holds **on every ground it is given** and no
further — less for a pastel, none at all for a colour that does not parse.

**Every ground at once, because which one is worst is itself a function of the pick**: a wash of a
bright accent darkens a light surface and lightens a dark one. `BrandTheme.AccentInk` hands over
the three rungs of the ladder and the accent's soft wash over each of them — `--ns-accent-soft`
mixes against `transparent`, so the label stands on the wash over whichever rung the button sits
on. The vendor's 6% hover, which is the ground under the active tab and the open chapter, needs no
entry of its own: it lies between a bare rung and the tenth below it, and the ink is never between
the two. **A row under the POINTER is not one of them**, unlike the status channel's grounds above:
nothing in the house sets a word in this ink inside a grid row — a `RowEditor` cell's field asks
for no visible label at all ([hosts.md](hosts.md)) — and widening to it would cost the default
brand two more steps of its own hue on every tab in the app to answer a screen that does not
exist.

**On the chrome it is a second derivation, `BrandTheme.AccentOnChrome`.** The band is any hex
while only the luminance of the content's surfaces is fixed, so a card's answer would land on a chrome of any
luminance; the drawer leans from `TextOnChrome` and reads against the chrome and the wash it marks
a row with. `ns-mud.css` names it `--ns-rail-accent`, with the band's own ink as the fallback, and
the entry a reader is on — nav and guide rail alike, one gutter, one pair — wears it; so does the
keyboard focus ring and the same four vendor classes above, wherever they land on `.mud-appbar`
or `.ns-nav-drawer` instead of a card.

`NsTheme` emits both for the scheme that is lit, and `ns-mud.css` only reads them. The floors are
swept, not sampled: `BrandThemeContrastTests` walks the accent cube in both schemes. On the
chrome, a floor cannot be promised over two arbitrary hexes at once — a mid-luminance chrome whose own
`Ink` does not clear it has nothing legible to lean from — so what is promised there is that
marking the row never reads worse than the band's plain ink.

---

## Scheme-only tokens

Not every `--ns-*` variable is about an arbitrary hex's luminance — `--ns-elevation-ring` (a
card's and a popover's edge), `--ns-scroll-shadow` (NsPanel's scroll edge) and
`--ns-alert-info-bg`/`-border`/`-ink` (a filled info alert's face) are about which of the two
FIXED schemes is lit, the one thing MudThemeProvider answers by swapping a palette's worth of
`--mud-palette-*` variables in place with no lasting selector of its own a stylesheet rule could
key off. `NsTheme` is still the one place both schemes are in hand to choose between, so it emits
each token's value for the lit scheme: the elevation ring is a white top edge in dark and a black
one in light (a white ring is invisible on a light card, nsail#2744); the scroll shadow is black
in both, faint in light and stronger in dark, because a black alpha darkens in proportion to its
ground, which keeps the ground's hue, and light's faint one moves a dark surface by a step nobody
sees (the token is the shadow at its darkest, against the edge; `ns-scroll-shadow` in `ns-mud.css`
fades it out from there); and the alert reads a
light-only tint — dark's own pair restates the vendor's flat fill, so nothing moves there.

The nav rail's scroll edge falls on the chrome, a free pick a dark scheme can wear light, so the
rail restates `--ns-scroll-shadow` from `--ns-scroll-shadow-on-chrome`: dark's band where the
scheme and the chrome are both dark, the faint one otherwise. Dark's alpha on a light chrome is a
hard line.

---

## Chrome

**Every ground is chrome, and chrome turns with the reader's scale.** The nav rail paints from
the drawer palette slot (`--mud-palette-drawer-background`, `ns-mud.css`), which is `Chrome` —
light in the light scale, dark in the dark one. So nothing renders on a ground that stands
outside the theme, and `BrandingBar` picks its logo variant from the scale alone: a host has no
ground to declare and no override to pass.

**`NsAppBar` takes no `Color`.** `MudAppBar`'s `Color.Primary` paints the header
`mud-theme-primary` — the raw brand primary at full strength, its text from `primary-text` —
which is the whole appbar palette painted over. `NsAppBar` leaves the default so the bar wears
`AppbarBackground`/`AppbarText`.

---

## Resolving and painting

**`GetBrand` returns `Brand?`, and `null` means "not known yet"** — a provider must never answer
a default `Brand` instead: the caller cannot tell that apart from a real answer, paints it, and
the real brand arriving after is the flash.

**The prerender hands the brand over; the client does not resolve it a second time.** **The
invariant is *the client's first render equals the server's last one*.** `NsTheme.Neutral` —
colourless grey — is the last resort only, for a client no prerender handed anything to (cases).

**`NsTheme` is the only place a `Brand` becomes the palette variables** — the vendor's
`--mud-palette-*` and the one `--ns-*` a stylesheet cannot compute — because the
vendor stylesheet ships no `:root` defaults and anything drawn before it mounts paints from
unset ones. `NsSetup` mounts it above the app; a document rendered with no app around it
(`NsProblemDocument`) mounts it alone.

**`NsTheme.Dark` resolves the same way `GetBrand` does — a live fact, never a guess held past
its welcome.** The reader's Claro/Oscuro wins; unset, the brand's `DefaultDark` decides; with that
null too, it follows the device's scheme from the first paint. A pick, the reader's or the
brand's, is known to the prerender, so the first paint already wears it and the device is never
asked over it. With neither, until a client answers — a prerender, a document with no circuit at
all, a WASM boot's first render — the stylesheet reads the device itself: the light scheme under
`:root`, the dark one under `@media (prefers-color-scheme: dark)`, the vendor's declarations
beside the NSail ones. After that the OS is asked once (`MudThemeProvider.GetSystemDarkModeAsync`)
and kept live (`WatchSystemDarkModeAsync`), and the answer is the media query's own reading, so
nothing on screen moves. React's `NsApp` resolves `dark` in the same order. **`Brand.DefaultDark`
is an owner's pick, never a guess:** null — a new brand's value — leaves the screen to the device,
and a brand sets it only where its owner wants every reader who has not chosen to open in that
scheme. `NsTheme` publishes what it resolved as the scoped `PageScheme`, which `NsRemoteImage`
reads to pick the light or dark logo ([styling.md](styling.md)). The routes that serve the product's
mark reach the faces through one seam a host fills, `IHouseMarkProvider` (styling.md, the house mark).

**Every saver announces in place; nothing reloads to repaint.** `BrandChanged` is the event —
published after a successful `CreateBranding`/`UpdateBranding` — and `NsSetup` (theme),
`BrandingBar` (logo) and `BrandingHead` (browser tab) all subscribe to it. Both `BrandingPage`
(Settings) and the onboarding `BrandingStep` publish it on save; a saver that skips the publish
leaves those three reading the old brand until something else forces a reload.
