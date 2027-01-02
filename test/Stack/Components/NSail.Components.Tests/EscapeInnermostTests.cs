// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>The innermost open thing wins Escape (menus.md): inside the wrapper a routed surface
/// and the companion region take Escape from, an open dropdown, help, toned help, expander or lookup
/// list answers the key and stops it, and only the next Escape closes the surface. The browser reads each
/// <c>:stopPropagation</c> flag after that element's handler returned; bUnit reads them all
/// before any handler runs, so the order is the browser suites' and the flag at that instant is
/// what is pinned here.</summary>
public sealed class EscapeInnermostTests : BunitContext, IAsyncLifetime
{
    static readonly KeyboardEventArgs Escape = new() { Key = "Escape" };

    int _closes;

    public EscapeInnermostTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton<IStringSource>(new FixedStrings(new Dictionary<string, string>
        {
            ["Common.Help"] = "Ayuda"
        }));
        Services.AddSingleton<StringCatalog>();
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(EscapeInnermostTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only and internal,
    // so bUnit's synchronous teardown cannot dispose it.
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    IRenderedComponent<EscapeNestHost> Render(string inner, bool dropdownOpen = false)
    {
        return Render<EscapeNestHost>(p => p
            .Add(x => x.Inner, inner)
            .Add(x => x.DropdownOpen, dropdownOpen)
            .Add(x => x.Closes, EventCallback.Factory.Create(this, () => _closes++)));
    }

    [Fact]
    public async Task AnOpenDropdown_TakesEscapeFromItsField_AndTheRegionStays()
    {
        var cut = Render("dropdown", dropdownOpen: true);

        await cut.Find(".field").KeyDownAsync(Escape);

        Assert.False(cut.Instance.DropdownOpen);
        Assert.Equal(0, _closes);
    }

    [Theory]
    [InlineData("help")]
    [InlineData("toned-help")]
    public async Task AnOpenBubble_TakesEscape_AndTheRegionStays(string inner)
    {
        var cut = Render(inner);

        await cut.Find(".ns-help button").ClickAsync(new MouseEventArgs());
        Assert.Equal("true", cut.Find(".ns-help button").GetAttribute("aria-expanded"));

        await cut.Find(".ns-help button").KeyDownAsync(Escape);

        Assert.Equal("false", cut.Find(".ns-help button").GetAttribute("aria-expanded"));
        Assert.Equal(0, _closes);
    }

    /// <summary>Anywhere inside it while open, the detail as much as the chevron; and Escape
    /// closes it, which NsExpanderTests does not otherwise pin.</summary>
    [Theory]
    [InlineData(".ns-expander-toggle")]
    [InlineData(".working")]
    public async Task AnOpenExpander_TakesEscapeFromInsideIt_AndTheRegionStays(string from)
    {
        var cut = Render("expander");

        await cut.Find(".ns-expander-toggle").ClickAsync(new MouseEventArgs());
        Assert.Contains("ns-expander-open", cut.Find(".ns-expander").ClassName, StringComparison.Ordinal);

        await cut.Find(from).KeyDownAsync(Escape);

        Assert.DoesNotContain("ns-expander-open", cut.Find(".ns-expander").ClassName, StringComparison.Ordinal);
        Assert.Equal(0, _closes);
    }

    /// <summary>The browser reads the stop after the handler returned and before what it deferred
    /// ran, so the wrapper must still stop the key then; a close in the same dispatch drops it
    /// and the surface behind closes too.</summary>
    [Theory]
    [InlineData("help", ".ns-help button", ".ns-help")]
    [InlineData("toned-help", ".ns-help button", ".ns-help")]
    [InlineData("expander", ".ns-expander-toggle", ".ns-expander")]
    [InlineData("dropdown", ".field", ".ns-dropdown")]
    public async Task TheStopStillHolds_WhenReadAfterTheHandlerRan(string inner, string from, string wrapper)
    {
        var cut = Render(inner, dropdownOpen: true);
        if (inner != "dropdown")
        {
            await cut.Find(from).ClickAsync(new MouseEventArgs());
        }

        // Dispatched and read on the renderer's dispatcher: the deferred close is queued behind
        // the read there, where on the test's thread it may already have run.
        Task dispatch = Task.CompletedTask;
        string? stops = null;
        await cut.InvokeAsync(() =>
        {
            dispatch = cut.Find(from).KeyDownAsync(Escape);
            stops = cut.Find(wrapper).GetAttribute("blazor:onkeydown:stoppropagation");
        });
        await dispatch;

        Assert.Equal("", stops);
        Assert.Equal(0, _closes);
    }

    // nsail#4043: a lookup's open list is an open thing too, whether it holds rows or only its
    // entries, and whether the arrows reached one or not. The vendor closes the list on the
    // Escape's key UP, so the keydown the surface listens to finds the stop still standing.

    async Task<IRenderedComponent<EscapeNestHost>> OpenLookup(bool entries, bool reach, SurfaceContext? surface = null)
    {
        var cut = Render<EscapeNestHost>(p => p
            .Add(x => x.Inner, "lookup")
            .Add(x => x.LookupEntries, entries)
            .Add(x => x.Surface, surface)
            .Add(x => x.Closes, surface is null ? EventCallback.Factory.Create(this, () => _closes++) : default));

        await cut.Find("input").FocusAsync(new FocusEventArgs());

        if (entries)
        {
            await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "zzz9" });

            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-lookup-create button")));
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));
        }

        if (reach)
        {
            await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        }

        return cut;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnOpenLookupList_TakesEscape_AndOnlyTheNextOneClosesTheRegion(bool entries, bool reach)
    {
        var cut = await OpenLookup(entries, reach);

        await cut.Find("input").KeyDownAsync(Escape);

        Assert.Equal(0, _closes);

        await cut.Find("input").KeyUpAsync(Escape);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-popover-open")));
        Assert.Equal(Guid.Empty, cut.Instance.Picked);

        await cut.Find("input").KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    /// <summary>A lookup's open list inside a menu's block is the innermost thing too: its Escape
    /// leaves the menu standing, and only the next one, from the same box, closes the menu.</summary>
    [Fact]
    public async Task AnOpenLookupListInsideAMenu_TakesEscape_AndOnlyTheNextOneClosesTheMenu()
    {
        var cut = Render("menu-lookup");

        await cut.Find(".probe-face").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open input")));

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));

        await cut.Find("input").KeyDownAsync(Escape);
        await cut.Find("input").KeyUpAsync(Escape);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-list-item")));
        Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open"));

        await cut.Find("input").KeyDownAsync(Escape);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open")));
    }

    /// <summary>A Tab is not the open list's to keep: it closes the list and the menu the cursor
    /// leaves, with the one key.</summary>
    [Fact]
    public async Task AnOpenLookupListInsideAMenu_LetsTabThrough_AndTheMenuCloses()
    {
        var cut = Render("menu-lookup");

        await cut.Find(".probe-face").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-menu-popover.mud-popover-open input")));

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));

        await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Tab" });

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open")));
    }

    [Fact]
    public async Task AnOpenLookupList_OnARoutedSurface_KeepsItsClose()
    {
        var surface = SurfaceNamed(Surfaces.Dialog);
        var cut = await OpenLookup(entries: true, reach: false, surface);

        await cut.Find("input").KeyDownAsync(Escape);

        Assert.Equal(0, _closes);

        await cut.Find("input").KeyUpAsync(Escape);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-popover-open")));

        await cut.Find("input").KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    /// <summary>Inside a hosted dialog the dialog's Escape is the vendor's native listener, which
    /// no stop reaches: the open list holds it, as an open dropdown does.</summary>
    [Fact]
    public async Task AnOpenLookupList_HoldsTheHostedDialogsEscape_WhileOpen()
    {
        var holds = new EscapeHolds(() => Task.CompletedTask);
        var cut = Render<CascadingValue<EscapeHolds>>(ps => ps
            .Add(p => p.Value, holds)
            .Add(p => p.IsFixed, true)
            .AddChildContent<EscapeNestHost>(host => host
                .Add(x => x.Inner, "lookup")
                .Add(x => x.LookupEntries, true)));

        Assert.False(holds.Any);

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "zzz9" });

        cut.WaitForAssertion(() => Assert.True(holds.Any));

        await cut.Find("input").KeyDownAsync(Escape);
        await cut.Find("input").KeyUpAsync(Escape);

        cut.WaitForAssertion(() => Assert.False(holds.Any));
    }

    // nsail#4787: a lookup holding a value answers the Escape after its list closed by clearing
    // the value, so the region closes only on the Escape after that.
    static readonly Guid Gomez = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task AHeldLookup_ClearsOnTheEscapeAfterItsList_AndOnlyTheNextOneClosesTheRegion()
    {
        var cut = Render<EscapeNestHost>(p => p
            .Add(x => x.Inner, "lookup")
            .Add(x => x.Held, Gomez)
            .Add(x => x.Closes, EventCallback.Factory.Create(this, () => _closes++)));

        await cut.Find("input").FocusAsync(new FocusEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-popover-open")));

        await cut.Find("input").KeyDownAsync(Escape);
        await cut.Find("input").KeyUpAsync(Escape);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-popover-open")));
        Assert.Equal(Gomez, cut.Instance.Picked);

        await cut.Find("input").KeyDownAsync(Escape);

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, cut.Instance.Picked));
        Assert.Equal(0, _closes);

        await cut.Find("input").KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    /// <summary>The stop is read after the handler returned, so the clear waits for the next
    /// turn: cleared in the same dispatch, the span would let the Escape reach the region.</summary>
    [Fact]
    public async Task AHeldLookupsStop_StillHolds_WhenReadAfterTheHandlerRan()
    {
        var cut = Render<EscapeNestHost>(p => p
            .Add(x => x.Inner, "lookup")
            .Add(x => x.Held, Gomez)
            .Add(x => x.Closes, EventCallback.Factory.Create(this, () => _closes++)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-ns-held]")));

        Task dispatch = Task.CompletedTask;
        string? stops = null;
        await cut.InvokeAsync(() =>
        {
            dispatch = cut.Find("input").KeyDownAsync(Escape);
            stops = cut.Find(".ns-lookup-keys").GetAttribute("blazor:onkeydown:stoppropagation");
        });
        await dispatch;

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, cut.Instance.Picked));
        Assert.Equal("", stops);
        Assert.Equal(0, _closes);
    }

    /// <summary>Inside a hosted dialog the focused lookup holding a value holds the dialog's
    /// Escape too, and lets it go once the value is cleared.</summary>
    [Fact]
    public async Task AFocusedHeldLookup_HoldsTheHostedDialogsEscape_UntilItClears()
    {
        var holds = new EscapeHolds(() => Task.CompletedTask);
        var cut = Render<CascadingValue<EscapeHolds>>(ps => ps
            .Add(p => p.Value, holds)
            .Add(p => p.IsFixed, true)
            .AddChildContent<EscapeNestHost>(host => host
                .Add(x => x.Inner, "lookup")
                .Add(x => x.Held, Gomez)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-ns-held]")));
        Assert.False(holds.Any);

        await cut.Find("input").FocusInAsync(new FocusEventArgs());

        cut.WaitForAssertion(() => Assert.True(holds.Any));

        await cut.Find("input").KeyDownAsync(Escape);

        cut.WaitForAssertion(() => Assert.False(holds.Any));
    }

    [Fact]
    public async Task OnceTheInnerThingClosed_TheNextEscapeClosesTheRegion_Once()
    {
        var cut = Render("help");

        await cut.Find(".ns-help button").ClickAsync(new MouseEventArgs());
        await cut.Find(".ns-help button").KeyDownAsync(Escape);
        await cut.Find(".ns-help button").KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    /// <summary>The same two Escapes on a routed non-main surface, whose way out is its own
    /// Close() — the unsaved-changes guard's door — rather than a named delegate.</summary>
    [Fact]
    public async Task OnARoutedSurface_OnlyTheSecondEscapeReachesItsClose()
    {
        var surface = SurfaceNamed(Surfaces.Dialog);
        var cut = Render<EscapeNestHost>(p => p
            .Add(x => x.Inner, "dropdown")
            .Add(x => x.DropdownOpen, true)
            .Add(x => x.Surface, surface));

        await cut.Find(".field").KeyDownAsync(Escape);

        Assert.False(cut.Instance.DropdownOpen);
        Assert.Equal(0, _closes);

        await cut.Find(".field").KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    [Theory]
    [InlineData("dropdown", ".field")]
    [InlineData("help", ".ns-help button")]
    [InlineData("expander", ".working")]
    [InlineData("other", ".plain")]
    public async Task WithNothingOpenInside_EscapeClosesTheRegion(string inner, string from)
    {
        var cut = Render(inner);

        await cut.Find(from).KeyDownAsync(Escape);

        Assert.Equal(1, _closes);
    }

    /// <summary>The one exception: the vendor publishes no open state for a menu, so the Escape
    /// that closes a list the pointer opened still reaches the surface behind.</summary>
    [Fact]
    public async Task AMenuOpenedByThePointer_LetsItsEscapeThrough()
    {
        var cut = Render("menu");

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());
        Assert.Contains("Alpha", cut.Markup, StringComparison.Ordinal);

        await cut.Find(".mud-menu button").KeyDownAsync(Escape);

        Assert.DoesNotContain("Alpha", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(1, _closes);
    }

    /// <summary>In the companion region, which asks for it, the same menu holds the key: the list
    /// closes and the region hears only the next Escape.</summary>
    [Fact]
    public async Task InTheCompanionRegion_AMenuOpenedByThePointerTakesEscape()
    {
        var cut = Render<EscapeNestHost>(p => p
            .AddCascadingValue(NsMenu.HoldsEscapeKey, true)
            .Add(x => x.Inner, "menu")
            .Add(x => x.Closes, EventCallback.Factory.Create(this, () => _closes++)));

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());
        Assert.Contains("Alpha", cut.Markup, StringComparison.Ordinal);

        await cut.Find(".mud-menu button").KeyDownAsync(Escape);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Alpha", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(0, _closes);

        await cut.Find(".mud-menu button").KeyDownAsync(Escape);
        Assert.Equal(1, _closes);
    }

    // nsail#4601: a page's own Escape control answers only the key nothing else does, and ns.js
    // tells which from the document alone, so what it reads is pinned here: the wrapper that
    // owns the key wears its mark, and each open thing wears one while open.

    // Null is the main surface, which has no name.
    SurfaceContext SurfaceNamed(Surface? name)
    {
        return new SurfaceContext(
            name,
            Services.GetRequiredService<NavigationManager>(),
            Services.GetRequiredService<RouteTable>(),
            JSInterop.JSRuntime,
            new SurfaceHistory(),
            close: () => _closes++);
    }

    [Fact]
    public void TheCompanionsWrapper_WearsTheMark()
    {
        Assert.Single(Render("other").FindAll("[data-ns-escape]"));
    }

    [Fact]
    public void ARoutedSurfacesWrapper_WearsTheMark()
    {
        var cut = Render<EscapeNestHost>(p => p.Add(x => x.Surface, SurfaceNamed(Surfaces.Dialog)));

        Assert.Single(cut.FindAll("[data-ns-escape]"));
    }

    // On Main the wrapper answers nothing, so the key pressed in it is the page's.
    [Fact]
    public void AWrapperOnMain_WearsNoMark()
    {
        var cut = Render<EscapeNestHost>(p => p.Add(x => x.Surface, SurfaceNamed(null)));

        Assert.Empty(cut.FindAll("[data-ns-escape]"));
    }

    [Theory]
    [InlineData("help", ".ns-help button", ".mud-popover-open")]
    [InlineData("menu", ".mud-menu button", ".mud-popover-open")]
    public async Task AnOpenThing_WearsTheMarkTheLayerHoldsEscapeForWhereverTheCursorIs(string inner, string trigger, string mark)
    {
        var cut = Render(inner);

        Assert.Empty(cut.FindAll(mark));

        await cut.Find(trigger).ClickAsync(new MouseEventArgs());

        Assert.NotEmpty(cut.FindAll(mark));
    }

    // An expander hears only a key pressed inside it, so its mark holds the key around the cursor.
    [Fact]
    public async Task AnOpenExpander_WearsTheMarkTheLayerHoldsEscapeForAroundTheCursor()
    {
        var cut = Render("expander");

        Assert.Empty(cut.FindAll(".ns-expander-open"));

        await cut.Find(".ns-expander-toggle").ClickAsync(new MouseEventArgs());

        Assert.NotEmpty(cut.FindAll(".ns-expander-open"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADropdown_WearsAnOpenPopover_WhileOpen(bool open)
    {
        Assert.Equal(open, Render("dropdown", dropdownOpen: open).FindAll(".mud-popover-open").Count > 0);
    }

    [Fact]
    public async Task AnOpenLookupList_WearsAnOpenPopover()
    {
        var cut = await OpenLookup(entries: false, reach: false);

        Assert.NotEmpty(cut.FindAll(".mud-popover-open"));
    }
}
