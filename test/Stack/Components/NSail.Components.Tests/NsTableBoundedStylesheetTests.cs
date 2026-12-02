// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>NsTable MaxHeight is a stylesheet mechanism bUnit paints nothing of: the bound is one
/// declaration, and a paged grid stacked as cards is released from it in each of the two queries
/// that stack a table and nowhere else.</summary>
public sealed class NsTableBoundedStylesheetTests
{
    [Fact]
    public void TheBoundReadsThePropertyThePageSets()
    {
        var rules = BoundedRules(HouseStylesheet.Read());
        var bound = rules.Single(rule => rule.Query.Length == 0);

        Assert.Equal(".ns-table-bounded", bound.Selector);
        Assert.Contains("max-height: var(--ns-table-max-height);", bound.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStackedPagedGridIsReleasedFromTheBoundOnlyUnderTheStackingQueries()
    {
        var releases = BoundedRules(HouseStylesheet.Read()).Where(rule => rule.Query.Length > 0).ToList();

        Assert.Equal(["@media (max-width: 960px)", "@container (max-width: 739.98px)"], releases.Select(rule => rule.Query));

        foreach (var release in releases)
        {
            Assert.Contains(".ns-table-pages.mud-sm-table.ns-table-bounded", release.Selector, StringComparison.Ordinal);
            Assert.Contains(".ns-table-loading-host.ns-table-bounded:has(> .ns-table-pages.mud-sm-table)", release.Selector, StringComparison.Ordinal);
            Assert.Contains("max-height: none;", release.Body, StringComparison.Ordinal);
        }
    }

    /// <summary>Every rule whose selector names ns-table-bounded, with the at-rule it sits in
    /// (empty at the top level).</summary>
    static List<(string Query, string Selector, string Body)> BoundedRules(string css)
    {
        var stripped = Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        var found = new List<(string Query, string Selector, string Body)>();
        var open = new List<(string Prelude, int Body, bool Wanted)>();
        var start = 0;

        for (var i = 0; i < stripped.Length; i++)
        {
            if (stripped[i] == '{')
            {
                var prelude = Regex.Replace(stripped[start..i].Trim(), @"\s+", " ");

                open.Add((prelude, i + 1, prelude.Contains("ns-table-bounded", StringComparison.Ordinal)));
                start = i + 1;
            }
            else if (stripped[i] == '}')
            {
                Assert.NotEmpty(open);

                var block = open[^1];
                open.RemoveAt(open.Count - 1);

                if (block.Wanted && !block.Prelude.StartsWith('@'))
                {
                    found.Add((open.Count == 0 ? string.Empty : open[^1].Prelude, block.Prelude, stripped[block.Body..i]));
                }

                start = i + 1;
            }
            else if (stripped[i] == ';')
            {
                start = i + 1;
            }
        }

        Assert.Empty(open);

        return found;
    }
}
