// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>The frame's fourth region (nsail#2420): an agent that stays on screen while the
/// person works, which is why it is a region of the layout and not a surface. Nothing routes
/// here — so what is pinned is that a navigation on main leaves it standing with its content's
/// own state intact, that the service is the one way it opens and closes, and that the way out a
/// full-screen region owes is on screen.
///
/// <para>Calque of LayoutPersistenceTests' tree (NsRouter + a layout + two plain sibling pages),
/// because the claim is about the main route changing UNDER the region.</para></summary>
public sealed class CompanionRegionTests : BunitContext, IAsyncLifetime
{
    const string Key = "ns.companion.open";

    readonly FakeDeviceStorage _storage = new();

    public CompanionRegionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Before AddComponentServices, whose own registration of the seam is a TryAdd: the
        // browser store is this test's dictionary, while everything else the tree asks of JS
        // (the vendor's) keeps answering through bUnit's loose runtime.
        Services.AddScoped(_ => new DeviceMemory(_storage));

        Services.AddComponentServices();
        Services.AddMessaging();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();

        // The X is the house's wordless inline button, which wraps itself in the vendor's
        // tooltip — a popover, and no provider stands in a layout fixture.
        Services.AddMudServices(mud => mud.PopoverOptions.CheckForPopoverProvider = false);

        // NsPage resolves its RouteTable from DI, and the one AddRouteTable builds is the
        // entry assembly's — a test host's, which carries none of these fixtures' routes.
        Services.AddSingleton(new RouteTable(typeof(ProbePage).Assembly, []));

        Services.AddSingleton<IRouteGate, FakeRouteGate>();

        AddAuthorization().SetAuthorized("probe");
    }

    // The tooltip above resolves a MudBlazor service that is IAsyncDisposable-only, so bUnit's
    // synchronous teardown cannot dispose it (NsLookupCreateEntryTests' own note).
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    BunitNavigationManager Navigation
    {
        get { return (BunitNavigationManager)Services.GetRequiredService<NavigationManager>(); }
    }

    Companion Region
    {
        get { return Services.GetRequiredService<Companion>(); }
    }

    IRenderedComponent<NsRouter> RenderApp()
    {
        Navigation.NavigateTo("/probe");

        return Render<NsRouter>(p => p
            .Add(x => x.AppAssembly, typeof(ProbePage).Assembly)
            .Add(x => x.AdditionalAssemblies, [])
            .Add(x => x.DefaultLayout, typeof(CompanionLayout)));
    }

    /// <summary>A region nobody asked for draws nothing — and costs its content's own reads
    /// nowhere, the slot not being rendered at all.</summary>
    [Fact]
    public void TheRegionStandsClosedUntilSomethingOpensIt()
    {
        var app = RenderApp();

        Assert.Empty(app.FindAll(".ns-companion"));
        Assert.Empty(app.FindAll(".probe-companion"));
    }

    /// <summary>The service is the one way in and out: no link targets the region, and nothing
    /// in the URL says whether it stands open.</summary>
    [Fact]
    public async Task TheToggleOpensItAndClosesItAgain()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Toggle);

        Assert.Single(app.FindAll(".ns-companion"));
        Assert.Single(app.FindAll(".probe-companion"));

        await app.InvokeAsync(Region.Toggle);

        Assert.Empty(app.FindAll(".ns-companion"));
    }

    /// <summary>The claim the whole region exists for: the page under it changes and the agent
    /// standing beside it is the same component, with what it had said still said. A surface
    /// would have been rebuilt from its route — this one is not addressed by one.</summary>
    [Fact]
    public async Task ANavigationOnMainLeavesTheRegionStandingWithItsContentsStateIntact()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        var before = app.FindComponent<CompanionProbe>().Instance;

        app.Find(".probe-said").Click();
        app.Find(".probe-said").Click();

        Assert.Equal("2", app.Find(".probe-count").TextContent);

        // Sibling ("probe/other"), not an aside: the main route itself changes, which is the
        // navigation a region in the layout has to survive.
        Navigation.NavigateTo("/probe/other");

        Assert.Equal("other", app.Find("p").TextContent);
        Assert.Single(app.FindAll(".ns-companion"));
        Assert.Same(before, app.FindComponent<CompanionProbe>().Instance);
        Assert.Equal("2", app.Find(".probe-count").TextContent);
    }

    /// <summary>The open-with-text seam, which is what the menu's no-match entry carries in: the
    /// words reach the content, and a close takes them back — they are one door's handover, not a
    /// field of the region's.</summary>
    [Fact]
    public async Task ADoorMayOpenItCarryingWhatWasTyped()
    {
        var app = RenderApp();

        await app.InvokeAsync(() => Region.Open("lentes de contacto"));

        Assert.Equal("lentes de contacto", app.Find(".probe-text").TextContent);

        await app.InvokeAsync(Region.Close);
        await app.InvokeAsync(Region.Open);

        Assert.Equal(string.Empty, app.Find(".probe-text").TextContent);
    }

    /// <summary>Remembered per browser, so a person who works with the agent open finds it open
    /// on the next load. JS interop cannot run while a page prerenders, so the recall is the
    /// layout's first interactive render.</summary>
    [Fact]
    public void AStoredAnswerOpensTheRegionOnTheFirstRender()
    {
        _storage.Write(Key, "true");

        var app = RenderApp();

        app.WaitForAssertion(() => Assert.Single(app.FindAll(".probe-companion")));
        Assert.True(Region.IsOpen);
    }

    /// <summary>The other end of the same memory: the answer is written as it moves, under the
    /// frame's own key.</summary>
    [Fact]
    public async Task OpeningItIsWhatGetsRemembered()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        app.WaitForAssertion(() => Assert.Equal("true", _storage.Items[Key]));

        await app.InvokeAsync(Region.Close);

        app.WaitForAssertion(() => Assert.Equal("false", _storage.Items[Key]));
    }

    /// <summary>Vigía, PR #93 vuelta 2, finding 1: the recall's own open must never steal focus
    /// from a page arrival focus already settled — only a door's own act earns that. Docked
    /// (Md and up), the content stays on screen beside the region, so a silent recall leaves
    /// focus where arrival focus put it.</summary>
    [Fact]
    public void ARecallThatOpensItAboveTheDrawerBreakpointDoesNotTakeFocus()
    {
        _storage.Write(Key, "true");
        Services.AddScoped<IBrowserViewportService>(_ => new FixedBreakpointViewportService(Breakpoint.Lg));

        var app = RenderApp();

        app.WaitForAssertion(() => Assert.Single(app.FindAll(".ns-companion")));
        Assert.False(app.FindComponent<NsCloseOnEscape>().Instance.Focuses);
    }

    /// <summary>The other half of the same finding: below the drawer's breakpoint the region IS
    /// the screen, so the same silent recall owes it focus — there is nothing on screen for a
    /// person to have reached for instead.</summary>
    [Fact]
    public void ARecallThatOpensItBelowTheDrawerBreakpointStillTakesFocus()
    {
        _storage.Write(Key, "true");
        Services.AddScoped<IBrowserViewportService>(_ => new FixedBreakpointViewportService(Breakpoint.Sm));

        var app = RenderApp();

        app.WaitForAssertion(() => Assert.Single(app.FindAll(".ns-companion")));
        Assert.True(app.FindComponent<NsCloseOnEscape>().Instance.Focuses);
    }

    /// <summary>A door's own Toggle/Open always takes focus, docked or not — it is what the
    /// recall-only exception above carves itself out of.</summary>
    [Fact]
    public async Task ADoorsOwnOpenAlwaysTakesFocus()
    {
        Services.AddScoped<IBrowserViewportService>(_ => new FixedBreakpointViewportService(Breakpoint.Lg));

        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        Assert.True(app.FindComponent<NsCloseOnEscape>().Instance.Focuses);
    }

    /// <summary>Vigía, PR #93 vuelta 2, finding 2a: a door's text handover while the recall is
    /// still in flight must survive it — the recall's own (textless) Open() used to run anyway
    /// once it resolved, open on an already-open region being the one case Set() does not
    /// early-out of, and wiping what the person had just typed.</summary>
    [Fact]
    public async Task ADoorsTextHandoverWhileAnOlderOpenRecallIsInFlightSurvivesIt()
    {
        _storage.Write(Key, "true");

        var deferred = new DeferredRecallStorage(_storage);
        Services.AddScoped(_ => new DeviceMemory(deferred));

        var app = RenderApp();

        await app.InvokeAsync(() => Region.Open("lentes de contacto"));

        deferred.Gate.SetResult();

        app.WaitForAssertion(() => Assert.Equal("lentes de contacto", Region.Text));
    }

    /// <summary>Vigía, PR #93 vuelta 2, finding 2b: a door acting while the recall is in flight
    /// also owns what gets remembered from then on — the recall used to overwrite _remembered
    /// with the stale value it read before the door's own write, leaving the next Close() believe
    /// nothing moved and skip writing "false" to storage.</summary>
    [Fact]
    public async Task ADoorsOpenWhileAnOlderRecallIsInFlightKeepsWhatGetsRemembered()
    {
        var deferred = new DeferredRecallStorage(_storage);
        Services.AddScoped(_ => new DeviceMemory(deferred));

        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        deferred.Gate.SetResult();

        app.WaitForAssertion(() => Assert.Equal("true", _storage.Items[Key]));

        await app.InvokeAsync(Region.Close);

        app.WaitForAssertion(() => Assert.Equal("false", _storage.Items[Key]));
    }

    /// <summary>A browser that cannot be read answers "closed", which is the region's own
    /// default: a machine with no memory behaves exactly like one that was never written to.</summary>
    [Fact]
    public void ABrowserThatRefusesStorageLeavesItClosed()
    {
        _storage.Write(Key, "true");
        _storage.Refusal = new Microsoft.JSInterop.JSException("storage is disabled");

        var app = RenderApp();

        Assert.Empty(app.FindAll(".ns-companion"));
        Assert.False(Region.IsOpen);
    }

    /// <summary>Escape is the way back from a region that is the whole screen, through the same
    /// wrapper the aside takes it from — which closes what it is NAMED here, the surface around
    /// this one being the main one.</summary>
    [Fact]
    public async Task EscapeClosesIt()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        await app.Find(".ns-companion").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(app.FindAll(".ns-companion"));
        Assert.False(Region.IsOpen);
    }

    void Docks(Breakpoint breakpoint)
    {
        Services.AddScoped<IBrowserViewportService>(_ => new FixedBreakpointViewportService(breakpoint));
    }

    /// <summary>The second size is the same region: what reads it is told, and its content is the
    /// same component with what it held, both ways.</summary>
    [Fact]
    public async Task ItsContentAsksForTheWholeWindowAndForTheWayBack_AndStaysTheSame()
    {
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);

        var before = app.FindComponent<CompanionProbe>().Instance;
        app.Find(".probe-said").Click();

        var told = new List<bool>();
        Region.Changed += () => told.Add(Region.FillsScreen);

        await app.InvokeAsync(Region.Fill);
        Assert.Single(app.FindAll(".ns-companion.ns-companion-filled"));
        Assert.Same(before, app.FindComponent<CompanionProbe>().Instance);
        Assert.Equal("1", app.Find(".probe-count").TextContent);

        await app.InvokeAsync(Region.Dock);
        Assert.Empty(app.FindAll(".ns-companion-filled"));
        Assert.True(Region.IsOpen);
        Assert.Same(before, app.FindComponent<CompanionProbe>().Instance);
        Assert.Equal("1", app.Find(".probe-count").TextContent);

        await app.InvokeAsync(Region.Dock);
        Assert.Equal([true, false], told);
    }

    [Fact]
    public async Task AClosedRegionHasNoSizeToAskFor()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Fill);

        Assert.False(Region.FillsScreen);
        Assert.Empty(app.FindAll(".ns-companion"));
    }

    /// <summary>The size is never remembered: a region closed while it covered the window opens at
    /// the side, and what storage holds is open or closed alone.</summary>
    [Fact]
    public async Task ClosedWhileItFillsTheScreen_ItOpensAtTheSide()
    {
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);
        await app.InvokeAsync(Region.Fill);
        await app.InvokeAsync(Region.Close);
        await app.InvokeAsync(Region.Open);

        Assert.False(Region.FillsScreen);
        Assert.Empty(app.FindAll(".ns-companion-filled"));
        app.WaitForAssertion(() => Assert.Equal([new(Key, "true")], _storage.Items));
    }

    /// <summary>A door's words reach the content in either size and leave the size alone; a change
    /// of size hands over nothing again.</summary>
    [Fact]
    public async Task ADoorsWordsReachItWhileItFillsTheScreen_AndOnlyOnce()
    {
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);
        await app.InvokeAsync(Region.Fill);

        await app.InvokeAsync(() => Region.Open("lentes de contacto"));
        Assert.True(Region.FillsScreen);
        Assert.Equal("lentes de contacto", app.Find(".probe-text").TextContent);

        var handed = new List<string?>();
        Region.Changed += () => handed.Add(Region.Text);

        await app.InvokeAsync(Region.Dock);
        Assert.Equal([null], handed);
    }

    /// <summary>Filling the screen, Escape is the way back to the side, and the next one closes.</summary>
    [Fact]
    public async Task FillingTheScreen_EscapeReturnsItToTheSide_AndASecondOneClosesIt()
    {
        Docks(Breakpoint.Lg);
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);
        await app.InvokeAsync(Region.Fill);

        await app.Find(".ns-companion").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        Assert.True(Region.IsOpen);
        Assert.False(Region.FillsScreen);

        await app.Find(".ns-companion").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        Assert.False(Region.IsOpen);
    }

    /// <summary>In a window narrowed past the breakpoint there is no side to go back to.</summary>
    [Fact]
    public async Task FillingTheScreenBelowTheBreakpoint_EscapeClosesIt()
    {
        Docks(Breakpoint.Xs);
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);
        await app.InvokeAsync(Region.Fill);

        await app.Find(".ns-companion").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.False(Region.IsOpen);
    }

    /// <summary>Any change of the address shows the screen it leads to: another page, or a write on
    /// the query of the same one.</summary>
    [Theory]
    [InlineData("/probe/other")]
    [InlineData("/probe?filter=on")]
    [InlineData("/probe?aside=probe%2Fother")]
    public async Task ANavigation_ReturnsItToTheSide_Open(string address)
    {
        var app = RenderApp();
        await app.InvokeAsync(Region.Open);
        await app.InvokeAsync(Region.Fill);

        await app.InvokeAsync(() => Navigation.NavigateTo(address));

        Assert.True(Region.IsOpen);
        Assert.False(Region.FillsScreen);
        Assert.Empty(app.FindAll(".ns-companion-filled"));
        Assert.Single(app.FindAll(".ns-companion"));
    }

    /// <summary>And the X beside it, drawn below the drawer's own breakpoint and nowhere else:
    /// docked, the page was never covered and the door that opened the region is still on
    /// screen. The gate is the WINDOW's width, the same edge the nav drawer docks on.</summary>
    [Fact]
    public async Task TheWayOutIsDrawnWhereTheRegionIsTheWholeScreen()
    {
        var app = RenderApp();

        await app.InvokeAsync(Region.Open);

        var exit = app.Find(".ns-companion-exit");

        Assert.Contains("d-flex", exit.ClassName);
        Assert.Contains("d-md-none", exit.ClassName);

        exit.QuerySelector("button")!.Click();

        Assert.False(Region.IsOpen);
    }

    /// <summary>The region's geometry is a promise CSS keeps and bUnit paints nothing, so it is
    /// read off the file the app ships (AccentInkTests' own idiom). Docked it is a flex item of a
    /// declared width — IN FLOW, which is what narrows the content instead of covering it — and
    /// below the nav's own breakpoint it is the whole viewport.</summary>
    [Fact]
    public void DockedItNarrowsTheContentAndOnAPhoneItFillsTheScreen()
    {
        var css = HouseStylesheet.Read();

        Assert.Contains(
            ".ns-companion {\n    flex: 0 0 var(--ns-companion-width);",
            css,
            StringComparison.Ordinal);

        Assert.Contains(
            "@media (max-width: 959.98px) {\n    .ns-companion {\n        position: fixed;\n        inset: 0;",
            css,
            StringComparison.Ordinal);
    }

    /// <summary>And the aside keeps opening over the content, to the companion's left: it is a
    /// fixed overlay pinned to the right edge, so a region in flow cannot push it — the offset is
    /// stated, for the band of widths where the two stand on screen together.</summary>
    [Fact]
    public void TheAsideOpensToTheCompanionsLeft()
    {
        var css = HouseStylesheet.Read();

        Assert.Contains(
            ".mud-layout:has(.ns-companion) .ns-drawer.mud-drawer.mud-drawer-pos-right.mud-drawer--open {\n        right: var(--ns-companion-width);",
            css,
            StringComparison.Ordinal);
    }

    /// <summary>The region starts level with the page it accompanies, which means it reserves the
    /// app bar's height in exactly the widths the content does and no other. Two ways a bar is
    /// absent and both drop the reservation from BOTH boxes: a layout that mounts no Header
    /// (ns-no-appbar, at every width) and one that mounts a bar withdrawing itself from md up
    /// (the bar's own width gate) — the second is the one a region beside the content can be
    /// left out of, and a 64px step between the agent and the page is how that reads.</summary>
    [Fact]
    public void ItReservesTheAppBarsHeightOnlyWhereTheContentDoes()
    {
        var css = HouseStylesheet.Read();

        Assert.Contains(
            "@media (min-width: 960px) {\n    .mud-appbar.d-md-none ~ .mud-main-content,\n    .mud-appbar.d-md-none ~ .ns-companion {\n        padding-top: 0;",
            css,
            StringComparison.Ordinal);

        Assert.Contains(
            ".ns-companion.ns-no-appbar {\n    padding-top: 0;",
            css,
            StringComparison.Ordinal);
    }

    /// <summary>Opens the race the recall's real interop round trip leaves for a door to land
    /// in: nsapp.recall reads storage AT ONCE, same as the real browser's GET already answered
    /// over the wire, but only RETURNS once the test's own gate releases it — a door's write
    /// in between is one this call's own answer was already decided before.</summary>
    sealed class DeferredRecallStorage(FakeDeviceStorage inner) : IJSRuntime
    {
        public TaskCompletionSource Gate { get; } = new();

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier != "nsapp.recall")
            {
                return await inner.InvokeAsync<TValue>(identifier, args);
            }

            var read = await inner.InvokeAsync<TValue>(identifier, args);

            await Gate.Task;

            return read;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            return InvokeAsync<TValue>(identifier, args);
        }
    }
}
