// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;
using Xunit;

namespace NSail.Components.Tests;

/// <summary>A page rendered statically never runs a component's after-render, and its request scope
/// is disposed before the renderer that disposes the component: the component's way out reaches no
/// service, so it throws nothing.</summary>
public sealed class FieldDisposalAfterScopeTests : BunitContext, IAsyncLifetime
{
    public FieldDisposalAfterScopeTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsTextField).Assembly);
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton(new RouteTable(typeof(FieldDisposalAfterScopeTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        Services.AddScoped<PageScheme>();
        Services.AddSingleton(TimeProvider.System);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    [Fact]
    public async Task ATextFieldRenderedStatically_IsDisposedAfterItsScopeWithoutThrowing()
    {
        await RenderStaticallyThenDisposeScopeFirst<NsTextField>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(NsTextField.Label)] = "Nombre",
            [nameof(NsTextField.Reading)] = false,
        }));
    }

    [Fact]
    public async Task AnAutocompleteRenderedStatically_IsDisposedAfterItsScopeWithoutThrowing()
    {
        await RenderStaticallyThenDisposeScopeFirst<NsAutocomplete<SelectRef, Guid>>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(NsAutocomplete<SelectRef, Guid>.Label)] = "Categoría",
            [nameof(NsAutocomplete<SelectRef, Guid>.Items)] = new[] { new SelectRef(Guid.NewGuid(), "Alpha") },
            [nameof(NsAutocomplete<SelectRef, Guid>.ItemValue)] = (Func<SelectRef, Guid>)(i => i.Id),
            [nameof(NsAutocomplete<SelectRef, Guid>.ItemText)] = (Func<SelectRef, string>)(i => i.DisplayName),
        }));
    }

    [Fact]
    public async Task ARemoteImageRenderedStatically_IsDisposedAfterItsScopeWithoutThrowing()
    {
        await RenderStaticallyThenDisposeScopeFirst<NsRemoteImage>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(NsRemoteImage.Url)] = "/logo",
        }));
    }

    // The order a request scope keeps: the renderer is a scoped service like the rest, so the
    // provider a field resolves from can be gone by the time the field is disposed.
    async Task RenderStaticallyThenDisposeScopeFirst<TField>(ParameterView parameters)
        where TField : IComponent
    {
        Services.GetRequiredService<LanguageProvider>().Current = "es";

        var scope = Services.CreateAsyncScope();
        var renderer = new HtmlRenderer(scope.ServiceProvider, NullLoggerFactory.Instance);

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<TField>(parameters);

            return output.ToHtmlString();
        });

        Assert.NotEmpty(html);

        await scope.DisposeAsync();

        var failure = await Record.ExceptionAsync(async () => await renderer.DisposeAsync());

        Assert.Null(failure);
    }
}
