// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#5758: the tab names the screen — the header's title and the brand's name —
/// without the page writing a tag, and a page's own PageTitle still wins.</summary>
public sealed class DocumentTitleTests : BunitContext
{
    public DocumentTitleTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.PageNotFound"] = "Esta página no existe.",
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(new CapturingMediator());
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(HomeTestPage).Assembly, []));
        Services.AddSingleton<IBrandProvider>(new StaticBrandProvider(new Brand { Name = "Óptica NSail" }));
        AddAuthorization().SetAuthorized("probe");
    }

    string DocumentTitle(IRenderedComponent<DocumentTitleHost> cut)
    {
        cut.WaitForAssertion(() => Assert.Contains("NSail", cut.Find("title").TextContent));

        return cut.Find("title").TextContent;
    }

    [Fact]
    public void TheHeadersTitle_ReachesTheDocumentTitleWithTheBrand()
    {
        var cut = Render<DocumentTitleHost>(p => p.Add(x => x.Title, "Clientes"));

        Assert.Equal("Clientes · Óptica NSail", DocumentTitle(cut));
    }

    [Theory]
    [InlineData("Clientes")]
    [InlineData("Trabajos")]
    public void EachScreen_ReadsItsOwnTitle(string title)
    {
        var cut = Render<DocumentTitleHost>(p => p.Add(x => x.Title, title));

        Assert.Equal($"{title} · Óptica NSail", DocumentTitle(cut));
    }

    [Fact]
    public void APagesOwnPageTitle_Wins()
    {
        var cut = Render<DocumentTitleHost>(p => p
            .Add(x => x.Title, (string?)null)
            .Add(x => x.OwnTitle, "Venta N° 50 · Óptica NSail"));

        cut.WaitForAssertion(() => Assert.Equal("Venta N° 50 · Óptica NSail", cut.Find("title").TextContent));
    }

    [Fact]
    public void TheNotFoundFace_CarriesATitleWithTheBrand()
    {
        var cut = Render<NsPageNotFound>();
        var head = Render<Microsoft.AspNetCore.Components.Web.HeadOutlet>();

        head.WaitForAssertion(() => Assert.Equal("Esta página no existe. · Óptica NSail", head.Find("title").TextContent));
    }
}
