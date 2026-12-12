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

/// <summary>A submit says every refusal the form holds, whichever field's rule it is — a required
/// text, a bounded date and a mailbox that declares nothing — and a corrected field lifts its own
/// mark at once, not at the next submit.</summary>
public sealed class NsOneRoundRefusalTests : BunitContext, IAsyncLifetime
{
    public NsOneRoundRefusalTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Problems.NotFuture"] = "No puede ser posterior a hoy",
            ["Problems.Required"] = "Obligatorio",
            ["Problems.InvalidFormat"] = "Formato inválido"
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
    public async Task OneSubmit_SaysTheRequiredTheDateAndTheMailboxTogether_AndEachLiftsWhenCorrected()
    {
        var model = new OneRoundModel
        {
            Birth = DateOnly.FromDateTime(DateTime.Today.AddYears(1)),
            Email = "elvio@"
        };
        var submitted = false;

        var cut = Render<OneRoundHost>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.Submitted, () => submitted = true));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.False(submitted);
        Assert.Equal("Obligatorio", Message(cut, "Documento"));
        Assert.Equal("No puede ser posterior a hoy", Message(cut, "Nacimiento"));
        Assert.Equal("Formato inválido", Message(cut, "Email"));

        await cut.InvokeAsync(() => Box(cut, "Documento").Input("30555666"));

        Assert.Null(Message(cut, "Documento"));
        Assert.False(Marked(cut, "Documento"));
        Assert.Equal("Formato inválido", Message(cut, "Email"));

        await cut.InvokeAsync(() => Box(cut, "Nacimiento").Change("15031985"));

        Assert.Null(Message(cut, "Nacimiento"));
        Assert.False(Marked(cut, "Nacimiento"));
        Assert.Equal("Formato inválido", Message(cut, "Email"));

        await cut.InvokeAsync(() => Box(cut, "Email").Input("elvio@optica.example"));

        Assert.Null(Message(cut, "Email"));
        Assert.False(Marked(cut, "Email"));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.True(submitted);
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
        return Control(cut, label).QuerySelector(".mud-input-helper-text")?.TextContent.Trim();
    }

    static bool Marked(IRenderedComponent<OneRoundHost> cut, string label)
    {
        return Control(cut, label).QuerySelector(".mud-input-error") is not null;
    }
}
