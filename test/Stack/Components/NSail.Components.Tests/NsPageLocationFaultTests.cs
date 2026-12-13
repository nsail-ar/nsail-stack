// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>An exception thrown by an OnLocationChanged override reaches the error boundary.</summary>
public sealed class NsPageLocationFaultTests : BunitContext
{
    public NsPageLocationFaultTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(new CapturingMediator());
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(HomeTestPage).Assembly, []));

        AddAuthorization().SetAuthorized("probe");
    }

    [Fact]
    public void A_throwing_OnLocationChanged_reaches_the_error_boundary()
    {
        var boundary = Render<NsErrorBoundary>(p => p
            .Add(x => x.LogoUrl, "/probe/logo.svg")
            .Add(x => x.HomePage, typeof(HomeTestPage))
            .Add(x => x.ChildContent, builder =>
            {
                builder.OpenComponent<LocationThrowingPage>(0);
                builder.CloseComponent();
            }));

        Assert.Empty(boundary.FindAll("#ns-page-error"));

        Services.GetRequiredService<NavigationManager>().NavigateTo("/elsewhere");

        boundary.WaitForAssertion(() => Assert.NotEmpty(boundary.FindAll("#ns-page-error")));
    }
}
