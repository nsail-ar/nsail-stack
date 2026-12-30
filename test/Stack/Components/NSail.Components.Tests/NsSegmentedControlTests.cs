// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using NSail.Icons;

namespace NSail.Components.Tests;

/// <summary>The segmented control's markup and what it reports; its keys, its widths and its paint
/// are NsSegmentedControlBrowserTests'.</summary>
public sealed class NsSegmentedControlTests : BunitContext
{
    static readonly NsSegment<string>[] Four =
    [
        new("list", "Lista") { Icon = NsIcons.Menu },
        new("timeline", "Cronograma") { Icon = NsIcons.Calendar },
        new("board", "Tablero"),
        new("map", "Mapa"),
    ];

    readonly List<string> _reports = [];

    IRenderedComponent<NsSegmentedControl<string>> Control(int options = 4, string value = "list", NsBreakpoint? breakpoint = null)
    {
        return Render<NsSegmentedControl<string>>(ps =>
        {
            ps.Add(p => p.Label, "Vista")
                .Add(p => p.Options, Four[..options])
                .Add(p => p.Value, value)
                .Add(p => p.ValueChanged, _reports.Add);

            if (breakpoint is not null)
            {
                ps.Add(p => p.Breakpoint, breakpoint.Value);
            }
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryOptionIsDrawn_InItsOrder_AndOnePicked(int options)
    {
        var cut = Control(options, "timeline");

        Assert.Equal(Four[..options].Select(o => o.Label), cut.FindAll("[role=radio]").Select(o => o.TextContent.Trim()));
        Assert.Equal("Cronograma", Assert.Single(cut.FindAll("[role=radio][aria-checked=true]")).TextContent.Trim());
        Assert.Equal(options - 1, cut.FindAll("[role=radio][aria-checked=false]").Count);
        Assert.Equal(2, cut.FindAll("[role=radio] svg").Count);
    }

    [Fact]
    public void AnotherOptionReportsItsValueOnce_AndThePickedOneNothing()
    {
        var cut = Control();

        cut.FindAll("[role=radio]")[0].Click();
        Assert.Empty(_reports);

        cut.FindAll("[role=radio]")[2].Click();
        Assert.Equal(["board"], _reports);
    }

    [Fact]
    public void ThePickIsTheCallers()
    {
        var cut = Control();
        cut.FindAll("[role=radio]")[1].Click();

        Assert.Equal("Lista", cut.Find("[aria-checked=true]").TextContent.Trim());

        cut.Render(ps => ps.Add(p => p.Value, "timeline"));

        Assert.Equal("Cronograma", cut.Find("[aria-checked=true]").TextContent.Trim());
    }

    [Fact]
    public void TheGroupAndEachOptionAreNamed_AndTheOptionsAreNativeButtons()
    {
        var cut = Control();

        Assert.Equal("Vista", cut.Find("[role=radiogroup]").GetAttribute("aria-label"));
        Assert.All(cut.FindAll("[role=radio]"), option =>
        {
            Assert.Equal("BUTTON", option.TagName);
            Assert.Equal("button", option.GetAttribute("type"));
        });
        Assert.Equal(Four.Select(o => o.Label), cut.FindAll("[role=radio]").Select(o => o.GetAttribute("aria-label")));
    }

    [Theory]
    [InlineData("board", "Tablero")]
    [InlineData("none of them", "Lista")]
    public void TheOneTabStop_IsThePicked_OrTheFirstWhereNoneIs(string value, string stop)
    {
        var cut = Control(value: value);

        Assert.Equal(stop, Assert.Single(cut.FindAll("[tabindex='0']")).TextContent.Trim());
        Assert.Equal(3, cut.FindAll("[tabindex='-1']").Count);
    }

    [Fact]
    public void AWidthNamed_HidesTheWordsOfTheOptionsWithAnIcon_AndNoOther()
    {
        Assert.Empty(Control().FindAll(".d-c-none"));
        Assert.Equal(["Lista", "Cronograma"], Control(breakpoint: NsBreakpoint.Md).FindAll(".d-c-none.d-c-md-inline").Select(l => l.TextContent));
    }

    [Fact]
    public void Never_DrawsTheIconAlone_AndTheOptionKeepsItsName()
    {
        var options = Control(breakpoint: NsBreakpoint.Never).FindAll("[role=radio]");

        Assert.Equal(["", "", "Tablero", "Mapa"], options.Select(o => o.TextContent.Trim()));
        Assert.Equal("Lista", options[0].GetAttribute("aria-label"));

        // An empty label would still take the gap beside the glyph and push it off centre.
        Assert.Empty(options[0].QuerySelectorAll(".ns-button-label"));
    }
}
