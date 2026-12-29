// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A page that adds from chrome of its own — Nueva Venta's tab strip over the counter's
/// lines — turns the table's add control off and calls Add(): the row opens exactly as the
/// control would have opened it, and there is no second control beside the first.</summary>
public sealed class NsTableAddControlTests : BunitContext, IAsyncLifetime
{
    public NsTableAddControlTests()
    {
        Services.AddMudServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Actions.Add"] = "Agregar",
            ["Actions.Confirm"] = "Confirmar",
            ["Actions.Cancel"] = "Cancelar",
        })]));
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

    static bool HasAdd(IRenderedComponent<TableAddHost> cut)
    {
        return cut.FindAll("button").Any(button => button.TextContent.Contains("Agregar", StringComparison.Ordinal)
            || button.GetAttribute("aria-label") == "Agregar");
    }

    /// <summary>The add control has one seat and the bar is it: a named collection draws Agregar
    /// at the bar's right edge, above the rows, and nowhere else (nsail#1821).</summary>
    [Fact]
    public void A_named_table_draws_its_add_control_on_its_bar()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.Title, "Renglones"));

        Assert.True(HasAdd(cut));
        Assert.NotNull(cut.Find(".ns-collection-bar").QuerySelector("button[aria-label='Agregar']"));
        Assert.Single(cut.FindAll(".ns-cells-add"));
    }

    /// <summary>And the other half of one seat: unnamed there is no bar, so nothing a hand can
    /// press — which is why the Architecture suite refuses an unnamed grid that wires NewRow
    /// rather than letting it ship with no way in for a hand. What the grid keeps there is the
    /// keystroke's way in, undrawn: one control still, and not one of the faces.</summary>
    [Fact]
    public void An_unnamed_table_draws_no_bar_and_no_add_control_a_hand_can_reach()
    {
        var cut = Render<TableAddHost>();

        Assert.Empty(cut.FindAll(".ns-collection-bar"));
        Assert.False(HasAdd(cut));
        Assert.Contains("ns-cells-add-undrawn", Assert.Single(cut.FindAll(".ns-cells-add")).ClassName);
    }

    /// <summary>The page that adds from chrome of its own keeps its bar and its heading and
    /// draws no Agregar on it — and the grid keeps the keystroke's way in undrawn, which is the
    /// canonical shape of that screen (hosts.md).</summary>
    [Fact]
    public void Turned_off_it_draws_none_on_its_bar_and_keeps_the_way_in_undrawn()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.AddControl, false).Add(x => x.Title, "Renglones"));

        Assert.False(HasAdd(cut));
        Assert.NotEmpty(cut.FindAll(".ns-collection-bar"));
        Assert.Contains("ns-cells-add-undrawn", Assert.Single(cut.FindAll(".ns-cells-add")).ClassName);
    }

    [Fact]
    public async Task Add_from_outside_opens_a_new_row_for_editing()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.AddControl, false));

        await cut.InvokeAsync(() => cut.Find("#outside").Click());

        Assert.Equal(1, cut.Instance.Count);
        Assert.NotEmpty(cut.FindAll("tbody input"));
        Assert.Equal(Grid(cut), Assert.Single(Placements).Arguments[0]);
    }

    /// <summary>One row at a time, whoever asks: a second Add while a row is open would drop the
    /// half-typed one the control keeps safe by being disabled, and it moves no cursor either.</summary>
    [Fact]
    public async Task Add_while_a_row_is_open_opens_no_second_one()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.AddControl, false));

        await cut.InvokeAsync(() => cut.Find("#outside").Click());
        await cut.InvokeAsync(() => cut.Find("#outside").Click());

        Assert.Equal(1, cut.Instance.Count);
        Assert.Single(Placements);
    }

    /// <summary>The pointer's Agregar opens the row with the cursor in it, whatever held the
    /// cursor before — the box Enter's own add reaches, asked of ns.js for this grid.</summary>
    [Fact]
    public async Task The_bar_add_control_puts_the_cursor_in_the_row_it_opens()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.Title, "Renglones"));

        await cut.InvokeAsync(() => cut.Find(".ns-collection-bar .ns-cells-add").Click());

        Assert.NotEmpty(cut.FindAll("tbody input"));
        Assert.Equal(Grid(cut), Assert.Single(Placements).Arguments[0]);
    }

    /// <summary>A grid nobody pressed Add on takes no cursor when its screen loads: the screen's
    /// arrival focus is somebody else's.</summary>
    [Fact]
    public void A_table_nobody_added_to_takes_no_cursor()
    {
        var cut = Render<TableAddHost>(p => p.Add(x => x.Title, "Renglones"));

        cut.Render();

        Assert.Empty(Placements);
    }

    const string Signal = "nsapp.placeOpenRow";

    IReadOnlyList<JSRuntimeInvocation> Placements => [.. JSInterop.Invocations[Signal]];

    // The selector the call names is this grid's own instance class.
    static string Grid(IRenderedComponent<TableAddHost> cut)
    {
        var instance = cut.Find(".ns-table").ClassList.Single(name => name.StartsWith("ns-table-", StringComparison.Ordinal)
            && name.Length == "ns-table-".Length + 32);

        return $".{instance}";
    }
}
