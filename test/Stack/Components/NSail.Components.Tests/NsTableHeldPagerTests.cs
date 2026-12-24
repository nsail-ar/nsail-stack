// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Exporting;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A table fed its rows in hand draws one page of them above fifty, with the pager the
/// server-paged tables wear; below that, or under a row editor, it draws them all.</summary>
public sealed class NsTableHeldPagerTests : BunitContext, IAsyncLifetime
{
    readonly RecordingExportWriter _csv = new(ExportKind.Csv);

    public NsTableHeldPagerTests()
    {
        var metadata = new MetadataProvider();

        Services.AddMudServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Actions.Export"] = "Exportar",
            ["Actions.ExportCsv"] = "CSV",
            [metadata.KeyFor(typeof(ExportRowModel), nameof(ExportRowModel.Name))] = "Nombre"
        })]));
        Services.AddSingleton(new LanguageProvider { Current = "es" });
        Services.AddSingleton(metadata);
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsTableHeldPagerTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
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
    public async Task More_rows_than_a_page_draw_one_page_and_the_pager()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120));

        Assert.Single(cut.FindAll(".mud-table-pagination"));
        Assert.Single(cut.FindAll(".ns-table.ns-table-pages"));
        Assert.Equal(Enumerable.Range(0, 50), Counts(cut));

        await Next(cut);
        Assert.Equal(Enumerable.Range(50, 50), Counts(cut));

        await Next(cut);
        Assert.Equal(Enumerable.Range(100, 20), Counts(cut));
    }

    [Fact]
    public void A_short_list_draws_every_row_with_no_pager()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 50));

        Assert.Empty(cut.FindAll(".mud-table-pagination"));
        Assert.Empty(cut.FindAll(".ns-table-pages"));
        Assert.Equal(50, Counts(cut).Length);
    }

    [Fact]
    public async Task A_pressed_heading_orders_the_whole_list_and_shows_its_first_page()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120));

        await Next(cut);
        await cut.InvokeAsync(() => cut.Find(".ns-th-order").ClickAsync(new MouseEventArgs()));

        // Names run opposite to arrival, so the ascending order starts at the last row held.
        Assert.Equal(Enumerable.Range(0, 50).Select(i => 119 - i), Counts(cut));
    }

    [Fact]
    public async Task Fewer_rows_after_a_reread_fall_back_to_the_last_page()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120));

        await Next(cut);
        await Next(cut);

        cut.Render(parameters => parameters.Add(p => p.Total, 70));

        Assert.Equal(Enumerable.Range(50, 20), Counts(cut));
    }

    [Fact]
    public async Task A_reread_that_leaves_one_page_draws_every_row_with_no_pager()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120));

        await Next(cut);
        await Next(cut);

        cut.Render(parameters => parameters.Add(p => p.Total, 30));

        Assert.Empty(cut.FindAll(".mud-table-pagination"));
        Assert.Equal(Enumerable.Range(0, 30), Counts(cut));
    }

    [Fact]
    public void An_editable_table_never_pages()
    {
        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120).Add(p => p.Editable, true));

        Assert.Empty(cut.FindAll(".mud-table-pagination"));
        Assert.Equal(120, cut.FindAll(".ns-table .mud-table-body tr").Count);
    }

    [Fact]
    public async Task The_export_writes_every_held_row_of_a_paged_table()
    {
        Services.AddSingleton(new ExportWriters([_csv]));

        var cut = Render<HeldPagerHost>(parameters => parameters.Add(p => p.Total, 120));

        await cut.InvokeAsync(() => cut.Find(".ns-table-export button").ClickAsync(new MouseEventArgs()));
        await cut.InvokeAsync(() => cut
            .Find(".ns-menu-list")
            .QuerySelectorAll(".ns-menu-item")
            .First(item => item.TextContent.Contains("CSV", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs()));

        Assert.Equal(Enumerable.Range(0, 120), _csv.Rows.Select(row => Convert.ToInt32(row.Values[0])));
    }

    static int[] Counts(IRenderedComponent<HeldPagerHost> cut)
    {
        return [.. cut.FindAll(".ns-table .mud-table-body tr td:first-child").Select(cell => int.Parse(cell.TextContent.Trim(), null))];
    }

    static Task Next(IRenderedComponent<HeldPagerHost> cut)
    {
        return cut.InvokeAsync(() => cut.Find(".mud-table-pagination-next-button").ClickAsync(new MouseEventArgs()));
    }
}
