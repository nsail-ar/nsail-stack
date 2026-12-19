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
    public void ANamedBrand_KeepsItsPlaceOverTheProductsName()
    {
        var cut = Render<DocumentTitleHost>(p => p
            .Add(x => x.Title, "Clientes")
            .Add(x => x.ProductName, "Optical"));

        Assert.Equal("Clientes · Óptica NSail", DocumentTitle(cut));
    }

    [Fact]
    public void TheNotFoundFace_CarriesATitleWithTheBrand()
    {
        var cut = Render<NsPageNotFound>();
        var head = Render<Microsoft.AspNetCore.Components.Web.HeadOutlet>();

        head.WaitForAssertion(() => Assert.Equal("Esta página no existe. · Óptica NSail", head.Find("title").TextContent));
    }
}

/// <summary>nsail#5758: a face outside any surface asks the brand once the authentication
/// state settles — a per-organization provider answers null until then.</summary>
public sealed class DocumentTitleLateBrandTests : BunitContext
{
    sealed class ArmedBrandProvider(TaskCompletionSource armed) : IBrandProvider
    {
        public Task<Brand?> GetBrand(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Brand?>(armed.Task.IsCompleted ? new Brand { Name = "Óptica NSail" } : null);
        }
    }

    [Fact]
    public void TheNotFoundFace_WaitsForTheSessionBeforeAskingTheBrand()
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

        var armed = new TaskCompletionSource();
        var state = new TaskCompletionSource<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>();
        Services.AddSingleton<IBrandProvider>(new ArmedBrandProvider(armed));

        var head = Render<Microsoft.AspNetCore.Components.Web.HeadOutlet>();
        Render<Microsoft.AspNetCore.Components.CascadingValue<Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>>>(p => p
            .Add(x => x.Value, state.Task)
            .AddChildContent<NsPageNotFound>());

        armed.SetResult();
        state.SetResult(new(new System.Security.Claims.ClaimsPrincipal()));

        head.WaitForAssertion(() => Assert.Equal("Esta página no existe. · Óptica NSail", head.Find("title").TextContent));
    }
}

/// <summary>nsail#6188: while the brand has no name (a visitor with no session, an organization
/// that named none) the product's name takes the brand's slot, and only in the tab's text.</summary>
public sealed class DocumentTitleProductNameTests : BunitContext
{
    void Arrange(Brand? brand)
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
        Services.AddSingleton<IBrandProvider>(new UnknownBrandProvider(brand));
        AddAuthorization();
    }

    sealed class UnknownBrandProvider(Brand? brand) : IBrandProvider
    {
        public Task<Brand?> GetBrand(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(brand);
        }
    }

    [Fact]
    public void AnUnknownBrand_LeavesItsSlotToTheProductsName()
    {
        Arrange(null);

        var cut = Render<DocumentTitleHost>(p => p
            .Add(x => x.Title, "Iniciar Sesión")
            .Add(x => x.ProductName, "Optical"));

        cut.WaitForAssertion(() => Assert.Equal("Iniciar Sesión · Optical", cut.Find("title").TextContent));
    }

    [Fact]
    public void ABrandWithNoName_LeavesItsSlotToTheProductsName()
    {
        Arrange(new Brand { Name = "" });

        var cut = Render<DocumentTitleHost>(p => p
            .Add(x => x.Title, "Clientes")
            .Add(x => x.ProductName, "Optical"));

        cut.WaitForAssertion(() => Assert.Equal("Clientes · Optical", cut.Find("title").TextContent));
    }

    [Fact]
    public void WithNoProductName_AnUnknownBrandLeavesThePagesNameAlone()
    {
        Arrange(null);

        var cut = Render<DocumentTitleHost>(p => p.Add(x => x.Title, "Iniciar Sesión"));

        cut.WaitForAssertion(() => Assert.Equal("Iniciar Sesión", cut.Find("title").TextContent));
    }

    [Fact]
    public void TheNotFoundFaceUnderTheRouter_NamesTheProduct()
    {
        Arrange(null);
        Services.GetRequiredService<NavigationManager>().NavigateTo("/probe/this-route-does-not-exist");

        var head = Render<HeadOutlet>();
        Render<NsRouter>(p => p
            .Add(x => x.AppAssembly, typeof(HomeTestPage).Assembly)
            .Add(x => x.AdditionalAssemblies, [])
            .Add(x => x.DefaultLayout, typeof(ProbeLayout))
            .Add(x => x.ProductName, "Optical")
            .Add(x => x.NotFound, builder =>
            {
                builder.OpenComponent<NsPageNotFound>(0);
                builder.AddAttribute(1, nameof(NsPageNotFound.HomePage), typeof(HomeTestPage));
                builder.CloseComponent();
            }));

        head.WaitForAssertion(() => Assert.Equal("Esta página no existe. · Optical", head.Find("title").TextContent));
    }
}
