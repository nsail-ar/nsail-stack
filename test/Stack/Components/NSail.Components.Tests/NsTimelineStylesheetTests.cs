// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The timeline's height bound and its pinned dates are stylesheet mechanisms bUnit
/// paints nothing of: the ceiling that stands until ns.js measures the surface's room, one scroller
/// for both axes, the dates opaque above everything that scrolls under them, and the names above
/// the bars and the lines.</summary>
public sealed class NsTimelineStylesheetTests
{
    static readonly string Css = Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    [Fact]
    public void TheBox_IsNoTallerThanTheWindowUnderTheAppBar_AndScrollsBothWays()
    {
        Assert.Equal(
            ["calc(100vh - var(--mud-appbar-height))", "calc(100dvh - var(--mud-appbar-height))"],
            Values(".ns-timeline", "max-height"));
        Assert.Equal("auto", Value(".ns-timeline", "overflow"));
    }

    [Theory]
    [InlineData("height")]
    [InlineData("min-height")]
    [InlineData("block-size")]
    [InlineData("min-block-size")]
    public void TheBound_IsACeiling_NeverAHeight(string property)
    {
        Assert.Empty(Values(".ns-timeline", property));
        Assert.Empty(Values(".ns-timeline-grid", property));
    }

    [Theory]
    [InlineData(".ns-timeline-month", "0")]
    [InlineData(".ns-timeline-day", "var(--ns-timeline-scale)")]
    [InlineData(".ns-timeline-week", "var(--ns-timeline-scale)")]
    [InlineData(".ns-timeline-corner", "0")]
    public void TheScale_IsPinnedAtTheTop_AndPainted(string selector, string top)
    {
        Assert.Equal("sticky", Value(selector, "position"));
        Assert.Equal(top, Value(selector, "inset-block-start"));
        Assert.Equal("var(--mud-palette-surface)", Value(selector, "background-color"));
    }

    // The second row is pinned a month row down, so the two agree only while one value sizes both.
    [Fact]
    public void TheSecondRow_IsPinnedOneScaleRowDown()
    {
        Assert.Equal("var(--ns-timeline-scale)", Value(".ns-timeline-week", "line-height"));
        Assert.Equal("var(--ns-timeline-scale)", Value(".ns-timeline-month", "line-height"));
        Assert.Equal("var(--ns-timeline-scale)", Value(".ns-timeline-day", "line-height"));
    }

    [Fact]
    public void TheCorner_StaysPutOnBothAxes_AboveTheDatesAndTheNames()
    {
        Assert.Equal("0", Value(".ns-timeline-corner", "inset-inline-start"));
        Assert.True(Layer(".ns-timeline-corner") > Layer(".ns-timeline-month"));
        Assert.True(Layer(".ns-timeline-corner") > Layer(".ns-timeline-day"));
        Assert.True(Layer(".ns-timeline-corner") > Layer(".ns-timeline-week"));
    }

    [Theory]
    [InlineData(".ns-timeline-label")]
    [InlineData(".ns-timeline-bar")]
    [InlineData(".ns-timeline-mark")]
    [InlineData(".ns-timeline-links")]
    [InlineData(".ns-timeline-now")]
    [InlineData(".ns-timeline-tint")]
    [InlineData(".ns-timeline-group")]
    [InlineData(".ns-timeline-group > span")]
    public void TheDates_StackAboveWhatScrollsUnderThem(string selector)
    {
        Assert.True(Layer(".ns-timeline-month") > Layer(selector));
        Assert.True(Layer(".ns-timeline-day") > Layer(selector));
        Assert.True(Layer(".ns-timeline-week") > Layer(selector));
    }

    [Theory]
    [InlineData(".ns-timeline-label")]
    [InlineData(".ns-timeline-group > span")]
    public void TheNames_StackAboveWhatScrollsBehindThem(string selector)
    {
        Assert.All(
            [".ns-timeline-links", ".ns-timeline-now", ".ns-timeline-bar", ".ns-timeline-mark", ".ns-timeline-tint"],
            behind => Assert.True(Layer(selector) > Layer(behind), behind));
    }

    // Pinned, it stands over its own rows' names, which come after it.
    [Fact]
    public void AGroupsName_StacksAboveItsItemsNames()
    {
        Assert.True(Layer(".ns-timeline-group > span") > Layer(".ns-timeline-label"));
    }

    [Theory]
    [InlineData(".ns-timeline-links")]
    [InlineData(".ns-timeline-now")]
    [InlineData(".ns-timeline-bar")]
    [InlineData(".ns-timeline-mark")]
    public void AShadedDay_IsUnderWhatIsDrawnOnIt(string selector)
    {
        Assert.True(Layer(selector) > Layer(".ns-timeline-tint"));
    }

    [Fact]
    public void AShadedDay_RunsFromUnderTheDatesToTheLastRow_AndTakesNoPointer()
    {
        Assert.Equal("calc(var(--ns-timeline-scales) + 1) / -1", Value(".ns-timeline-tint", "grid-row"));
        Assert.Equal("none", Value(".ns-timeline-tint", "pointer-events"));
    }

    // The dates' height is what the scale rows add up to, their one border included.
    [Fact]
    public void AGroupsName_IsPinnedUnderTheDates_AndWhatIsReachedIsScrolledClearOfBoth()
    {
        Assert.Equal("sticky", Value(".ns-timeline-group > span", "position"));
        Assert.Equal("var(--ns-timeline-dates)", Value(".ns-timeline-group > span", "inset-block-start"));
        Assert.Equal("calc(var(--ns-timeline-scale) * var(--ns-timeline-scales) + 1px)", Value(".ns-timeline", "--ns-timeline-dates"));
        Assert.Equal(
            "calc(var(--ns-timeline-dates) + var(--ns-timeline-header))",
            Value(".ns-timeline", "scroll-padding-block-start"));
    }

    // Any overflow but visible and clip makes a box the scroller its sticky content answers to.
    [Theory]
    [InlineData(".ns-timeline-month")]
    [InlineData(".ns-timeline-grid")]
    public void NothingBetweenAMonthsNameAndTheBox_IsAScroller(string selector)
    {
        Assert.Equal("sticky", Value(".ns-timeline-month > span", "position"));
        Assert.Equal("var(--ns-timeline-label)", Value(".ns-timeline-month > span", "inset-inline-start"));

        foreach (var property in new[] { "overflow", "overflow-x", "overflow-y" })
        {
            Assert.All(Values(selector, property), value => Assert.Contains(value, new[] { "visible", "clip" }));
        }
    }

    static int Layer(string selector)
    {
        var value = Values(selector, "z-index").LastOrDefault();

        return value is null ? 0 : int.Parse(value, CultureInfo.InvariantCulture);
    }

    static string Value(string selector, string property)
    {
        return Values(selector, property)[^1];
    }

    /// <summary>What every rule naming exactly this selector, alone or in a list, declares for the
    /// property, in the order written.</summary>
    static List<string> Values(string selector, string property)
    {
        var rules = Regex.Matches(Css, @"([^{};]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(s => s.Trim() == selector))
            .ToList();

        Assert.NotEmpty(rules);

        return rules
            .SelectMany(rule => rule.Groups[2].Value.Split(';'))
            .Select(declaration => declaration.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim() == property)
            .Select(parts => parts[1].Trim())
            .ToList();
    }
}
