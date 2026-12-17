// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;
using NSail.Problems;

namespace NSail.Components.Tests;

/// <summary>A refusal of a member no field anchors reads at the foot with the member's label,
/// never as the sender's bare word: "Obligatorio" alone names nothing.</summary>
public sealed class NsFormFootRefusalTests : BunitContext, IAsyncLifetime
{
    readonly Dictionary<string, string> _strings = [];

    public NsFormFootRefusalTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(_strings)]));
        Services.AddSingleton<LanguageProvider>();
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

    async Task<string> Foot(Problem problem)
    {
        var cut = Render<FormProblemHost>(p => p
            .Add(x => x.Model, new FormProblemModel())
            .Add(x => x.Problem, problem));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        return Assert.Single(cut.FindAll(".ns-form-problem")).TextContent.Trim();
    }

    static Problem Required(string member)
    {
        return new("InvalidModel", "Invalid", [new Issue("Required", "Obligatorio", member)], 400);
    }

    [Fact]
    public async Task AMemberNoFieldAnchors_ReadsAtTheFootWithItsLabel()
    {
        var key = new MetadataProvider().KeyFor(typeof(FormProblemModel), nameof(FormProblemModel.Nickname));
        _strings[key] = "Apodo";

        Assert.Equal("Apodo: obligatorio", await Foot(Required(nameof(FormProblemModel.Nickname))));
    }

    [Fact]
    public async Task AMemberWithNoLabel_KeepsTheSendersWordsAlone()
    {
        Assert.Equal("Obligatorio", await Foot(Required(nameof(FormProblemModel.Nickname))));
    }

    [Fact]
    public async Task ARuleRatherThanAMember_KeepsTheSendersWordsAlone()
    {
        var key = new MetadataProvider().KeyFor(typeof(FormProblemModel), nameof(FormProblemModel.Nickname));
        _strings[key] = "Apodo";

        Assert.Equal("Obligatorio", await Foot(Required("AxisRange")));
    }
}
