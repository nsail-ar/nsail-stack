// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A lookup that asks for it hands its create page the text its box shows when the create
/// entry is taken: never the term of an older search, never the reading of the row it holds. Every
/// route here is the one the entry navigated to, by the click or by Enter.</summary>
public sealed class NsLookupCreateTextTests : BunitContext, IAsyncLifetime
{
    static readonly SelectRef Held = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Taller Norte");

    // Longer than any test: a search asked under it is still out when the entry is taken.
    static readonly TimeSpan Unanswered = TimeSpan.FromMinutes(10);

    readonly SelectStore _store = new();

    public NsLookupCreateTextTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddMessaging();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton<IStringSource>(new FixedStrings(new Dictionary<string, string>
        {
            [new MetadataProvider().KeyFor(typeof(SelectRef))] = "Talleres",
            ["Common.CreateNew"] = "Crear {0}…",
        }));
        Services.AddSingleton<StringCatalog>();
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(_store);

        // The route table AddRouteTable builds is the test host's, which carries none of the
        // fixture routes the create href is resolved from (NsLookupAdoptionTests' own note).
        Services.AddSingleton(new RouteTable(typeof(SelectCreatePage).Assembly, []));

        AddAuthorization().SetAuthorized("probe");
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only, so bUnit's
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

    // Where the entry took the person: the create page's own route, off the surface it opened in.
    string Route
    {
        get
        {
            var route = SurfaceQuery.GetRoute(Navigation, Surfaces.Aside);

            Assert.NotNull(route);
            Assert.Equal("workshop", SurfaceQuery.GetValue<string>(SurfaceQuery.RouteQuery(route), "Kind"));
            Assert.NotNull(SurfaceQuery.GetValue<string>(SurfaceQuery.RouteQuery(route), MessageHeaders.Source));

            return route;
        }
    }

    string? Carried => SurfaceQuery.GetValue<string>(SurfaceQuery.RouteQuery(Route), "Name");

    async Task<IRenderedComponent<TypedCreateHost>> Open(bool asks = true, bool holding = false)
    {
        Navigation.NavigateTo("/probe");

        if (holding)
        {
            _store.Add(Held);
        }

        var cut = Render<TypedCreateHost>(p => p
            .Add(x => x.Asks, asks)
            .Add(x => x.Held, holding ? Held.Id : null));

        if (holding)
        {
            cut.WaitForAssertion(() => Assert.Equal(Held.DisplayName, cut.Find("input").GetAttribute("value")));
        }

        await Focus(cut);

        return cut;
    }

    static async Task Focus(IRenderedComponent<TypedCreateHost> cut)
    {
        await cut.InvokeAsync(() => cut.Find("input").FocusInAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        cut.WaitForElement(".ns-lookup-create a");
    }

    static Task Type(IRenderedComponent<TypedCreateHost> cut, string text)
    {
        return cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = text }));
    }

    // Typed and asked: the search for the text is out, or answered where the store answers.
    async Task Search(IRenderedComponent<TypedCreateHost> cut, string text)
    {
        var before = _store.Searches;

        await Type(cut, text);

        cut.WaitForAssertion(() => Assert.Equal(before + 1, _store.Searches));
    }

    // The quoted term is drawn only once its search has answered, with no rows.
    static void Answered(IRenderedComponent<TypedCreateHost> cut)
    {
        cut.WaitForElement(".ns-lookup-none");
    }

    // One dispatcher turn from the first key to the last: a debounced search beginning between the
    // arrow and the Enter would take the arrow's place off the entry.
    static Task Take(IRenderedComponent<TypedCreateHost> cut, bool byEnter)
    {
        return cut.InvokeAsync(() => TakeNow(cut, byEnter));
    }

    static void TakeNow(IRenderedComponent<TypedCreateHost> cut, bool byEnter)
    {
        if (!byEnter)
        {
            cut.Find(".ns-lookup-create a").Click();

            return;
        }

        for (var i = 0; i < 4 && cut.FindAll(".ns-lookup-create-active").Count == 0; i++)
        {
            cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        }

        Assert.Single(cut.FindAll(".ns-lookup-create-active"));

        cut.Find("input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTypedTextArrivesWhole(bool byEnter)
    {
        var cut = await Open();

        await Search(cut, "Armando Paredes");
        Answered(cut);

        await Take(cut, byEnter);

        Assert.Equal("Armando Paredes", Carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABoxEmptiedByKeyboardCarriesNoText(bool byEnter)
    {
        var cut = await Open();

        await Search(cut, "Armando");
        Answered(cut);

        await Type(cut, string.Empty);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-lookup-none")));

        await Take(cut, byEnter);

        Assert.Null(Carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABoxEmptiedByTheClearCarriesNoText(bool byEnter)
    {
        var cut = await Open(holding: true);

        await Search(cut, "Armando");
        Answered(cut);

        await cut.InvokeAsync(() => cut.Find(".mud-input-clear-button").ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-input-clear-button")));

        await Focus(cut);
        await Take(cut, byEnter);

        Assert.Null(Carried);
    }

    // Opening a lookup that holds a row searches for that row's own reading.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReadingOfTheHeldRowIsNoTypedText(bool byEnter)
    {
        var cut = await Open(holding: true);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-list-item")));
        Assert.Equal(1, _store.Searches);

        await Take(cut, byEnter);

        Assert.Null(Carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIsTypedOverTheHeldReadingIsCarried(bool byEnter)
    {
        var cut = await Open(holding: true);

        await Search(cut, "Taller Nuevo");
        Answered(cut);

        await Take(cut, byEnter);

        Assert.Equal("Taller Nuevo", Carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASearchStillOutDoesNotLeaveThePreviousTerm(bool byEnter)
    {
        var cut = await Open();

        await Search(cut, "Arm");
        Answered(cut);

        _store.Latency = Unanswered;

        await Search(cut, "Armando Paredes");
        await Take(cut, byEnter);

        Assert.Equal("Armando Paredes", Carried);
    }

    // One dispatcher turn from the last key typed to the entry taken, so the vendor's interval
    // cannot end between them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASearchNotYetAskedDoesNotLeaveThePreviousTerm(bool byEnter)
    {
        var cut = await Open();

        await Search(cut, "Arm");
        Answered(cut);

        var before = _store.Searches;
        var asked = -1;

        await cut.InvokeAsync(() =>
        {
            cut.Find("input").Input(new ChangeEventArgs { Value = "Armando Paredes" });
            TakeNow(cut, byEnter);

            asked = _store.Searches;
        });

        Assert.Equal(before, asked);
        Assert.Equal("Armando Paredes", Carried);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALookupThatDoesNotAskOpensItsPlainRoute(bool byEnter)
    {
        var cut = await Open(asks: false);

        await Search(cut, "Armando Paredes");
        Answered(cut);

        await Take(cut, byEnter);

        Assert.Equal(["Kind", MessageHeaders.Source], SurfaceQuery.Parse(SurfaceQuery.RouteQuery(Route)).Keys);
    }

    [Fact]
    public async Task ABlankTextIsNoText()
    {
        var cut = await Open();

        await Type(cut, "   ");
        await Take(cut, byEnter: false);

        Assert.Null(Carried);
    }
}
