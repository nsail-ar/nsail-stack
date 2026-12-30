// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The picked option's paint, read off the stylesheet: the wash and the ink are the ones
/// <see cref="BrandThemeContrastTests"/> sweeps over every accent, and the mark that is not a
/// colour is a border, which forced colours keep.</summary>
public sealed class NsSegmentedControlStylesheetTests
{
    const string Picked = ".ns-segment[aria-checked=\"true\"]";

    static readonly string Css = Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    [Fact]
    public void ThePickedOption_WearsTheSweptWashAndInk()
    {
        Assert.Contains("background-color: var(--ns-accent-soft);", Rule(Picked), StringComparison.Ordinal);
        Assert.Contains("color: var(--ns-accent-ink, var(--mud-palette-text-primary));", Rule(Picked), StringComparison.Ordinal);
        Assert.DoesNotContain(Picked + ":hover", Css, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePickedOption_IsMarkedByALine_ThatTakesNoRoom()
    {
        Assert.Contains("border-block-end: 2px solid", Rule(Picked + "::after"), StringComparison.Ordinal);
        Assert.Contains("position: absolute;", Rule(Picked + "::after"), StringComparison.Ordinal);
        Assert.DoesNotMatch("font-weight|padding|border", Rule(Picked));
    }

    static string Rule(string selector)
    {
        return Assert.Single(Regex.Matches(Css, $@"(?<=^|\}}\s*){Regex.Escape(selector)}\s*\{{([^}}]*)\}}")).Groups[1].Value;
    }
}
