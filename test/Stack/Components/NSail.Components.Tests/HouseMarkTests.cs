// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>A small mark of fixed size — a status dot, a place's colour, a legend's key — stands in
/// a flex row beside a text, and a row takes the width a long text lacks from whatever may shrink.
/// bUnit lays nothing out, so the promise is read from the stylesheet.</summary>
public sealed class HouseMarkTests
{
    // Over the largest glyph slot that sits in a line of text, under the smallest avatar.
    const double LargestMark = 24;

    [Fact]
    public void EveryMark_HoldsItsSizeInARow()
    {
        var shrinkable = Marks(HouseStylesheet.Read()).Where(mark => !mark.Holds).Select(mark => mark.Selector).ToArray();

        Assert.True(shrinkable.Length == 0,
            $"A row squeezes these marks when the text beside them is long; declare flex: 0 0 auto on {string.Join(", ", shrinkable)}.");
    }

    [Theory]
    [InlineData(".ns-status-dot")]
    [InlineData(".ns-place-swatch")]
    [InlineData(".ns-bar-chart-swatch")]
    public void TheSweep_FindsTheMark_AndItHolds(string selector)
    {
        Assert.True(Assert.Single(Marks(HouseStylesheet.Read()), mark => mark.Selector == selector).Holds);
    }

    [Theory]
    [InlineData(".m { width: 0.75rem; height: 0.75rem; }")]
    [InlineData(".m { inline-size: 10px; block-size: 10px; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: 1; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: 0 1 auto; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: 0 10px; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: none; flex-shrink: 1; }")]
    [InlineData(".m { width: 10px; } .m { height: 10px; }")]
    [InlineData(".m { width: 10px; height: 10px; } @media (max-width: 600px) { .m { flex: none; } }")]
    [InlineData("@media (max-width: 600px) { .m { width: 10px; height: 10px; } }")]
    public void AMarkARowMayShrink_IsFlagged(string css)
    {
        Assert.Contains(Marks(css), mark => mark.Selector == ".m" && !mark.Holds);
    }

    [Theory]
    [InlineData(".m { width: 0.75rem; height: 0.75rem; flex: 0 0 auto; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: none; }")]
    [InlineData(".m { width: 10px; height: 10px; flex-shrink: 0; }")]
    [InlineData(".m, .n { flex: none; } .m { width: 10px; height: 10px; }")]
    [InlineData(".m { width: 10px; height: 10px; flex: none; } @media (max-width: 600px) { .m { width: 8px; height: 8px; } }")]
    public void AMarkThatHolds_IsNotFlagged(string css)
    {
        var marks = Marks(css);

        Assert.NotEmpty(marks);
        Assert.All(marks, mark => Assert.True(mark.Holds));
    }

    [Theory]
    [InlineData(".m { position: absolute; width: 1px; height: 1px; }")]
    [InlineData(".m { width: 40px; height: 40px; }")]
    [InlineData(".m { width: 100%; height: 10px; }")]
    [InlineData(".m { justify-self: center; width: 10px; height: 10px; }")]
    [InlineData("::-webkit-scrollbar { width: 0.5rem; height: 0.5rem; }")]
    public void WhatNoRowShrinks_OrIsNoSmallMark_IsLeftAlone(string css)
    {
        Assert.Empty(Marks(css));
    }

    [Theory]
    [InlineData("width", "0.75rem")]
    [InlineData("height", "0.75rem")]
    [InlineData("border-radius", "50%")]
    [InlineData("border", "1px solid var(--mud-palette-table-lines)")]
    public void ThePlacesDot_IsRoundWithAThinBorder(string property, string value)
    {
        Assert.Equal(value, PlaceSwatch()[property]);
    }

    [Fact]
    public void ThePlacesDot_LeavesItsColourToThePage()
    {
        Assert.DoesNotContain(PlaceSwatch().Keys, property => property.StartsWith("background", StringComparison.Ordinal));
    }

    static Dictionary<string, string> PlaceSwatch()
    {
        return Merge(Rules(HouseStylesheet.Read()).Where(rule => rule.Selector == ".ns-place-swatch"));
    }

    /// <summary>Each selector that draws a mark, once per at-rule it is written under, read with
    /// what the sheet declares for it outside any.</summary>
    static List<(string Selector, bool Holds)> Marks(string css)
    {
        var rules = Rules(css).ToList();

        return rules
            .Select(rule => (rule.Context, rule.Selector))
            .Distinct()
            .Select(key => (key.Selector, Declared: Merge(rules
                .Where(rule => rule.Selector == key.Selector && (rule.Context.Length == 0 || rule.Context == key.Context))
                .OrderBy(rule => rule.Context.Length > 0))))
            .Where(rule => IsMark(rule.Selector, rule.Declared))
            .Select(rule => (rule.Selector, rule.Declared.GetValueOrDefault("flex-shrink") == "0"))
            .ToList();
    }

    // Out of flow nothing shrinks it, and only a grid item answers to justify-self.
    static bool IsMark(string selector, Dictionary<string, string> declared)
    {
        return IsSmall(declared.GetValueOrDefault("width"))
            && IsSmall(declared.GetValueOrDefault("height"))
            && declared.GetValueOrDefault("position") is not ("absolute" or "fixed")
            && !declared.ContainsKey("justify-self")
            && !selector.Contains("::-webkit-scrollbar", StringComparison.Ordinal);
    }

    static bool IsSmall(string? length)
    {
        var match = Regex.Match(length ?? string.Empty, @"^(\d*\.?\d+)(px|rem|em)$");

        if (!match.Success)
        {
            return false;
        }

        var pixels = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * (match.Groups[2].Value == "px" ? 1 : 16);

        return pixels is > 0 and <= LargestMark;
    }

    /// <summary>The last value of each property, the logical sizes under their physical names and
    /// the flex shorthand as the flex-shrink it sets.</summary>
    static Dictionary<string, string> Merge(IEnumerable<(string Context, string Selector, string Body)> rules)
    {
        var declared = new Dictionary<string, string>();

        foreach (var parts in rules.SelectMany(rule => rule.Body.Split(';')).Select(declaration => declaration.Split(':', 2)))
        {
            if (parts.Length < 2)
            {
                continue;
            }

            var value = parts[1].Replace("!important", string.Empty, StringComparison.Ordinal).Trim();

            switch (parts[0].Trim())
            {
                case "inline-size":
                    declared["width"] = value;
                    break;
                case "block-size":
                    declared["height"] = value;
                    break;
                case "flex":
                    declared["flex-shrink"] = Shrink(value);
                    break;
                case var property:
                    declared[property] = value;
                    break;
            }
        }

        return declared;
    }

    // The shorthand's second bare number; left out, it is 1.
    static string Shrink(string flex)
    {
        if (flex == "none")
        {
            return "0";
        }

        return flex.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .ElementAtOrDefault(1) ?? "1";
    }

    static IEnumerable<(string Context, string Selector, string Body)> Rules(string css)
    {
        var open = new List<string>();

        foreach (var match in Regex.Matches(Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"([^{}]*)([{}])").Cast<Match>())
        {
            var text = match.Groups[1].Value;

            if (match.Groups[2].Value == "{")
            {
                open.Add(Regex.Replace(text[(text.LastIndexOf(';') + 1)..], @"\s+", " ").Trim());
                continue;
            }

            var prelude = open[^1];
            open.RemoveAt(open.Count - 1);

            if (prelude.StartsWith('@'))
            {
                continue;
            }

            foreach (var selector in Regex.Split(prelude, @",(?![^()]*\))"))
            {
                yield return (string.Join(" ", open), selector.Trim(), text);
            }
        }
    }
}
