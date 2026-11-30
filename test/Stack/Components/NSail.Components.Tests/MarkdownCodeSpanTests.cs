// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>nsail#4660 — a code span in a rendered document is the line a reader copies: one
/// that fits its column is laid out whole, and only one wider than the column breaks, inside its
/// own box. Read off the stylesheet: bUnit lays out no line boxes.</summary>
public sealed class MarkdownCodeSpanTests
{
    [Fact]
    public void A_span_is_one_atomic_box_so_it_moves_whole_to_the_next_line_instead_of_breaking()
    {
        var rule = Rule(HouseStylesheet.Read(), ".ns-markdown code {");

        Assert.Contains("display: inline-block;", rule);
    }

    // nowrap would keep a span whole by letting one wider than the column overflow it, the
    // sideways scroll the document body refuses (.ns-markdown img states the same column).
    [Fact]
    public void A_span_wider_than_its_column_is_capped_at_it_and_breaks_inside_its_box()
    {
        var rule = Rule(HouseStylesheet.Read(), ".ns-markdown code {");

        Assert.Contains("max-width: 100%;", rule);
        Assert.Contains("box-sizing: border-box;", rule);
        Assert.Contains("overflow-wrap: anywhere;", rule);
        Assert.DoesNotContain("nowrap", rule);
        Assert.DoesNotContain("overflow:", rule);
    }

    [Fact]
    public void A_span_keeps_its_monospace_face_raised_ground_and_border()
    {
        var rule = Rule(HouseStylesheet.Read(), ".ns-markdown code {");

        Assert.Contains("font-family: ui-monospace,", rule);
        Assert.Contains("background-color: var(--mud-palette-background-gray);", rule);
        Assert.Contains("border: 1px solid var(--mud-palette-lines-default);", rule);
    }

    static string Rule(string css, string selector)
    {
        var start = css.IndexOf("\n" + selector, StringComparison.Ordinal);
        Assert.True(start >= 0, $"ns-mud.css no longer carries '{selector}'.");

        return css[start..css.IndexOf('}', start)];
    }
}
