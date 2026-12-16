// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>An address change that leaves a link's href and interception where they were costs
/// that link no render: a query write (an aside, a filter, a tab) must not redraw every link.</summary>
public sealed class NsLinkRenderTests : BunitContext
{
    public NsLinkRenderTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
    }

    NavigationManager Navigation
    {
        get { return Services.GetRequiredService<NavigationManager>(); }
    }

    IRenderedComponent<NsLink> RenderLink(string href, Surface? target)
    {
        Navigation.NavigateTo("/optical/work-orders");

        return Render<SurfaceLinkHost>(p => p
            .Add(x => x.RouteTable, new RouteTable(typeof(NsLinkRenderTests).Assembly, []))
            .Add(x => x.Href, href)
            .Add(x => x.Target, target)
            .Add(x => x.Label, "Docs"))
            .FindComponent<NsLink>();
    }

    // The render is posted to the renderer's dispatcher: an absence is read only after it has
    // had its turn, or the assertion would pass against a link that does render.
    async Task Navigate(IRenderedComponent<NsLink> link, string address)
    {
        await link.InvokeAsync(() => Navigation.NavigateTo(address));
        await link.InvokeAsync(() => { });
        await link.InvokeAsync(() => { });
    }

    [Fact]
    public async Task AnAddressChangeThatMovesNothing_DoesNotRenderTheLink()
    {
        var link = RenderLink("/optical/orders", null);
        var before = link.RenderCount;

        await Navigate(link, "/optical/work-orders?q=a");
        await Navigate(link, "/optical/work-orders?q=ab");

        Assert.Equal(before, link.RenderCount);
    }

    [Fact]
    public async Task AnAddressChangeThatMovesTheHref_RendersTheLink()
    {
        var link = RenderLink("/optical/orders", Surfaces.Aside);
        var before = link.RenderCount;

        await Navigate(link, "/optical/work-orders?q=a");

        Assert.True(link.RenderCount > before);
        Assert.Contains("q=a", link.Find("a").GetAttribute("href"), StringComparison.Ordinal);
    }
}
