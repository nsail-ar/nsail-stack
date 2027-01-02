# Components

The Blazor UI library. Components expose what the user means to do and what kind of data is
shown (`NsMoneyField`, `NsSubmit`, `As="NsAs.Main"`), never a vendor's variants, so a screen
reads like application meaning and the renderer underneath can change. Labels, titles and
columns are derived from the message or model a screen binds, not typed.

## Packages

| Package | What it is | Referenced by |
|---|---|---|
| `NSail.Components` | Vendor-free semantics: `NsPage`/`NsPartial` base classes, `NsForm`, field bases, routing and surfaces, navigation menu, actions, dashboard/guide/onboarding/skills contributors, brand and theme types, `NsIcons` catalog types, `[Authorize<TMessage>]` | Web, client (through `Components.Mud`) |
| `NSail.Components.Mud` | The renderer: every `Ns*` component drawn with MudBlazor, the shell (`NsMainLayout`, `NsNavMenu`, `NsSurface`), `NsIcons`, `ns-mud.css`, the Stack's own `strings.json`/`strings.es.json`, `AddComponentServices()` | Blazor client; the Web host through `NSail.BaseServices.WebApp` |
| `NSail.Components.DaisyUI` | Scaffold for a second renderer; carries no components yet | nobody |

MudBlazor stays inside `Components.Mud`: no public NSail API takes a `Variant`, `Color` or `Mud*`
type, and a page never names one. Kit and app screens are plain Razor composing `Ns*`.

## Use it

The client project (`Microsoft.NET.Sdk.BlazorWebAssembly`) references `NSail.Components.Mud`,
embeds its `strings*.json` ([Localization](../Localization/README.md)) and registers:

```csharp
builder.Services.AddComponentServices();   // Mud services, route table, dialogs, settings, strings

services.AddRoutesFromAssembly();          // pages of this assembly
services.AddStringsFromAssembly();
services.AddNavMenu<Menu>();               // INavMenuContributor
services.AddMessagePolicies();             // so [Authorize<TMessage>] can be answered
```

The host document is `NsApp` (from `NSail.BaseServices.WebApp`) with `NsAssets`, `NsSplash`,
`NsSetup` and the client's `Routes`; `Routes.razor` is
`<NsRouter DefaultLayout="..." ProductName="...">` with a `NsPageNotFound` (`ProductName` names
the tab while the brand has none); the layout composes `NsMainLayout` (`Header`, `Drawer`,
`Content`, `Aside`, `Companion` slots) with `NsNavMenu`, `NsContainer` and `NsSurface` regions.
The Sample's `App.razor`, `Routes.razor` and `Layouts/MainLayout.razor` are the shape to copy.

A page inherits `NsPage` (deny-by-default: it requires a signed-in user unless `[AllowAnonymous]`),
is guarded by the message it sends, and binds messages:

```razor
@page "/contacts/new"
@attribute [Authorize<CreateContact>]
@inherits NsPage

<NsForm TModel="CreateContact" Model="_model" OnSubmit="OnSubmit">
    <NsPanel>
        <Header><NsTitleBar Title="@GetTitle()" /></Header>
        <Content>
            <NsGrid>
                <NsItem Grow><NsTextField @bind-Value="_model.Name" AutoFocus /></NsItem>
            </NsGrid>
        </Content>
        <Footer><NsSubmit /></Footer>
    </NsPanel>
</NsForm>
```

## Configuration

**Registration** (`NSail.Components`, all on `IServiceCollection`):

| Call | Registers |
|---|---|
| `AddComponentServices()` (Mud) | MudBlazor services (snackbar bottom-center), `AddRouteTable()`, `DialogManager`, `ProblemManager`, `DeviceMemory`, `IDeviceProvider`, `PageScheme`, `PageGate`, `NavMenu`, the frame's `HelpMenu` contributor (the *Help* group with Atajos de Teclado), `Companion`, this assembly's strings, `AddSettings()`, a default `IBrandProvider`, `IThemeProvider` and `IHouseMarkProvider` (`TryAdd`) |
| `AddRoutesFromAssembly(assembly?)` | An `IRouteContributor`; typed URLs come from `GetUrl<TPage>` |
| `AddMessagePolicies()` | `[Authorize<TMessage>]` support; both hosts call it |
| `AddNavMenu<T>()`, `AddNavMenuCount<T>()`, `AddNavMenuSearch<T>()`, `AddNavMenuArrangement<T>()` | Menu entries, counts behind an entry, drawer search results, an install's order/label/visibility |
| `AddActions<T>()` | `IActionContributor<TOutlet>` for every outlet it implements |
| `AddDashboard<T>()` | `IDashboardContributor` / `IDashboardContributor<TSubject>` |
| `AddOnboarding<T>()` | `IOnboardingContributor` (wizard steps) |
| `AddGuide<T>()`, `AddGuidePage<TPage>()` | Guide chapters and the page that shows them |
| `AddSkills<T>()` | `ISkillContributor` playbooks |
| `AddRouteGate<T>()` | `IRouteGate`, a router-level veto asked per route |

**Brand and theme.** `IBrandProvider.GetBrand()` answers the active `Brand` (`Name`, `Typeface` key
from `Typefaces`, `DefaultDark`, `Light` and `Dark` `BrandTheme`), or `null` while not yet known.
`DefaultDark` is the scheme a reader who picked none opens in; null, the default, follows the device.
Without one, `StaticBrandProvider(new Brand())` applies; a per-tenant provider replaces it:

```csharp
services.AddSingleton<IBrandProvider>(new StaticBrandProvider(new Brand { Name = "Acme Tasks" }));
```

**House mark.** `IHouseMarkProvider.Mark` answers the product's mark as routes, a `HouseMark(Url,
DarkUrl)`, or `null`. `NsSplash`, `NsPageFace`, `NsPageNotFound` and `NsErrorBoundary` draw it when
handed no `LogoUrl`, and `NsHouseMark` draws it on a page. The default fills none (no mark, no
request); a host fills it once:

```csharp
services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/logo.svg", "/logo-dark.svg")));
```

A `BrandTheme` stores only what is picked (`Accent`, `Chrome`, logo, status colours); surfaces and
inks are derived from it. `Accent` and `Chrome` are picked from `BrandSchemes.All`
(`BrandScheme.Wear` lays a pair on a theme, `BrandSchemes.Of` finds the scheme a stored pair is,
`BrandSchemes.Nearest` maps an older free pick to one). `IThemeProvider` answers per-user
`ThemeSettings` (`DarkMode`; null wears the brand's `DefaultDark`).

**Icons.** `NsIcons` is the generic vocabulary (`Home`, `Add`, `Edit`, `Delete`, `Save`, ...), each a
`Glyph` of inline SVG. An app declares its own catalog of `Glyph`s for domain icons; the plugin's
`new-icon` skill adds one.

**Semantic enums**, statically imported in `_Imports.razor`: `NsAs` (`Default`, `Main`, `Important`,
`Inline`, `Submit`, `Filter`, `Send`, `Danger`), `NsTextAs`, `NsSize`, `NsAlign`, `Surfaces`.
`NsBreakpoint` is written in full (`Breakpoint="NsBreakpoint.Never"`).

**Component families** (the contract of each is in its doctrine page):

| Family | Components | Contract |
|---|---|---|
| Pages and base | `NsPage`, `NsPartial` (`Send`, `Publish`, `Subscribe`, `Translate`, `Confirm`, `Notify`, `GetTitle`, `GetAction`, `GetLink`, `GetUrl<TPage>`), `Runner` | [surfaces.md](../../../plugins/nsail-stack/doctrine/ui/surfaces.md) |
| Forms | `NsForm` (`Model`, `OnLoad`, `OnSubmit`, `OnReload`, `Untracked`, `KeepOpen`, `Disabled`, `ReadOnly`), `NsSubmit`, `NsClose`, `NsFieldRefusal`, `NsRecordState`, `NsComposer` | [forms.md](../../../plugins/nsail-stack/doctrine/ui/forms.md) |
| Fields | `NsTextField`, `NsEmailField`, `NsPhoneField`, `NsUrlField`, `NsTextArea`, `NsPasswordField`, `NsSearchField`, `NsNumericField`, `NsMoneyField`, `NsPercentField`, `NsDateField`, `NsTimeField`, `NsDateTimeField`, `NsDurationField`, `NsColorField`, `NsCheckBox`, `NsSelect`, `NsMultiSelect`, `NsAutocomplete`, `NsRadioGroup`, `NsFileUpload`, `NsMultiFileUpload` (`Content`: the page draws the files held, the field none; `UploadLabel`: the upload button's name), `NsHelp`, `NsNoOptions`. Common parameters: `Label` (derived when omitted), `Value`, `For`, `Disabled`, `ReadOnly`, `Placeholder`, `Helper`, `Required`, `Rule` (a caller's rule: value in, problem key out), `AutoFocus`, `Grow` | [fields.md](../../../plugins/nsail-stack/doctrine/ui/fields.md) |
| Actions | `NsButton`, `NsAction`, `NsLink`, `NsPageLink`, `NsActionOutlet`, `NsActionToolbar` (`Buttons`: every act drawn as a filled, worded button), `ActionItem` (`As` the act's intention under `Buttons`, `Group` the kebab's affinity, `Heading`/`HeadingIcon` a grouping presenter's heading, `ActionHeading.Of`, `View` a view an in-place presenter draws with an `ActionView`); navigating is `NsLink`, executing is an action component | [actions.md](../../../plugins/nsail-stack/doctrine/ui/actions.md), [menus.md](../../../plugins/nsail-stack/doctrine/ui/menus.md) |
| Hosts of many things | `NsTable`/`NsTh`/`NsTd` (`Rows` (held in hand, no `OnQuery`: above 50 rows drawn a page at a time, never under a `RowEditor`), `OnQuery`, `RowTemplate`, `RowEditor`, `OnRowConfirmed`: with a listener Enter in a written row confirms it and opens no other, and the listener is told the row and places the cursor, `Mode`, `Exportable`, `MaxHeight`: a CSS length the table never grows past, its container the one scroller; `MaxExportRows`: the most rows an export writes, at least 1, `TableExport.DefaultRowCap` unless set; past it the export is refused with a message), `NsTabs`/`NsTab`, `NsSegmentedControl` (`Label`: the group's name, read and not drawn; `Options` of `NsSegment`, two to four; `Value`, `ValueChanged`: another option pressed; `Breakpoint`: the container width under which the options with an icon drop their word, none unless set), `NsListEditor`, `NsTree`, `NsTimeGrid` (`Items` of `NsTimeGridItem`: a day's untimed entries, at its head above the hours; `Limit` a day, three unless set, then how many are left, unfolded in place; `OnClick`: an entry; `OnClickAt`: a click on bare time, as the column's date and time of day)/`NsTimeBlock` (`OnClickAt`: where in the block a click landed), `NsTimeline` (`Groups` of `NsTimelineItem` bars and marks, each group's name pinned under the dates while its rows scroll; `OnFold`: a group asked to fold or open, reported with its `Id` and never applied, and with a listener a group's `Folded` draws it as one bar, in its `Color` and with its `Tooltip`; `Links` solid or dashed, `Now`: the today line and the day it opens on; `Tints`: the days shaded as a whole, each named by its date; `Scale` of `NsTimelineScale`: `Days` unless set, `Weeks` or `Months`, the days narrower in each; a mouse drags it from its rows; no taller than the room its surface has left, or than the window where nothing around it scrolls, its rows scrolling under pinned dates; `OnClick`; `OnMove`: a movable item dropped on another day, reported and never applied, and none in `Months`), `NsMonthGrid` (`Month` in whole weeks from `FirstDayOfWeek`, Monday unless set; `Items` of `NsMonthGridItem`, `Limit` a day, three unless set, then how many are left; `Now`: the day marked as today; `Tints`; `OnClick`: an entry; `OnDayClick`: a day; too narrow for texts, each day shows its count of entries), `NsDashboard` (`Empty`: the gate left no card; `Silent`: every allowed card drew nothing)/`NsSubjectDashboard` (`Empty`: the gate left no card for the subject), `NsLoad` (`OnLoad`: loading, content, failure with retry where a second try can pass; `ReloadOn`: the published event types that re-read it; `ReadOnce`: a read fixed for the visit, never beside `ReloadOn`) | [hosts.md](../../../plugins/nsail-stack/doctrine/ui/hosts.md) |
| Layout and styling | `NsPanel`, `NsPageHeader`, `NsTitleBar`, `NsToolbar`, `NsGrid`/`NsItem`, `NsStack`, `NsCard`, `NsPaper`, `NsExpander`, `NsAlert`, `NsText`, `NsChip`, `NsInfoPanel`/`NsFact`, `NsStatusText`/`NsStatusDot`, `NsMeter`, `NsBarChart`, `NsTooltip`, `NsTimeAgo`, `NsRemoteImage`, `NsHouseMark`, `NsIcon` | [styling.md](../../../plugins/nsail-stack/doctrine/ui/styling.md) |
| Shell and surfaces | `NsRouter`, `NsMainLayout`, `NsContainer`, `NsSurface` (`Surfaces.Aside`, `Modal`, `Dialog`), `NsDrawer`, `NsDialog`, `NsCompanion`, `NsErrorBoundary`, `NsPageNotFound`, `NsPageError`, `DialogManager`; `Companion` (`Open`, `Close`, `Toggle`; `Fill`/`Dock`: the whole window or the side, `FillsScreen`, `Changed`) | [surfaces.md](../../../plugins/nsail-stack/doctrine/ui/surfaces.md), [focus.md](../../../plugins/nsail-stack/doctrine/ui/focus.md) |
| Navigation | `NavMenuItem` (`Name`, `Icon`, `PageType`, `Url`, `Command`, `Chord`, `Weight`, `Permission`, ...), `INavMenuContributor`, `HelpMenu`, `NsNavMenu` | [navigation.md](../../../plugins/nsail-stack/doctrine/ui/navigation.md) |
| Guided flows | `NsWizard` (`Heading`: the sequence's name in its panel's title row; `Brand`: the host's name and logo at the head of the rail, the fragment `NsNavMenu`'s `Brand` takes), `WizardContext`, `NsFullLayout`, `IRouteGate`; `NsGuide`, `NsGuideLink`; `ISkillContributor` | [wizard.md](../../../plugins/nsail-stack/doctrine/ui/wizard.md), [guide.md](../../../plugins/nsail-stack/doctrine/ui/guide.md), [skills.md](../../../plugins/nsail-stack/doctrine/ui/skills.md) |
| Branding and settings | `Brand`, `BrandTheme`, `IBrandProvider`, `IThemeProvider`, `PageScheme`, `LanguageSettings`, `DeviceMemory` | [branding.md](../../../plugins/nsail-stack/doctrine/ui/branding.md), [settings.md](../../../plugins/nsail-stack/doctrine/ui/settings.md) |

**Labels and keys.** Fields read their label from their binding expression, `NsTh`/`NsTd` from
`For="() => context.Name"`, a page title from its type (`GetTitle()`); a key with no text renders
as itself. See [Localization](../Localization/README.md) and
[localization.md](../../../plugins/nsail-stack/doctrine/ui/localization.md).

## How it fits

- Sends and publishes through [Messaging](../Messaging/README.md) (`Send`, `Publish`, `Subscribe`);
  a page is guarded by the message it sends ([Security](../Security/README.md)).
- Keys come from [Localization](../Localization/README.md) and [Metadata](../Metadata/README.md).
- Per-user and per-device preferences (language, theme, columns) go through
  [Settings](../Settings/README.md); list export uses [Exporting](../Exporting/README.md).
- Refusals arrive as `Problem`s from [Types](../Types/README.md) and are placed on the field they name.
- The host half of the shell (`NsApp`, request localization, the request-side `IDeviceProvider`) is
  [BaseServices](../BaseServices/README.md). [React](../React/README.md) is the other client, with
  the same keys.

## Going deeper

- Guide: [getting-started.md](../../../docs/getting-started.md), section "The Blazor client"
- Doctrine: [intentional-ui.md](../../../plugins/nsail-stack/doctrine/intentional-ui.md) (the rules a screen is built by), [ui/README.md](../../../plugins/nsail-stack/doctrine/ui/README.md) (the per-component shelf)
- Sample: [NSail.Sample.Wasm](../Sample/NSail.Sample.Wasm) (`Contacts/` pages, `Layouts/MainLayout.razor`, `Screens.cs`), host document in [NSail.Sample.Web/App.razor](../Sample/NSail.Sample.Web/App.razor)
- Tests: [test/Stack/Components](../../../test/Stack/Components) (bUnit)
