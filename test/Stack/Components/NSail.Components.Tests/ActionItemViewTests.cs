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
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>An ActionItem.View is drawn in place by the presenter that chooses to, with the
/// values it adds and an End that hands the presenter back what it showed; a Stack presenter,
/// none of which draws in place, withholds the item instead of drawing a dead act.</summary>
public sealed class ActionItemViewTests : BunitContext, IAsyncLifetime
{
    const string Address = "http://localhost/probe?aside=probe%2Fcard";

    readonly RouteTable _routes = new(typeof(ActionItemViewTests).Assembly, []);

    public ActionItemViewTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(_routes);
        JSInterop.Mode = JSRuntimeMode.Loose;

        this.AddAuthorization();
    }

    // The kebab's list is a popover, and MudPopoverProvider resolves a service bUnit's
    // synchronous teardown cannot dispose (NsMenuTests carries the same note).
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

    static ActionItem Wallet()
    {
        return new ActionItem
        {
            Name = "Wallet",
            Icon = NsIcons.Print,
            Writes = false,
            View = view => builder =>
            {
                builder.OpenComponent<InPlaceProbeView>(0);
                builder.AddComponentParameter(1, nameof(InPlaceProbeView.View), view);
                builder.CloseComponent();
            },
        };
    }

    static ActionItem Paper(string name)
    {
        return new ActionItem { Name = name, Icon = NsIcons.Print, Url = $"/files/{name}.pdf", Writes = false };
    }

    IRenderedComponent<InPlaceHost> Present(IReadOnlyDictionary<string, object?>? values = null)
    {
        Navigation.NavigateTo(Address);

        return Render<InPlaceHost>(parameters => parameters
            .Add(host => host.RouteTable, _routes)
            .Add(host => host.Actions, [Wallet()])
            .Add(host => host.Values, values ?? new Dictionary<string, object?>()));
    }

    [Fact]
    public async Task ThePresenterDrawsTheViewInPlaceAndNothingNavigates()
    {
        var cut = Present();

        await cut.Find(".act-Wallet").ClickAsync(new MouseEventArgs());

        Assert.NotNull(cut.Find(".in-place .probe-done"));
        Assert.Empty(cut.FindAll(".before"));
        Assert.Equal(Address, Navigation.Uri);
        Assert.Single(Navigation.History);
    }

    [Fact]
    public async Task AValueThePresenterAddsReachesTheView()
    {
        var cut = Present(new Dictionary<string, object?> { ["amount"] = 1250.00m });

        await cut.Find(".act-Wallet").ClickAsync(new MouseEventArgs());

        Assert.Equal("1250.00", cut.Find(".probe-amount").TextContent);
    }

    [Fact]
    public async Task TheViewEndingItselfHandsThePresenterBackAndClosesNoSurface()
    {
        var cut = Present();

        await cut.Find(".act-Wallet").ClickAsync(new MouseEventArgs());
        await cut.Find(".probe-done").ClickAsync(new MouseEventArgs());

        Assert.Equal(1, cut.Instance.Ends);
        Assert.Equal(0, cut.Instance.Closes);
        Assert.NotNull(cut.Find(".before .act-Wallet"));
        Assert.Empty(cut.FindAll(".in-place"));
        Assert.Equal(Address, Navigation.Uri);
    }

    [Fact]
    public void TheToolbarRowDrawsNoActForAView()
    {
        var cut = Render<NsActionToolbar>(parameters => parameters
            .Add(toolbar => toolbar.Actions, [Wallet()])
            .Add(toolbar => toolbar.Door, Wallet()));

        Assert.Empty(cut.FindAll("a, button"));
    }

    // Withheld before the cap: three addresses and a view are three verbs, so no kebab opens on
    // a row that would hold nothing.
    [Fact]
    public void TheToolbarCountsNoViewAgainstItsCap()
    {
        var cut = Render<ToolbarHost>(parameters => parameters.Add(host => host.Actions, [Paper("Receipt"), Paper("Invoice"), Paper("Ticket"), Wallet()]));

        Assert.Empty(cut.FindAll(".mud-menu"));
        Assert.Equal(3, cut.FindAll("a[target='_blank']").Count);
    }

    [Fact]
    public async Task TheKebabDrawsNoRowForAView()
    {
        var cut = Render<ToolbarHost>(parameters => parameters.Add(host => host.Actions, [Paper("Receipt"), Paper("Invoice"), Paper("Ticket"), Paper("Label"), Wallet()]));

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());

        Assert.Single(cut.FindAll(".mud-menu-item"));
        Assert.DoesNotContain(cut.FindAll(".mud-menu-item"), row => row.TextContent.Contains("Wallet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMenuRowDrawsNothingForAView()
    {
        var cut = Render<MenuHost>(parameters => parameters.Add(host => host.Extra, Wallet()));

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());

        Assert.DoesNotContain(cut.FindAll(".mud-menu-item"), row => row.TextContent.Contains("Wallet", StringComparison.Ordinal));
    }

    [Fact]
    public void NsActionDrawsNothingForAView()
    {
        var cut = Render<ActionRunHost>(parameters => parameters.Add(host => host.Action, Wallet()));

        Assert.Empty(cut.FindAll("button"));
    }
}
