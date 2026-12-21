// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>An outlined field ends where its outline ends: the notch's hidden legend lays its
/// label out in a box of zero height, and a label at rest folds word by word in the closed
/// notch's zero width and hangs below the box. No harness paints it, so the clip is read from
/// the house sheet, the vendor's zero-height legend it relies on from the vendor's, and the
/// render pins that a field's legend is what the rule's selector matches.</summary>
public sealed class OutlinedNotchOverhangTests : BunitContext, IAsyncLifetime
{
    const string Legend = ".mud-input-outlined-border legend";

    public OutlinedNotchOverhangTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsTextField).Assembly);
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
    public void TheHouseClipsWhatTheNotchLaysOut()
    {
        var rules = Rules(HouseStylesheet.Read()).Where(rule => rule.Selectors.Contains(Legend)).ToArray();

        Assert.Single(rules);
        Assert.Matches(@"(?<![-\w])overflow:\s*hidden;", rules[0].Body);
    }

    // The clip hides everything only while the legend's own box has no height; a vendor upgrade
    // that gives it one would let the label show through the gap.
    [Fact]
    public void TheVendorsNotchIsAZeroHeightHiddenLegend()
    {
        var rules = Rules(VendorStylesheet.Read())
            .Where(rule => rule.Selectors.Length == 1 && rule.Selectors[0].Replace(">", " > ").EndsWith(" " + Legend, StringComparison.Ordinal))
            .ToArray();

        Assert.Single(rules);
        Assert.Contains("height:0", rules[0].Body);
        Assert.Contains("visibility:hidden", rules[0].Body);
    }

    // The notch opens to the floated label's width by the vendor's own rule, and the autofill rule
    // is the one house answer to it; nothing else in the house may size or pad the legend.
    [Fact]
    public void OnlyTheAutofillRuleSizesTheNotch()
    {
        var sizers = Rules(HouseStylesheet.Read())
            .Where(rule => rule.Selectors.Any(selector => Regex.IsMatch(selector, @"(?<![-\w])legend(?![-\w])")))
            .Where(rule => Regex.IsMatch(rule.Body, @"(?<![-\w])(width|max-width|min-width|padding|height|white-space)\s*:"))
            .ToArray();

        Assert.Single(sizers);
        Assert.All(sizers[0].Selectors, selector => Assert.Contains(":-webkit-autofill", selector));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Ana")]
    public void AnOutlinedFieldsNotchIsTheLegendTheRuleReaches(string? value)
    {
        var cut = Render<NsTextField>(ps => ps
            .Add(p => p.Label, "Motivo de la reprogramación")
            .Add(p => p.Value, value));

        var legend = cut.Find("legend");

        Assert.True(legend.Matches(Legend), "The field's notch is not the legend the clip names.");
        Assert.Contains("Motivo de la reprogramación", legend.TextContent);
    }

    static IEnumerable<(string[] Selectors, string Body)> Rules(string css)
    {
        var stripped = Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        foreach (var match in Regex.Matches(stripped, @"([^{}]*)\{([^{}]*)\}", RegexOptions.Singleline).Cast<Match>())
        {
            var prelude = match.Groups[1].Value;
            var selectors = prelude[(prelude.LastIndexOf(';') + 1)..]
                .Split(',')
                .Select(selector => Regex.Replace(selector, @"\s+", " ").Trim())
                .Where(selector => selector.Length > 0)
                .ToArray();

            yield return (selectors, match.Groups[2].Value);
        }
    }
}
