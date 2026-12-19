// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#5758, through the real router: the default surface outlives navigation, so the
/// tab must follow the page the route resolved and not the first one the tab opened.</summary>
public sealed class DocumentTitleNavigationTests : BunitContext
{
    public DocumentTitleNavigationTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddMessaging();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();

        var metadata = new MetadataProvider();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            [metadata.KeyFor(typeof(ProbePage), "Title")] = "Clientes",
            [metadata.KeyFor(typeof(ProbeOtherPage), "Title")] = "Trabajos",
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton(metadata);
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(ProbePage).Assembly, []));
        Services.AddSingleton<IRouteGate, FakeRouteGate>();
        Services.AddSingleton<IBrandProvider>(new StaticBrandProvider(new Brand { Name = "Óptica NSail" }));
        AddAuthorization().SetAuthorized("probe");
    }

    [Fact]
    public void NavigatingToAnotherPage_RetitlesTheTab()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/probe");

        var head = Render<HeadOutlet>();
        Render<NsRouter>(p => p
            .Add(x => x.AppAssembly, typeof(ProbePage).Assembly)
            .Add(x => x.AdditionalAssemblies, [])
            .Add(x => x.DefaultLayout, typeof(ProbeLayout)));

        head.WaitForAssertion(() => Assert.Equal("Clientes · Óptica NSail", head.Find("title").TextContent));

        navigation.NavigateTo("/probe/other");

        head.WaitForAssertion(() => Assert.Equal("Trabajos · Óptica NSail", head.Find("title").TextContent));
    }

    sealed class UnknownBrandProvider : IBrandProvider
    {
        public Task<Brand?> GetBrand(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Brand?>(null);
        }
    }

    [Fact]
    public void AnUnknownBrand_TheRoutersProductNameTakesItsSlot()
    {
        Services.AddSingleton<IBrandProvider, UnknownBrandProvider>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/probe");

        var head = Render<HeadOutlet>();
        Render<NsRouter>(p => p
            .Add(x => x.AppAssembly, typeof(ProbePage).Assembly)
            .Add(x => x.AdditionalAssemblies, [])
            .Add(x => x.DefaultLayout, typeof(ProbeLayout))
            .Add(x => x.ProductName, "Optical"));

        head.WaitForAssertion(() => Assert.Equal("Clientes · Optical", head.Find("title").TextContent));
    }
}
