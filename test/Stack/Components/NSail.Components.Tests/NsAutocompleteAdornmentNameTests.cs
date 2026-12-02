// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;
using Xunit;

namespace NSail.Components.Tests;

/// <summary>Every lookup ends in the magnifying glass — browsed or Lazy, no caller able to omit
/// it — because it is what tells a lookup from a plain text box at a glance (nsail#4787: a
/// frame field holding its article read as a text box). The glyph is a button, so it carries a
/// name, which a glyph the Stack configures on a vendor part does not get on its own
/// (nsail#1865).
///
/// The hover half of the named button is the house's one bubble, placed by ns.js in the top
/// layer (CollapsedLabelWhisperTests reads the mechanism, a browser paints it), but the selector
/// it is keyed on is DOM, and it is pinned here: the face is the vendor's icon button inside
/// .mud-autocomplete, and exactly one node in a field is it.</summary>
public sealed class NsAutocompleteAdornmentNameTests : BunitContext, IAsyncLifetime
{
    public NsAutocompleteAdornmentNameTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.Search"] = Search,
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteAdornmentNameTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only, so bUnit's
    // synchronous teardown cannot dispose it (NsLookupCreateEntryTests' own note).
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    const string Search = "Search";

    // The selector ns.js keys the adornment's whisper on — one of the vendor-drawn faces it
    // reaches and nothing of ours can put an attribute on — written once here so a vendor upgrade
    // that moves the button out of that shape reddens CI rather than taking the bubble away in
    // silence.
    const string Adornment = ".mud-autocomplete .mud-input-adornment-icon-button";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryLookupEndsInANamedMagnifyingGlass(bool lazy)
    {
        var cut = Render<SearchLookupHost>(parameters => parameters.Add(host => host.Lazy, lazy));

        var adornment = Assert.Single(cut.FindAll(Adornment));

        Assert.Equal("BUTTON", adornment.NodeName);
        Assert.Equal(Search, adornment.GetAttribute("aria-label"));
        Assert.Contains(NsIcons.Search.Markup, adornment.InnerHtml, StringComparison.Ordinal);
    }

    // The (x) rides the same end of the box: a held value draws both, one button each.
    [Fact]
    public void AHeldValueKeepsTheGlassBesideTheClear()
    {
        var row = new SelectRef(Guid.NewGuid(), "Caja en pesos");

        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Rows, [row])
            .Add(host => host.Value, row.Id));

        Assert.Single(cut.FindAll(Adornment));
        Assert.Single(cut.FindAll(".mud-autocomplete .mud-input-clear-button"));
    }
}
