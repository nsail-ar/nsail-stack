// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

[Route("/menu/guarded")]
[Microsoft.AspNetCore.Authorization.Authorize(Roles = "admin")]
public sealed class GuardedMenuTestPage : ComponentBase;

/// <summary>The anchored menu the Stack had no word for (nsail#438): a trigger that stays in
/// place and a list that opens against it. What it holds is items (NsMenuItem) and blocks
/// (NsMenuBlock) — and a block is not an item: no click, no tab stop of its own (a field it holds
/// keeps its own), presentational to the list, which is what makes it non-interactive by
/// construction rather than by a caller remembering not to wire it.</summary>
public sealed class NsMenuTests : BunitContext, IAsyncLifetime
{
    public NsMenuTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddSingleton<IStringSource>(new FixedStrings(new Dictionary<string, string>
        {
            ["Actions.Profile"] = "My Profile",
            ["Actions.Report"] = "Monthly report",
        }));
        Services.AddSingleton<StringCatalog>();
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsMenuTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only and
    // internal, so bUnit's synchronous teardown cannot dispose it (the same note every
    // popover-hosting fixture in this project carries).
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    async Task<IRenderedComponent<MenuHost>> Open(EventCallback onSwitch = default, bool? reportSelected = null, ActionItem? extra = null)
    {
        var cut = Render<MenuHost>(parameters => parameters
            .Add(host => host.OnSwitch, onSwitch)
            .Add(host => host.ReportSelected, reportSelected)
            .Add(host => host.Extra, extra));

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());

        return cut;
    }

    IElement Row(IRenderedComponent<MenuHost> cut, string text)
    {
        return cut.FindAll(".mud-menu-item").Single(item => item.TextContent.Contains(text, StringComparison.Ordinal));
    }

    [Fact]
    public void TheTriggerIsANativeButtonInTheTabOrder()
    {
        var trigger = Render<MenuHost>().Find(".mud-menu button");

        Assert.Equal("BUTTON", trigger.TagName);
        Assert.NotEqual("-1", trigger.GetAttribute("tabindex"));
        Assert.Null(trigger.GetAttribute("disabled"));
    }

    [Fact]
    public async Task TheItemsExistOnlyOnceTheTriggerIsClicked()
    {
        var cut = Render<MenuHost>();

        Assert.DoesNotContain("Alpha", cut.Markup, StringComparison.Ordinal);

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());

        Assert.Contains("Alpha", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Beta", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlockIsNotAnItem()
    {
        var cut = await Open();

        var identity = cut.Find(".probe-identity");
        var version = cut.Find(".probe-version");

        // Neither block is a menu item: no click handler, no tab stop, and marked
        // presentational so the list it renders inside offers no option that does nothing.
        Assert.Null(identity.Closest(".mud-menu-item"));
        Assert.Null(version.Closest(".mud-menu-item"));
        Assert.Equal("presentation", identity.ParentElement!.GetAttribute("role"));
        Assert.Equal("presentation", version.ParentElement!.GetAttribute("role"));
    }

    /// <summary>The list is a menu and its rows are menu items, and none of that is written
    /// here: MudMenu renders role="menu" and MudMenuItem role="menuitem", so a row that wrote a
    /// role of its own could only disagree with the list it lands in. A verb row writes nothing
    /// at all.</summary>
    [Fact]
    public async Task EveryRowIsAMenuItemOfTheMenuItLandsIn()
    {
        var cut = await Open();

        Assert.Equal("menu", cut.Find(".ns-menu-list").GetAttribute("role"));

        var verb = Row(cut, "My Profile");

        Assert.Equal("menuitem", verb.GetAttribute("role"));
        Assert.Null(verb.GetAttribute("aria-checked"));

        var address = Row(cut, "Monthly report");

        Assert.Equal("menuitem", address.GetAttribute("role"));
        Assert.Null(address.GetAttribute("aria-checked"));
    }

    /// <summary>The check that marks the row in force is an aria-hidden glyph, so the state is
    /// drawn and never announced unless the row says it itself — and inside a menu, saying it is
    /// aria-checked on a menuitemradio: menuitem carries no state at all. Both alternatives
    /// answer, because a row that is one of a choice and lost is not the same as a verb.</summary>
    [Fact]
    public async Task TheRowInForceAnnouncesItselfChecked()
    {
        var cut = await Open();

        Assert.Equal("menuitemradio", Row(cut, "Alpha").GetAttribute("role"));
        Assert.Equal("true", Row(cut, "Alpha").GetAttribute("aria-checked"));

        Assert.Equal("menuitemradio", Row(cut, "Beta").GetAttribute("role"));
        Assert.Equal("false", Row(cut, "Beta").GetAttribute("aria-checked"));
    }

    /// <summary>The second level reads like the first: the rows a submenu opens are the same
    /// component and carry the same role, which is what AC #3 of nsail#1281 asks for — the
    /// shape the supplier picker (nsail#1277) puts in front of a user.</summary>
    [Fact]
    public async Task ASubmenusRowsAreMenuItemsToo()
    {
        var cut = await Open();

        await Row(cut, "Change organization").ClickAsync(new MouseEventArgs());

        var nested = Row(cut, "Gamma");

        Assert.Equal("menuitemradio", nested.GetAttribute("role"));
        Assert.Equal("menu", cut.FindAll(".ns-menu-list")[1].GetAttribute("role"));
    }

    /// <summary>The two sites nsail#1281 could not reach from here, both the vendor's own now: a
    /// submenu's activator is a row of the list it stands in AND a thing that opens a second one,
    /// and it has to say both or a screen reader offers the rows behind it to nobody.</summary>
    [Theory]
    [InlineData("Change organization")]
    [InlineData("My account")]
    public async Task ASubmenusActivatorIsARowThatAnnouncesTheMenuItOpens(string label)
    {
        var cut = await Open();

        var activator = Row(cut, label);

        Assert.Equal("menuitem", activator.GetAttribute("role"));
        Assert.Equal(label, activator.GetAttribute("aria-label"));
        Assert.Equal("menu", activator.GetAttribute("aria-haspopup"));
        Assert.Equal("false", activator.GetAttribute("aria-expanded"));

        await activator.ClickAsync(new MouseEventArgs());

        activator = Row(cut, label);

        Assert.Equal("true", activator.GetAttribute("aria-expanded"));
        Assert.Equal(cut.FindAll(".ns-menu-list")[1].GetAttribute("id"), activator.GetAttribute("aria-controls"));
    }

    /// <summary>And the trigger, the other half of the same silence: it says it opens a menu,
    /// whether it is open, and which list it opens.</summary>
    [Fact]
    public async Task TheTriggerAnnouncesTheMenuItOpens()
    {
        var cut = Render<MenuHost>();

        var trigger = cut.Find(".mud-menu button");

        Assert.Equal("menu", trigger.GetAttribute("aria-haspopup"));
        Assert.Equal("false", trigger.GetAttribute("aria-expanded"));
        Assert.Equal("Session", trigger.GetAttribute("aria-label"));
        Assert.Equal("", trigger.TextContent.Trim());
        Assert.Single(trigger.QuerySelectorAll(".mud-icon-root"));

        await trigger.ClickAsync(new MouseEventArgs());

        trigger = cut.Find(".mud-menu button");

        Assert.Equal("true", trigger.GetAttribute("aria-expanded"));
        Assert.Equal(cut.Find(".ns-menu-list").GetAttribute("id"), trigger.GetAttribute("aria-controls"));
    }

    /// <summary>A rule between two families of rows is structure, not an offer: the list holds
    /// it as a separator so nothing arrows onto a row that does nothing.</summary>
    [Fact]
    public async Task ADividerIsNotAnItem()
    {
        var cut = await Open();

        var divider = Assert.Single(cut.FindAll(".ns-menu-divider"));

        Assert.Equal("separator", divider.GetAttribute("role"));
        Assert.Null(divider.GetAttribute("tabindex"));
    }

    [Fact]
    public async Task OnlyTheSelectedRowDrawsACheck()
    {
        var cut = await Open();

        var check = Assert.Single(cut.FindAll(".ns-menu-item-check"));
        var row = check.Closest(".ns-menu-item-row");

        Assert.NotNull(row);
        Assert.Contains("Alpha", row.TextContent, StringComparison.Ordinal);
    }

    /// <summary>A row whose text is data (an organization's name) overrides the derived label;
    /// a row that is a verb does not, and resolves "Actions.{Name}" like every other action.</summary>
    [Fact]
    public async Task ARowWithoutALabelResolvesTheActionsOwnString()
    {
        var cut = await Open();

        Assert.Contains("My Profile", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANestedMenuOpensAsASubmenu()
    {
        var cut = await Open();

        // The nested menu renders as a row of the open list, not as a second trigger beside
        // the first: the vendor reads the nesting and this component writes nothing for it.
        var nested = Row(cut, "Change organization");

        Assert.Contains("mud-menu-sub-menu-activator", nested.ClassName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANestedMenusRowDrawsItsIconItsWordsAndItsArrow()
    {
        var cut = await Open();

        var row = Row(cut, "My account");
        var icon = Assert.Single(row.QuerySelectorAll(".mud-menu-item-icon"));

        Assert.Equal(Render<NsIcon>(parameters => parameters.Add(glyph => glyph.Icon, NsIcons.Person)).Find("svg").InnerHtml, icon.InnerHtml);
        Assert.Equal("My account", row.TextContent.Trim());
        Assert.Single(row.QuerySelectorAll(".mud-menu-submenu-icon"));
        Assert.Empty(Row(cut, "Change organization").QuerySelectorAll(".mud-menu-item-icon"));
    }

    [Fact]
    public async Task ACommandRowRunsItsAction()
    {
        var ran = 0;
        var cut = await Open(EventCallback.Factory.Create(this, () => ran++));

        await Row(cut, "Beta").ClickAsync(new MouseEventArgs());

        Assert.Equal(1, ran);
    }

    /// <summary>Choosing a row closes the menu, which unmounts everything that drew it — a
    /// kit's whole menu body is a component of its own and goes with it. A command that runs
    /// on any Runner belonging to that tree is already disposed when the handler starts and
    /// vanishes without a word, which is the one thing a failure must not do; the row supplies
    /// a run of its own so the work outlives the menu.</summary>
    [Fact]
    public async Task ACommandOutlivesTheMenuItClosed()
    {
        var ran = 0;
        var cut = await Open(EventCallback.Factory.Create(this, () => ran++));

        var detached = Row(cut, "Detached");

        await detached.ClickAsync(new MouseEventArgs());

        Assert.Equal(1, ran);
    }

    /// <summary>nsail#1288: a Content face's click keeps the SAME handler across the tree's
    /// renders. A menu seated in a popover is re-rendered while it is being used — the vendor's
    /// own churn, thirteen renders a second with a list open against two idle — and a click
    /// wired to a delegate the render itself built is issued a fresh handler id by every one of
    /// them, so the gesture a caller already holds is aimed at a handler the renderer dropped.</summary>
    [Fact]
    public async Task AContentFacesClickKeepsItsHandlerAcrossRenders()
    {
        var cut = Render<MenuFaceHost>();

        var face = cut.Find(".ns-menu-activator");

        // The id Blazor issued for this element's click. It is what a dispatch — bUnit's and
        // the browser's alike — is aimed at, so it is the gesture's identity and not plumbing.
        var handler = face.GetAttribute("blazor:onclick");

        cut.Render(parameters => parameters.Add(host => host.Name, "sku-2"));

        Assert.Equal("sku-2", cut.Find(".probe-face").TextContent);
        Assert.Equal(handler, cut.Find(".ns-menu-activator").GetAttribute("blazor:onclick"));

        // And the face found BEFORE that render still opens the menu, which is the consequence
        // the tests downstream of this component live on.
        await cut.InvokeAsync(() => face.ClickAsync(new MouseEventArgs()));

        Assert.Equal(2, cut.FindAll(".mud-menu-item").Count);
    }

    /// <summary>nsail#1304: a Content face's trigger is ONE element to a reader. The vendor's own
    /// wrapper is the one that carries the tab stop and role="button", and it takes its name from
    /// the face's aria-label through name-from-content — so the face inside it carries neither a
    /// tabindex nor a role, or the same name would be answered by two nested nodes: a button
    /// inside a button to a screen reader, and an ambiguous locator to any strict reach by role.
    /// Whether Chromium will actually FOCUS that wrapper is a layout fact this layer cannot see
    /// (it refuses display:contents), and it is proven in a browser — MenuFaceFocusTests.</summary>
    [Fact]
    public void TheFacesTriggerIsOneElementToAReader()
    {
        var cut = Render<MenuFaceHost>();

        var trigger = cut.Find(".mud-menu-activator");
        var face = cut.Find(".ns-menu-activator");

        Assert.Equal("0", trigger.GetAttribute("tabindex"));
        Assert.Equal("button", trigger.GetAttribute("role"));
        Assert.Null(trigger.GetAttribute("aria-label"));

        Assert.Equal("Suppliers", face.GetAttribute("aria-label"));
        Assert.Null(face.GetAttribute("tabindex"));
        Assert.Null(face.GetAttribute("role"));
    }

    /// <summary>nsail#4032: the marks a lookup's Enter opens an offer's menu by (ns.js,
    /// pressOffer and enterOfferMenu). The face stands inside the vendor's wrapper, a click on
    /// the face opens the menu, and the popover that opens carries the house's class with the
    /// vendor's open mark and its rows. A vendor that moved any of them would leave the press
    /// opening nothing, or the cursor in the lookup's box.</summary>
    [Fact]
    public async Task AClickOnTheFaceOpensAPopoverThePageCanFind()
    {
        var cut = Render<MenuFaceHost>();

        var face = cut.Find(".ns-menu-activator");

        Assert.NotNull(face.Closest(".mud-menu-activator"));
        Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open"));

        await cut.InvokeAsync(() => face.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() =>
            Assert.Equal(2, cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item").Count));
    }

    /// <summary>nsail#4072: why an offer's Enter opens its menu by the face's click and never
    /// by a keystroke on the vendor's wrapper. A keyboard opening arms the vendor's focus on the
    /// first row and it acts on it at a later render, so rows a search brings in while somebody
    /// types take the cursor from the search; a click arms nothing. Read as the focus calls the
    /// vendor makes on a row's element once the rows arrive.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task OnlyAKeyboardOpeningHandsTheCursorToRowsThatArriveLater(bool keyboard, int handed)
    {
        var cut = Render<MenuLateRowsHost>();

        var face = cut.Find(".ns-menu-activator");

        if (keyboard)
        {
            await cut.InvokeAsync(() => face.Closest(".mud-menu-activator")!.KeyDownAsync(new KeyboardEventArgs { Key = "Enter", Code = "Enter" }));
        }
        else
        {
            await cut.InvokeAsync(() => face.ClickAsync(new MouseEventArgs()));
        }

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open .probe-search")));

        cut.Render(parameters => parameters.Add(host => host.Answered, true));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item").Count));

        var rows = cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item")
            .Select(row => row.GetAttribute("blazor:elementreference"))
            .ToHashSet();

        int Handed()
        {
            return JSInterop.Invocations
                .Where(call => call.Identifier == "Blazor._internal.domWrapper.focus")
                .Count(call => call.Arguments.OfType<ElementReference>().Any(element => rows.Contains(element.Id)));
        }

        if (keyboard)
        {
            cut.WaitForAssertion(() => Assert.Equal(handed, Handed()));
        }
        else
        {
            Assert.Equal(handed, Handed());
        }
    }

    /// <summary>nsail#4074: the cursor in a menu's own search spends the vendor's keyboard
    /// opening, so rows the search draws while somebody types leave the cursor where they type.
    /// Read as the focus calls the vendor makes on a row's element once the rows arrive.</summary>
    [Fact]
    public async Task TheCursorInAMenusOwnSearchKeepsItFromRowsThatArriveLater()
    {
        var cut = Render<MenuLateRowsHost>();

        var face = cut.Find(".ns-menu-activator");

        await cut.InvokeAsync(() => face.Closest(".mud-menu-activator")!.KeyDownAsync(new KeyboardEventArgs { Key = "Enter", Code = "Enter" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open .probe-search")));

        await cut.InvokeAsync(() => cut.Find(".probe-search").FocusInAsync(new FocusEventArgs()));

        cut.Render(parameters => parameters.Add(host => host.Answered, true));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item").Count));

        var rows = cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item")
            .Select(row => row.GetAttribute("blazor:elementreference"))
            .ToHashSet();

        Assert.DoesNotContain(JSInterop.Invocations, call => call.Identifier == "Blazor._internal.domWrapper.focus"
            && call.Arguments.OfType<ElementReference>().Any(element => rows.Contains(element.Id)));
    }

    /// <summary>nsail#4233: Arrow Down from a menu's own search reaches the first row and then
    /// the second, also after a term that drew no row at all, whose rows the vendor kept counting
    /// after they were gone. Read as the element the last focus call the vendor makes names.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArrowDownFromAMenusOwnSearchReachesItsRows(bool emptied)
    {
        var cut = Render<MenuLateRowsHost>();

        await cut.InvokeAsync(() => cut.Find(".ns-menu-activator").Closest(".mud-menu-activator")!.KeyDownAsync(new KeyboardEventArgs { Key = "Enter", Code = "Enter" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open .probe-search")));

        await cut.InvokeAsync(() => cut.Find(".probe-search").FocusInAsync(new FocusEventArgs()));

        cut.Render(parameters => parameters.Add(host => host.Answered, true));

        if (emptied)
        {
            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item").Count));

            cut.Render(parameters => parameters.Add(host => host.Answered, false));

            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item")));

            cut.Render(parameters => parameters.Add(host => host.Answered, true));
        }

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item").Count));

        var rows = cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item")
            .Select(row => row.GetAttribute("blazor:elementreference"))
            .ToList();

        string? Focused()
        {
            return JSInterop.Invocations
                .Where(call => call.Identifier == "Blazor._internal.domWrapper.focus")
                .Select(call => call.Arguments.OfType<ElementReference>().Select(element => element.Id).FirstOrDefault())
                .LastOrDefault();
        }

        foreach (var row in rows)
        {
            await cut.InvokeAsync(() => cut.Find(".probe-search").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown", Code = "ArrowDown" }));

            cut.WaitForAssertion(() => Assert.Equal(row, Focused()));
        }
    }

    /// <summary>nsail#4056: Escape and Tab from a menu's own search close the menu. The vendor
    /// answers both on the list only while the menu holds a row, and a menu that is a search
    /// alone holds none, so the block answers them; the page's return of the cursor to the
    /// lookup's box waits for the menu to close.</summary>
    [Theory]
    [InlineData("Escape")]
    [InlineData("Tab")]
    public async Task AKeyThatDismissesFromAMenusOwnSearchClosesTheMenu(string key)
    {
        var cut = Render<MenuSearchHost>();

        await cut.Find(".probe-face").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open .probe-search")));
        Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open .mud-menu-item"));

        await cut.InvokeAsync(() => cut.Find(".probe-search").KeyDownAsync(new KeyboardEventArgs { Key = key, Code = key }));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open")));
    }

    /// <summary>Any other key from the search is the search's, and the menu stands.</summary>
    [Fact]
    public async Task AnotherKeyFromAMenusOwnSearchLeavesTheMenuOpen()
    {
        var cut = Render<MenuSearchHost>();

        await cut.Find(".probe-face").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open .probe-search")));

        await cut.InvokeAsync(() => cut.Find(".probe-search").KeyDownAsync(new KeyboardEventArgs { Key = "g", Code = "KeyG" }));

        Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open"));
    }

    /// <summary>A Disabled menu keeps its trigger — named, greyed, and opening nothing. It is
    /// the shape of a list that has nothing to say YET, which is not the shape of one nobody may
    /// use: that one is withheld whole (NsMenuWritabilityTests).</summary>
    [Fact]
    public async Task ADisabledMenuKeepsItsTriggerAndOpensNothing()
    {
        var cut = Render<MenuHost>(parameters => parameters.Add(host => host.Locked, true));

        var trigger = cut.Find(".mud-menu button");

        Assert.NotNull(trigger.GetAttribute("disabled"));
        Assert.Equal("Session", trigger.GetAttribute("aria-label"));

        await trigger.ClickAsync(new MouseEventArgs());

        Assert.DoesNotContain("Alpha", cut.Markup, StringComparison.Ordinal);
    }

    /// <summary>Escape and Tab dismiss the list of a menu opened by a CLICK, where the cursor
    /// never left the trigger and the vendor's own handler — read off the list's wrapper inside
    /// the popover — sees neither key. Both are answered on the span around the trigger, because
    /// keydown bubbles there; what a list the cursor is already inside does with them stays the
    /// vendor's and is not restated here.</summary>
    [Theory]
    [InlineData("Escape")]
    [InlineData("Tab")]
    public async Task TheListIsDismissedFromTheTriggerItWasOpenedFrom(string key)
    {
        var cut = await Open();

        Assert.Contains("Alpha", cut.Markup, StringComparison.Ordinal);

        await cut.Find(".mud-menu button").KeyDownAsync(new KeyboardEventArgs { Key = key });

        Assert.DoesNotContain("Alpha", cut.Markup, StringComparison.Ordinal);
    }

    /// <summary>A row runs from inside the vendor's popover tree, which is a sibling of the
    /// router: no surface cascade reaches in, so the root surface has to answer for the link's
    /// target or the address silently degrades to a bare route.</summary>
    [Fact]
    public async Task ALinkRowFollowsItsDestination()
    {
        var cut = await Open();

        var profile = Row(cut, "My Profile");

        await profile.ClickAsync(new MouseEventArgs());

        var navigation = (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

        Assert.EndsWith("/probe/admin", navigation.Uri, StringComparison.Ordinal);
    }

    /// <summary>A destination the route table does not hold is a real anchor, so the browser
    /// opens the tab on the gesture itself — a click, a middle-click, Enter — where a window
    /// opened from a handler after a round trip is what a popup blocker drops. The page behind
    /// stays where it was.</summary>
    [Fact]
    public async Task ARowWithAnAddressIsAnAnchorThatOpensANewTab()
    {
        var cut = await Open();

        var row = Row(cut, "Monthly report");

        Assert.Equal("A", row.TagName);
        Assert.Equal("/files/report.pdf", row.GetAttribute("href"));
        Assert.Equal("_blank", row.GetAttribute("target"));
        Assert.Contains("noopener", row.GetAttribute("rel") ?? string.Empty, StringComparison.Ordinal);

        await row.ClickAsync(new MouseEventArgs());

        var navigation = (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

        Assert.Equal("http://localhost/", navigation.Uri);
        Assert.Empty(navigation.History);
    }

    [Fact]
    public async Task ChoosingAnAddressRowClosesTheMenu()
    {
        var cut = await Open();

        await Row(cut, "Monthly report").ClickAsync(new MouseEventArgs());

        Assert.DoesNotContain("Monthly report", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open"));
    }

    /// <summary>A row handed a destructive act directly, with no toolbar to decide it, wears the
    /// error ink by the same rule; every ordinary row beside it keeps the menu's ink.</summary>
    [Fact]
    public async Task ARowHandedADestructiveActIsDrawnInTheErrorInk()
    {
        var cut = await Open(extra: new ActionItem { Name = "Cancel", As = NsAs.Danger, OnClick = () => Task.CompletedTask });

        var row = Assert.Single(cut.FindAll(".mud-menu-item.ns-menu-item-destructive"));

        Assert.Contains("ns-status-error", row.ClassList);
        Assert.Contains("Cancel", row.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("ns-menu-item-destructive", Row(cut, "My Profile").ClassList);
        Assert.DoesNotContain("ns-menu-item-destructive", Row(cut, "Monthly report").ClassList);
    }

    /// <summary>A refused row is the disabled state's, whatever its act would destroy.</summary>
    [Fact]
    public async Task ARefusedDestructiveRowIsNotDrawnInTheErrorInk()
    {
        var cut = await Open(extra: new ActionItem { Name = "Cancel", As = NsAs.Danger, Disabled = true, OnClick = () => Task.CompletedTask });

        Assert.Empty(cut.FindAll(".ns-menu-item-destructive"));
        Assert.Empty(cut.FindAll(".mud-menu-item.ns-status-error"));
    }

    /// <summary>The address changes what the row does and nothing about its face: the label
    /// derives as Actions.{Name}, the glyph is drawn, a Disabled row is greyed and hands the
    /// browser no address, and a row among a choice still announces itself.</summary>
    [Fact]
    public async Task AnAddressRowKeepsItsLabelIconAndDisabled()
    {
        var cut = await Open(reportSelected: true);

        var row = Row(cut, "Monthly report");

        Assert.NotNull(row.QuerySelector(".mud-menu-item-icon"));
        Assert.Equal("menuitemradio", row.GetAttribute("role"));
        Assert.Equal("true", row.GetAttribute("aria-checked"));
        Assert.NotNull(row.QuerySelector(".ns-menu-item-check"));
        Assert.Equal("_blank", row.GetAttribute("target"));

        var unavailable = Row(cut, "Unavailable");

        Assert.Equal("true", unavailable.GetAttribute("aria-disabled"));
        Assert.Null(unavailable.GetAttribute("href"));
    }

    /// <summary>An address that arrives written is drawn only where WebAddress admits it, so a
    /// "javascript:" row is not offered at all.</summary>
    [Fact]
    public async Task AnAddressNoDoorMayOpenIsNotOffered()
    {
        var cut = await Open();

        Assert.DoesNotContain("Refused", cut.Markup, StringComparison.Ordinal);
    }

    /// <summary>A page row is still asked of the page's own authorization, through the same gate
    /// a nav entry and an NsPageLink ask; an address row has no page to ask.</summary>
    [Fact]
    public async Task APageRowTheGateRefusesIsWithheld()
    {
        Services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory>();
        Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Logger<>));
        Services.AddScoped<PageGate>();

        var auth = AddAuthorization();
        auth.SetAuthorized("clerk");
        auth.SetRoles("clerk");

        var cut = await Open(extra: new ActionItem { Name = "Guarded", PageType = typeof(GuardedMenuTestPage), Target = Surfaces.Main });

        Assert.DoesNotContain("Guarded", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Monthly report", cut.Markup, StringComparison.Ordinal);
    }
}
