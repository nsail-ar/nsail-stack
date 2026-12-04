// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The open row in column mode top-aligns its cells (ui/hosts.md). bUnit lays out no
/// boxes, so the rule is read off the stylesheet the app ships.</summary>
public sealed class EditorRowTopAlignTests
{
    [Fact]
    public void TheOpenRowsCellTopAlignsFromTheColumnContainerUp()
    {
        var css = HouseStylesheet.Read();

        Assert.Contains(
            """
            @container (min-width: 740px) {
                .ns-table .mud-table-cell.ns-cell-editing:has(.mud-input-control:not(.ns-form-check, .ns-record-state)) {
                    vertical-align: top;
                }
            }
            """,
            css,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NoRuleTopAlignsACellThatIsNotTheOpenRows()
    {
        var css = HouseStylesheet.Read();

        foreach (Match rule in Regex.Matches(css, @"(?<sel>[^{}]+)\{(?<body>[^{}]*vertical-align:\s*top[^{}]*)\}"))
        {
            var selector = rule.Groups["sel"].Value;

            if (selector.Contains("mud-table-cell", StringComparison.Ordinal))
            {
                Assert.Contains("ns-cell-editing", selector, StringComparison.Ordinal);
            }
        }
    }
}
