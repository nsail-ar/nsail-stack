// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>An unbroken string (a pasted link) must wrap inside the text or cell that holds it, and
/// a table's cell keeps a word its row has room for. bUnit paints nothing, so the promise here is
/// the class NsText carries and the declarations the stylesheet gives it and a table cell; what a
/// drawn table does with them is NsTableWordsBrowserTests'.</summary>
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
    public void TheStylesheetWrapsTheTextAnywhere_AndATableCellUntilItsColumnsAreSettled()
    {
        var css = HouseStylesheet.Read();
        var rule = Regex.Match(css, @"\.ns-text,\s*\.ns-table td\.mud-table-cell:not\(([^)]*)\)\s*\{([^}]*)\}");

        Assert.True(rule.Success);
        Assert.Contains("overflow-wrap: anywhere;", rule.Groups[2].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-numeric", rule.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-money", rule.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-whole", rule.Groups[1].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStylesheetKeepsTheWordsOfASettledTableWhole_SaveInAColumnMarkedWide()
    {
        var css = HouseStylesheet.Read();
        var rule = Regex.Match(css, @"\.ns-table\[data-ns-words\][^{]*td\.mud-table-cell:not\(([^)]*)\)\s*\{([^}]*)\}");
        var text = Regex.Match(css, @"\.ns-table\[data-ns-words\][^{]*td\.mud-table-cell:not\(([^)]*)\) \.ns-text\s*\{([^}]*)\}");

        Assert.True(rule.Success && text.Success);
        Assert.Contains("overflow-wrap: break-word;", rule.Groups[2].Value, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: inherit;", text.Groups[2].Value, StringComparison.Ordinal);
        Assert.Contains("[data-ns-wide]", rule.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains("[data-ns-wide]", text.Groups[1].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStackedCardWrapsEveryLineInsteadOfWideningTheTable()
    {
        var css = HouseStylesheet.Read();
        var rules = Regex.Matches(css, @"\.ns-table\.mud-sm-table \.mud-table-cell\s*\{([^}]*)\}")
            .Select(m => m.Groups[1].Value)
            .Where(body => body.Contains("overflow-wrap: anywhere;", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(2, rules.Count);
        Assert.All(rules, body =>
        {
            Assert.Contains("white-space: normal;", body, StringComparison.Ordinal);
        });
    }
}
