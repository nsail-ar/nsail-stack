// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>An unbroken string (a pasted link) must wrap inside the text or cell that holds it.
/// bUnit paints nothing, so the promise is the class NsText carries and the one declaration the
/// stylesheet gives it and a table cell.</summary>
public sealed class NsTextWrapTests : BunitContext, IAsyncLifetime
{
    public NsTextWrapTests()
    {
        Services.AddMudServices();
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
    public void TheTextCarriesTheWrappingClass()
    {
        var cut = Render<NsText>(ps => ps.AddChildContent(new string('x', 200)));

        Assert.Contains("ns-text", cut.Find("p").ClassList);
    }

    [Fact]
    public void TheStylesheetWrapsTheTextAndTheTableCellAnywhere()
    {
        var css = HouseStylesheet.Read();
        var at = css.IndexOf(".ns-text,\n.ns-table .mud-table-cell {", StringComparison.Ordinal);

        Assert.True(at >= 0);
        Assert.Contains("overflow-wrap: anywhere;", css[at..css.IndexOf('}', at)], StringComparison.Ordinal);
    }
}
