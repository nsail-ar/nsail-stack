// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A page rendered InteractiveWebAssembly with prerender on is rendered twice, and the
/// server's render sits under the splash. A region's read there was a second read of everything
/// the client reads again, and held back the document's first byte. The prerender sends no
/// region read but a handoff, whose answer the client adopts; a static render, which never turns
/// interactive, reads as it always did.</summary>
public sealed class PrerenderReadTests : BunitContext, IAsyncLifetime
{
    const string Key = "PrerenderLoadProbe.ProbeRead";

    readonly CountingMediator _mediator = new(7);

    public PrerenderReadTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(_mediator);
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(PrerenderReadTests).Assembly, []));
        Services.AddScoped<DialogManager>(_ => new CountingDialogManager());

        AddAuthorization().SetAuthorized("probe");
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    IRenderedComponent<T> Prerender<T>(Action<ComponentParameterCollectionBuilder<T>>? parameters = null)
        where T : IComponent
    {
        SetRendererInfo(new RendererInfo("Static", false));

        return Render<T>(p =>
        {
            p.SetAssignedRenderMode(RenderMode.InteractiveWebAssembly);
            parameters?.Invoke(p);
        });
    }

    IRenderedComponent<T> Interactive<T>(Action<ComponentParameterCollectionBuilder<T>>? parameters = null)
        where T : IComponent
    {
        SetRendererInfo(new RendererInfo("WebAssembly", true));

        return Render<T>(p =>
        {
            p.SetAssignedRenderMode(RenderMode.InteractiveWebAssembly);
            parameters?.Invoke(p);
        });
    }

    IRenderedComponent<T> Static<T>()
        where T : IComponent
    {
        SetRendererInfo(new RendererInfo("Static", false));

        return Render<T>();
    }

    [Fact]
    public void ThePrerenderSendsNoRegionReadAndDrawsNothing()
    {
        var cut = Prerender<PrerenderLoadProbe>();

        Assert.Equal(0, _mediator.Sends);
        Assert.Empty(cut.FindAll("#figure"));
        Assert.Empty(cut.FindAll(".ns-load-problem"));
    }

    [Fact]
    public void TheInteractiveRegionReadsOnce()
    {
        var cut = Interactive<PrerenderLoadProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find("#figure").TextContent));

        Assert.Equal(1, _mediator.Sends);
        Assert.Equal(1, cut.Instance.Loads);
    }

    [Fact]
    public void AStaticRenderStillReads()
    {
        var cut = Static<PrerenderLoadProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find("#figure").TextContent));

        Assert.Equal(1, _mediator.Sends);
    }

    [Fact]
    public void ThePrerenderSendsNoFormRead()
    {
        var cut = Prerender<PrerenderFormProbe>();

        Assert.Equal(0, _mediator.Sends);
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(cut.FindAll(".ns-form-problem"));
    }

    [Fact]
    public void TheInteractiveFormReadsOnce()
    {
        var cut = Interactive<PrerenderFormProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.FindComponents<MudTextField<string>>()[0].Instance.Value));

        Assert.Equal(1, _mediator.Sends);
        Assert.Equal(1, cut.Instance.Loads);
    }

    [Fact]
    public void AStaticFormStillReads()
    {
        var cut = Static<PrerenderFormProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.FindComponents<MudTextField<string>>()[0].Instance.Value));

        Assert.Equal(1, _mediator.Sends);
    }

    /// <summary>What a page set before its first send is still set: the prerendered markup is
    /// drawn from it, and a field left null there can fail the whole document.</summary>
    [Fact]
    public void ThePrerenderRunsAPageUpToItsFirstSend()
    {
        var cut = Prerender<PrerenderPageProbe>();

        Assert.Equal(0, _mediator.Sends);
        Assert.Equal("set", cut.Find("#setup").TextContent);
        Assert.Equal("", cut.Find("#figure").TextContent);
    }

    [Fact]
    public void TheInteractivePageReadsOnce()
    {
        var cut = Interactive<PrerenderPageProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find("#figure").TextContent));

        Assert.Equal(1, _mediator.Sends);
    }

    [Fact]
    public void AStaticPageStillReads()
    {
        var cut = Static<PrerenderPageProbe>();

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find("#figure").TextContent));

        Assert.Equal(1, _mediator.Sends);
    }

    [Fact]
    public async Task ThePrerenderStillSendsAHandoffAndPersistsIt()
    {
        var handoff = await Handoff.Empty();

        Services.AddSingleton(handoff.State);

        var cut = Prerender<PrerenderLoadProbe>(p => p.Add(x => x.HandsOff, true));

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find("#figure").TextContent));

        await handoff.Manager.PersistStateAsync(handoff, Renderer);

        Assert.Equal(1, _mediator.Sends);
        Assert.Equal(7, handoff.Read<ProbeAnswer>(Key)?.Count);
    }

    [Fact]
    public async Task TheClientAdoptsTheHandoffWithoutSending()
    {
        Services.AddSingleton((await Handoff.Carrying(Key, new ProbeAnswer { Count = 42 })).State);

        var cut = Interactive<PrerenderLoadProbe>(p => p.Add(x => x.HandsOff, true));

        cut.WaitForAssertion(() => Assert.Equal("42", cut.Find("#figure").TextContent));

        Assert.Equal(0, _mediator.Sends);
    }

    /// <summary>A region's read that was refused in the prerender is the read the client runs,
    /// and its Retry and Reload are the ones it always had.</summary>
    [Fact]
    public async Task AReloadAfterTheClientReadReadsAgain()
    {
        var cut = Interactive<PrerenderLoadProbe>();

        cut.WaitForAssertion(() => Assert.Equal(1, _mediator.Sends));

        await cut.InvokeAsync(() => cut.FindComponent<NsLoad>().Instance.Reload());

        cut.WaitForAssertion(() => Assert.Equal(2, _mediator.Sends));
    }
}
