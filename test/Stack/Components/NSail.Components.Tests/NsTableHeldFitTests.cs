// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>ns.js marks the outer box of a table before it fits it and leaves the holding to the
/// stylesheet, so the mark is worth nothing without these rules.</summary>
public sealed class NsTableHeldFitTests
{
    [Fact]
    public void AHeldTableKeepsTheHeightItIsGiven()
    {
        Assert.Contains(
            """
            [data-ns-held] {
                height: var(--ns-held) !important;
                min-height: var(--ns-held) !important;
                max-height: var(--ns-held) !important;
            }
            """.ReplaceLineEndings("\n"),
            HouseStylesheet.Read());
    }

    [Fact]
    public void AHeldTablesContainerDrawsNoScrollbarItDidNotHave()
    {
        Assert.Contains(
            """
            [data-ns-held=""] .mud-table-container {
                overflow-y: hidden !important;
            }
            """.ReplaceLineEndings("\n"),
            HouseStylesheet.Read());
    }
}
