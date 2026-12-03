// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;
using Xunit;

namespace NSail.Components.Tests;

/// <summary>The lookup's end adornment is a button — it opens the field's own list — and it was
/// the row kebab's defect in another place: a glyph the Stack configures on a vendor part, with
/// no name on it, so a screen reader met it unnamed and a pointer met it bare (nsail#1865, the
/// Architect's addition to it).
///
/// A LAZY lookup draws no such button: its list is what a term answers, so the button's one
/// gesture is one it cannot keep — pressed, it focused the box and opened nothing (nsail#2168).
/// It ends in the lookup glyph instead, which says what the field is once the placeholder is gone
/// and is no control: ns-mud.css draws it on the box off the custom property the field carries.
/// The end holds one passive mark: while the (x) stands it takes the glyph's place, so a held
/// name keeps the width; wherever the (x) is not drawn, the glyph is.
///
/// The hover half of the named button is the house's one bubble, placed by ns.js in the top
/// layer (CollapsedLabelWhisperTests reads the mechanism, a browser paints it), but the selector
/// it is keyed on is DOM, and it is pinned here: the face is the vendor's icon button inside
/// .mud-autocomplete, and exactly one node in a browsed field is it.</summary>
public sealed class NsAutocompleteAdornmentNameTests : BunitContext, IAsyncLifetime
{
    public NsAutocompleteAdornmentNameTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.ShowOptions"] = ShowOptions,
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

    const string ShowOptions = "Show options";

    // The selector ns.js keys the adornment's whisper on — one of the vendor-drawn faces it
    // reaches and nothing of ours can put an attribute on — written once here so a vendor upgrade
    // that moves the button out of that shape reddens CI rather than taking the bubble away in
    // silence.
    const string Adornment = ".mud-autocomplete .mud-input-adornment-icon-button";

    // The vendor's own clear control, which is not the adornment and does not travel with it.
    const string Clear = ".mud-autocomplete .mud-input-clear-button";

    [Fact]
    public void TheAdornmentOfABrowsedLookupAnswersToAName()
    {
        var cut = Render<SearchLookupHost>();

        var adornment = Assert.Single(cut.FindAll(Adornment));

        Assert.Equal("BUTTON", adornment.NodeName);
        Assert.Equal(ShowOptions, adornment.GetAttribute("aria-label"));
    }

    // A search-first field cannot be browsed, so there is no button offering to browse it: the
    // one that was there focused the box and opened nothing. What it ends in is the lookup glyph,
    // and never the text filter's plain Search.
    [Fact]
    public void ALazyLookupEndsInTheLookupGlyphAndNoButton()
    {
        var cut = Render<SearchLookupHost>(parameters => parameters.Add(host => host.Lazy, true));

        Assert.Empty(cut.FindAll(Adornment));
        Assert.Empty(cut.FindAll(".mud-input-adornment"));

        var keys = cut.Find(".ns-lookup-keys");
        var glyph = Uri.UnescapeDataString(keys.GetAttribute("style") ?? string.Empty);

        Assert.Contains("ns-lookup-lazy", keys.ClassList);
        Assert.StartsWith("--ns-lookup-glyph: url('data:image/svg+xml,", glyph, StringComparison.Ordinal);
        Assert.Contains(NsIcons.LookupSearch.Markup, glyph, StringComparison.Ordinal);
        Assert.DoesNotContain(NsIcons.Search.Markup, glyph, StringComparison.Ordinal);
    }

    // No screen omits or swaps the glyph, the chevron or the (x): the field takes no parameter
    // that could.
    [Fact]
    public void NoCallerCanSwitchTheFieldsEndControls()
    {
        var parameters = typeof(NsAutocomplete<SelectRef, Guid>).GetProperties()
            .Where(property => property.IsDefined(typeof(Microsoft.AspNetCore.Components.ParameterAttribute), true))
            .Select(property => property.Name)
            .ToList();

        Assert.NotEmpty(parameters);
        Assert.DoesNotContain(parameters, name => name == "Clearable" || name.StartsWith("Adornment", StringComparison.Ordinal) || name.EndsWith("Icon", StringComparison.Ordinal));
    }

    // A browsed lookup keeps its chevron and draws no glyph over it.
    [Fact]
    public void ABrowsedLookupDrawsNoLookupGlyph()
    {
        var cut = Render<SearchLookupHost>();

        var keys = cut.Find(".ns-lookup-keys");

        Assert.DoesNotContain("ns-lookup-lazy", keys.ClassList);
        Assert.Null(keys.GetAttribute("style"));
    }

    // The (x) rides the same end of the box, so the posture that drew the adornment away has to
    // be asked whether it took this with it.
    [Fact]
    public void ALazyLookupHoldingAValueDrawsTheClear()
    {
        var row = new SelectRef(Guid.NewGuid(), "Caja en pesos");

        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Rows, [row])
            .Add(host => host.Value, row.Id));

        Assert.Single(cut.FindAll(Clear));
    }

    // The end holds one passive mark: a held value the field can clear ends in the (x) alone, so
    // the name keeps the width a second mark would cut from it.
    [Fact]
    public void ALazyLookupHoldingAValueItClearsDrawsNoGlyph()
    {
        var row = new SelectRef(Guid.NewGuid(), "Nacional de Armazones S.A.");

        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Rows, [row])
            .Add(host => host.Value, row.Id));

        var keys = cut.Find(".ns-lookup-keys");

        Assert.Single(cut.FindAll(Clear));
        Assert.DoesNotContain("ns-lookup-lazy", keys.ClassList);
        Assert.Null(keys.GetAttribute("style"));
    }

    // The vendor draws its (x) off the box's text, and an emptied box keeps the value until it is
    // left: the glyph comes back with the (x) gone, so the end is never bare.
    [Fact]
    public async Task ALazyLookupWhoseBoxIsEmptiedEndsInTheGlyphWhileTheValueIsHeld()
    {
        var row = new SelectRef(Guid.NewGuid(), "Nacional de Armazones S.A.");

        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Rows, [row])
            .Add(host => host.Value, row.Id));

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });

        var keys = cut.Find(".ns-lookup-keys");

        Assert.NotNull(keys.GetAttribute("data-ns-held"));
        Assert.Empty(cut.FindAll(Clear));
        Assert.Contains("ns-lookup-lazy", keys.ClassList);
        Assert.Contains(NsIcons.LookupSearch.Markup, Uri.UnescapeDataString(keys.GetAttribute("style") ?? string.Empty), StringComparison.Ordinal);
    }

    // No (x) is drawn where nobody may write, so the glyph stays and still says what the field is.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ALazyLookupHoldingAValueItCannotClearKeepsTheGlyph(bool readOnly, bool disabled)
    {
        var row = new SelectRef(Guid.NewGuid(), "Nacional de Armazones S.A.");

        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Rows, [row])
            .Add(host => host.Value, row.Id)
            .Add(host => host.ReadOnly, readOnly)
            .Add(host => host.Disabled, disabled));

        var keys = cut.Find(".ns-lookup-keys");

        Assert.Empty(cut.FindAll(Clear));
        Assert.Contains("ns-lookup-lazy", keys.ClassList);
        Assert.Contains(NsIcons.LookupSearch.Markup, Uri.UnescapeDataString(keys.GetAttribute("style") ?? string.Empty), StringComparison.Ordinal);
    }

    // A disabled field greys its glyph with the rest of it: the box carries the vendor's disabled
    // class, and the house's rule for the drawn glyph answers it in the vendor's own disabled ink.
    [Fact]
    public void ADisabledLazyLookupGreysItsGlyph()
    {
        var cut = Render<SearchLookupHost>(parameters => parameters
            .Add(host => host.Lazy, true)
            .Add(host => host.Disabled, true));

        Assert.Single(cut.FindAll(".ns-lookup-lazy .mud-input.mud-disabled"));
        Assert.Contains(
            ".ns-lookup-lazy .mud-input.mud-disabled::after {\n    background-color: var(--mud-palette-text-disabled);\n}",
            ReadStylesheet().Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    static string ReadStylesheet()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
            {
                return File.ReadAllText(Path.Combine(
                    directory.FullName,
                    "src/Stack/Components/NSail.Components.Mud/wwwroot/ns-mud.css"));
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"NSail.sln was not found above {AppContext.BaseDirectory}.");
    }
}
