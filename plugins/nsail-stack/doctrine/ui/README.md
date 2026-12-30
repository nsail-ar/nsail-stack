# The UI reference shelf

The per-component contracts and the Stack-internal seams. **The rules a screen is designed by
are not here** — they are [intentional-ui.md](../intentional-ui.md), and the record behind them
is [intentional-ui-cases.md](../intentional-ui-cases.md). Read the page for the thing you are
placing.

| Page | Covers |
|---|---|
| [fields.md](fields.md) | `NsTextField`, `NsSearchField`, `NsPasswordField`, `NsSelect`, `NsMultiSelect`, `NsAutocomplete`, `NsRadioGroup`, `NsDateField`, `NsDateTimeField`, `NsNumericField`, `NsMoneyField`, `NsColorField`, `NsFileUpload`, `NsMultiFileUpload`, `NsField`, `NsFieldRefusal`, `NsHelp`, `NsNoOptions` |
| [actions.md](actions.md) | `NsButton`, `NsLink`, `NsAction`, `NsPageLink`, `NsSubmit`, `NsClose`, `NsActionOutlet`, `NsActionToolbar`, `ActionItem`, the contribution mechanism, a grid row's action cell |
| [forms.md](forms.md) | `NsForm`: the read half (`OnLoad`, `Document`, the three states), tracking, the exit guard, closing, `ApplyProblem`, the Enter policy, `NsComposer` (the composer) |
| [focus.md](focus.md) | Where a navigation's arrival hands the cursor — `NsArrivalFocus`, the marker `AutoFocus` writes and the typed box's own `FocusOnRender`, which is not it, `NsPageHeader.ArrivalFocus`, the screen's name as the focusable `h1`, the tab title `NsDocumentTitle` derives, the touch rule |
| [keyboard.md](keyboard.md) | The keyboard contract per control, the walk a screen is done by, and the known reds |
| [hosts.md](hosts.md) | `NsTable`/`NsTh`/`NsTd`, `NsTabs`/`NsTab`, `NsSegmentedControl`, `NsListEditor`, `NsTimeGrid`/`NsTimeBlock`, `NsTimeline`, `NsMonthGrid`, `NsDashboard`/`NsSubjectDashboard`, `NsLoad` |
| [styling.md](styling.md) | `NsGrid`/`NsItem`, `NsStack`, `NsCard`, `NsPanel`, `NsPaper`, `NsInfoPanel`/`NsFact`, `NsExpander`, `NsText`, `NsRemoteImage`, `NsTooltip`, `NsTimeAgo`, `NsBarChart`, `NsMeter`, `NsStatusText`/`NsStatusDot`, `ns-mud.css`, container queries |
| [surfaces.md](surfaces.md) | The base chain, and the query, size, stacking and announce seams |
| [menus.md](menus.md) | `NsMenu`, `NsMenuItem`, `NsMenuBlock`, `NsMenuDivider`, `ActionItem.Menu`, `NsDropdown` |
| [navigation.md](navigation.md) | `NavMenuItem`, `INavMenuContributor`, `INavMenuCount`, `INavMenuSearch`/`NavMenuResult`, `NavMenuCountsChanged`, `NsNavMenu` |
| [wizard.md](wizard.md) | `NsWizard`, `WizardContext`, `IRouteGate`, `NsFullLayout` |
| [settings.md](settings.md) | `SettingsManager`, `ISettingsContributor`, `SettingsItem`/`SettingsMenu`, `DeviceMemory` |
| [guide.md](guide.md) | `IGuideContributor`, `GuideItem`, `GuideReader`, `GuideRoute`, `NsGuide`, `NsGuideLink`, `Markdown.ToHtml` as a chapter's renderer |
| [skills.md](skills.md) | `ISkillContributor`, `SkillItem`, `EmbeddedSkillBody`, `SkillItem.Verify` |
| [branding.md](branding.md) | `Brand`, `BrandTheme`, `IBrandProvider` |
| [localization.md](localization.md) | `StringManager`, `IStringSource`, the derived keys, culture negotiation |
| [copy.md](copy.md) | The Spanish copy: neutral words, one word per concept, short and formal, the slang sweep |

Not on the shelf, because nothing but the layout composes them: `NsDialog`, `NsOpenDialog`,
`NsConfirmDialog` (the yes/no question `DialogManager.Confirm` opens, and where its cursor lands
is [forms.md](forms.md)'s *Focus on open*), `NsDialogExit` (the dialog's own, and its rule is
[actions.md](actions.md)'s), `NsMainLayout`, `NsContainer`, `NsDrawer`, `NsSurface`, `NsApp`,
`NsRouter`.
