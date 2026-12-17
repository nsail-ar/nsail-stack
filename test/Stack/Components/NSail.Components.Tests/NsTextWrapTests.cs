// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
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
        var rule = Regex.Match(css, @"\.ns-text,\s*\.ns-table td\.mud-table-cell:not\(([^)]*)\)\s*\{([^}]*)\}");

        Assert.True(rule.Success);
        Assert.Contains("overflow-wrap: anywhere;", rule.Groups[2].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-numeric", rule.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-money", rule.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains(".ns-col-whole", rule.Groups[1].Value, StringComparison.Ordinal);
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
            Assert.Contains("min-width: 0;", body, StringComparison.Ordinal);
            Assert.Contains("white-space: normal;", body, StringComparison.Ordinal);
        });
    }
}
