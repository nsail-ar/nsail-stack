// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A submit says every refusal the form holds, whichever rule it is — a member's
/// attribute, Required, a date box's own reading and a rule the caller hands a field — and a
/// corrected field lifts its outline and its message as the value lands, not at the next
/// submit.</summary>
public sealed class NsOneRoundRefusalTests : BunitContext, IAsyncLifetime
{
    public NsOneRoundRefusalTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.DateLetters"] = "dma",
            ["Problems.NotFuture"] = "No puede ser posterior a hoy",
            ["Problems.Required"] = "Obligatorio",
            ["Problems.InvalidFormat"] = "Formato inválido",
            ["Problems.UnreadableDate"] = "Esto no es una fecha"
        })]));
        Services.AddSingleton(new LanguageProvider { Current = "es" });
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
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
    public async Task OneSubmit_SaysTheCallersRuleBesideTheDatesBound_AndDoesNotSubmit()
    {
        var model = new OneRoundModel { Name = "Elvio", Document = "30555666" };
        var submitted = false;

        var cut = Render<OneRoundHost>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.Submitted, () => submitted = true));

        await cut.InvokeAsync(() => Box(cut, "Email").Input("elvio@"));
        await cut.InvokeAsync(() => Box(cut, "Nacimiento").Change("01/01/2030"));

        Assert.Null(Message(cut, "Email"));
        Assert.False(Marked(cut, "Email"));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.False(submitted);
        Assert.Equal("Formato inválido", Message(cut, "Email"));
        Assert.Equal("No puede ser posterior a hoy", Message(cut, "Nacimiento"));
    }

    [Fact]
    public async Task EachRefusedField_LiftsItsOutlineAndMessage_AsTheCorrectedValueLands()
    {
        var model = new OneRoundModel { Birth = DateOnly.FromDateTime(DateTime.Today.AddYears(1)) };
        var submitted = false;

        var cut = Render<OneRoundHost>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.Submitted, () => submitted = true));

        await cut.InvokeAsync(() => Box(cut, "Documento").Input("12ab34"));
        await cut.InvokeAsync(() => Box(cut, "Email").Input("elvio@"));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.False(submitted);
        Assert.True(Marked(cut, "Documento"));
        Assert.Equal("Obligatorio", Message(cut, "Nombre"));
        Assert.Equal("No puede ser posterior a hoy", Message(cut, "Nacimiento"));
        Assert.Equal("Formato inválido", Message(cut, "Email"));

        await cut.InvokeAsync(() => Box(cut, "Documento").Input("30555666"));

        Assert.Null(Message(cut, "Documento"));
        Assert.False(Marked(cut, "Documento"));

        await cut.InvokeAsync(() => Box(cut, "Nombre").Input("Elvio"));

        Assert.Null(Message(cut, "Nombre"));
        Assert.False(Marked(cut, "Nombre"));

        await cut.InvokeAsync(() => Box(cut, "Nacimiento").Change("15031985"));

        Assert.Null(Message(cut, "Nacimiento"));
        Assert.False(Marked(cut, "Nacimiento"));

        await cut.InvokeAsync(() => Box(cut, "Email").Input("elvio@optica.example"));

        Assert.Null(Message(cut, "Email"));
        Assert.False(Marked(cut, "Email"));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.True(submitted);
    }

    [Fact]
    public async Task ADateBoxsOwnReading_LiftsAsTheTextBecomesADate()
    {
        var model = new OneRoundModel { Name = "Elvio" };

        var cut = Render<OneRoundHost>(p => p.Add(x => x.Model, model));

        await cut.InvokeAsync(() => Box(cut, "Nacimiento").Change("ayer"));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.True(Marked(cut, "Nacimiento"));

        await cut.InvokeAsync(() => Box(cut, "Nacimiento").Change("15031985"));

        Assert.Null(Message(cut, "Nacimiento"));
        Assert.False(Marked(cut, "Nacimiento"));
    }

    static IElement Control(IRenderedComponent<OneRoundHost> cut, string label)
    {
        return cut.FindAll(".mud-input-control")
            .Single(node => node.QuerySelector("label")?.TextContent == label);
    }

    static IElement Box(IRenderedComponent<OneRoundHost> cut, string label)
    {
        return Control(cut, label).QuerySelector("input")!;
    }

    static string? Message(IRenderedComponent<OneRoundHost> cut, string label)
    {
        return Control(cut, label).QuerySelector(".mud-input-helper-text")?.TextContent.Trim() is { Length: > 0 } text ? text : null;
    }

    static bool Marked(IRenderedComponent<OneRoundHost> cut, string label)
    {
        return Control(cut, label).QuerySelector(".mud-input-error") is not null;
    }
}
