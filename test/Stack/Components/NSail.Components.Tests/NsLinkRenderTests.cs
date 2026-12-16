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

    [Fact]
    public void AnAddressChangeThatMovesNothing_DoesNotRenderTheLink()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/optical/work-orders");

        var cut = Render<SurfaceLinkHost>(p => p
            .Add(x => x.RouteTable, new RouteTable(typeof(NsLinkRenderTests).Assembly, []))
            .Add(x => x.Href, "https://example.com/docs")
            .Add(x => x.Label, "Docs"));

        var link = cut.FindComponent<NsLink>();
        var before = link.RenderCount;

        navigation.NavigateTo("/optical/work-orders?q=a");
        navigation.NavigateTo("/optical/work-orders?q=ab");

        Assert.Equal(before, link.RenderCount);
    }
}
