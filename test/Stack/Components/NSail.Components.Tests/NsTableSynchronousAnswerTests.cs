// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>An OnQuery handler that answers without awaiting anything, inside a reload a DOM event
/// started. The page's render that hands the table its new Rows is deferred until the event's
/// synchronous part ends, so a table reading the parameter as soon as the handler returns showed
/// the read before's rows under a filter that refused them (nsail#5754).</summary>
public sealed class NsTableSynchronousAnswerTests : BunitContext, IAsyncLifetime
{
    const string NoRecords = "No hay registros para mostrar";

    public NsTableSynchronousAnswerTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.NoRecords"] = NoRecords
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

    [Fact]
    public void A_paged_grid_shows_a_synchronous_answer_to_a_change_and_not_the_rows_before()
    {
        var cut = Render<ChangeReloadTableHost>();

        cut.WaitForAssertion(() => Assert.Equal("1-9 of 9", Counter(cut)));

        cut.Find("input.filter").Change("2027-02-01");

        cut.WaitForAssertion(() => Assert.Equal("0-0 of 0", Counter(cut)));
        Assert.Contains(NoRecords, cut.Markup);
        Assert.DoesNotContain("December", cut.Markup);
        Assert.Equal(2, cut.Instance.Queries);
    }

    [Fact]
    public void A_scrolling_grid_shows_a_synchronous_answer_to_a_change_and_not_the_rows_before()
    {
        var cut = Render<ChangeReloadTableHost>(p => p.Add(x => x.Mode, NsTableMode.Scroll));

        cut.WaitForAssertion(() => Assert.Contains("December 9", cut.Markup));

        cut.Find("input.filter").Change("2027-02-01");

        cut.WaitForAssertion(() => Assert.DoesNotContain("December", cut.Markup));
        Assert.Equal(2, cut.Instance.Queries);
    }

    [Fact]
    public void A_handler_that_yields_before_returning_is_answered_with_one_query()
    {
        var cut = Render<ChangeReloadTableHost>(p => p.Add(x => x.YieldsAfterChange, true));

        cut.WaitForAssertion(() => Assert.Equal("1-9 of 9", Counter(cut)));

        cut.Find("input.filter").Change("2027-02-01");

        cut.WaitForAssertion(() => Assert.Equal("0-0 of 0", Counter(cut)));
        Assert.DoesNotContain("December", cut.Markup);
        Assert.Equal(2, cut.Instance.Queries);
    }

    static string Counter(IRenderedComponent<ChangeReloadTableHost> cut)
    {
        return cut.Find(".mud-table-page-number-information").TextContent.Trim();
    }
}
