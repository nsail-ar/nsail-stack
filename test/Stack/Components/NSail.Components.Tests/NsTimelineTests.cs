// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor.Services;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>Rows of bars over days: every position is a grid line counted in days and rows, a
/// drop is reported and never applied, and a colour reaches a style only through NsColorText.</summary>
public sealed class NsTimelineTests : BunitContext
{
    // Ten days, the 1st to the 10th: the track's tenths are its days.
    static readonly DateOnly First = new(2026, 12, 1);
    static readonly DateOnly Last = new(2026, 12, 10);

    readonly List<NsTimelineMove> _moved = [];

    public NsTimelineTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<LanguageProvider>();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.GetRequiredService<LanguageProvider>().Current = "en";
    }

    static NsTimelineItem Item(string id, int from, int to)
    {
        return new NsTimelineItem(id, id.ToUpperInvariant(), First.AddDays(from), First.AddDays(to));
    }

    IRenderedComponent<NsTimeline> Timeline(
        IReadOnlyList<NsTimelineGroup> groups,
        IReadOnlyList<NsTimelineLink>? links = null,
        DateOnly? now = null,
        bool clicks = false,
        bool moves = false)
    {
        return Render<NsTimeline>(p =>
        {
            p.Add(x => x.From, First)
                .Add(x => x.To, Last)
                .Add(x => x.Groups, groups)
                .Add(x => x.Links, links)
                .Add(x => x.Now, now);

            if (clicks)
            {
                p.Add(x => x.OnClick, (NsTimelineItem _) => { });
            }

            if (moves)
            {
                p.Add(x => x.OnMove, (NsTimelineMove move) => _moved.Add(move));
            }
        });
    }

    // The day under a pointer at clientX, as the browser would measure it against a track ten
    // days wide.
    void Measures(double clientX, double fraction)
    {
        JSInterop.Setup<double>("nsapp.fractionAcross", i => Equals(i.Arguments[1], clientX)).SetResult(fraction);
    }

    [Fact]
    public void EachItem_DrawsInItsOwnRow_FromItsFirstDayToItsLastInclusive_UnderItsHeader()
    {
        var cut = Timeline(
        [
            new("Diseño", [Item("a", 0, 2), Item("b", 3, 3)]),
            new("Obra", [Item("c", 5, 9)]),
        ]);

        var groups = cut.FindAll(".ns-timeline-group");
        Assert.Equal(["Diseño", "Obra"], groups.Select(g => g.TextContent.Trim()));
        Assert.Equal(["grid-row: 3 / span 3", "grid-row: 6 / span 2"], groups.Select(g => g.GetAttribute("style")));

        Assert.Equal(["A", "B", "C"], cut.FindAll(".ns-timeline-label").Select(l => l.TextContent));

        // Day i starts at grid line i + 2; a bar through day j ends at line j + 3.
        Assert.Equal(
            ["grid-column: 2 / 5; grid-row: 4", "grid-column: 5 / 6; grid-row: 5", "grid-column: 7 / 12; grid-row: 7"],
            cut.FindAll(".ns-timeline-bar").Select(b => b.GetAttribute("style")));
    }

    [Fact]
    public void TheScale_NamesEveryDayAndItsMonth()
    {
        var cut = Timeline([]);

        Assert.Equal(
            Enumerable.Range(1, 10).Select(d => d.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            cut.FindAll(".ns-timeline-day").Select(d => d.TextContent));
        Assert.Equal("grid-column: 2 / 12", cut.Find(".ns-timeline-month").GetAttribute("style"));
    }

    IRenderedComponent<NsTimeline> Scaled(NsTimelineScale scale, DateOnly from, DateOnly to, params NsTimelineItem[] items)
    {
        return Render<NsTimeline>(p => p
            .Add(x => x.Scale, scale)
            .Add(x => x.From, from)
            .Add(x => x.To, to)
            .Add(x => x.Now, First.AddDays(8))
            .Add(x => x.Groups, [new NsTimelineGroup(null, items)])
            .Add(x => x.Links, [new NsTimelineLink("a", "m")])
            .Add(x => x.OnMove, (NsTimelineMove move) => _moved.Add(move)));
    }

    /// <summary>From Thursday the 3rd: the week the range cuts is named by its first day drawn, the
    /// rest by their Mondays.</summary>
    [Fact]
    public void InWeeks_TheScaleNamesEachWeekByItsFirstDay_UnderItsMonth()
    {
        var cut = Scaled(NsTimelineScale.Weeks, new(2026, 12, 3), new(2027, 1, 5));

        var weeks = cut.FindAll(".ns-timeline-week");
        Assert.Equal(["3", "7", "14", "21", "28", "4"], weeks.Select(w => w.TextContent));
        Assert.Equal(
            ["grid-column: 2 / 6", "grid-column: 6 / 13", "grid-column: 13 / 20", "grid-column: 20 / 27", "grid-column: 27 / 34", "grid-column: 34 / 36"],
            weeks.Select(w => w.GetAttribute("style")));
        Assert.Equal(["grid-column: 2 / 31", "grid-column: 31 / 36"], cut.FindAll(".ns-timeline-month").Select(m => m.GetAttribute("style")));
        Assert.Empty(cut.FindAll(".ns-timeline-day"));
    }

    [Fact]
    public void InMonths_TheScaleNamesTheMonthsAlone()
    {
        var cut = Scaled(NsTimelineScale.Months, new(2026, 12, 3), new(2027, 1, 5));

        Assert.Equal(2, cut.FindAll(".ns-timeline-month").Count);
        Assert.Empty(cut.FindAll(".ns-timeline-week"));
        Assert.Empty(cut.FindAll(".ns-timeline-day"));
    }

    /// <summary>The same days in the three; the rows start one up where the scale has one row less.</summary>
    [Theory]
    [InlineData(NsTimelineScale.Days, 3)]
    [InlineData(NsTimelineScale.Weeks, 3)]
    [InlineData(NsTimelineScale.Months, 2)]
    public void InEveryScale_WhatIsDrawnKeepsItsDays(NsTimelineScale scale, int row)
    {
        var cut = Scaled(scale, First, Last, Item("a", 0, 2), Item("m", 5, 5) with { Mark = true });

        Assert.Equal($"grid-column: 2 / 5; grid-row: {row}", cut.Find(".ns-timeline-bar").GetAttribute("style"));
        Assert.Equal($"grid-column: 7 / 8; grid-row: {row + 1}", cut.Find(".ns-timeline-mark").GetAttribute("style"));
        Assert.Equal($"grid-column: 2 / -1; grid-row: {row} / -1", cut.Find(".ns-timeline-links").GetAttribute("style"));
        Assert.Equal("M 3 0.5 H 5.2 V 1.5 H 5.5", cut.Find(".ns-timeline-link").GetAttribute("d"));
        Assert.Equal("grid-column: 10", cut.Find(".ns-timeline-now").GetAttribute("style"));
    }

    [Theory]
    [InlineData(NsTimelineScale.Days, true)]
    [InlineData(NsTimelineScale.Weeks, true)]
    [InlineData(NsTimelineScale.Months, false)]
    public void AMovableItem_DragsInDaysAndWeeks_AndNotInMonths(NsTimelineScale scale, bool drags)
    {
        var cut = Scaled(scale, First, Last, Item("a", 2, 4) with { Movable = true });

        var bar = cut.Find(".ns-timeline-bar");
        Assert.Equal(drags ? "true" : null, bar.GetAttribute("draggable"));
        Assert.Equal(drags, bar.ClassList.Contains("ns-timeline-movable"));

        if (!drags)
        {
            Assert.Throws<MissingEventHandlerException>(() => bar.DragStart());
            Assert.Throws<MissingEventHandlerException>(() => cut.Find(".ns-timeline-track").Drop());
        }
    }

    [Fact]
    public void TheScroller_IsTheTimelinesOwn_AndNoPositionIsAPixel()
    {
        var cut = Timeline([new(null, [Item("a", 0, 2)])], [new("a", "a")], now: First);

        Assert.Equal("ns-timeline", cut.Find(".ns-timeline-seat > div").ClassName);
        Assert.Equal("--ns-timeline-days: 10; --ns-timeline-rows: repeat(1, var(--ns-timeline-row))", cut.Find(".ns-timeline-grid").GetAttribute("style"));
        Assert.DoesNotContain("px", cut.Markup);
    }

    [Fact]
    public void AGroupWithNoLabel_DrawsNoHeader()
    {
        var cut = Timeline([new(" ", [Item("a", 0, 2)])]);

        Assert.Empty(cut.FindAll(".ns-timeline-group"));
        Assert.Equal("grid-column: 2 / 5; grid-row: 3", cut.Find(".ns-timeline-bar").GetAttribute("style"));
    }

    [Fact]
    public void AnItemOutsideTheRange_KeepsItsRowAndDrawsNothing_AndOnePastAnEdgeIsCut()
    {
        var cut = Timeline([new(null, [Item("gone", -5, -1), Item("cut", -2, 12)])]);

        Assert.Equal(2, cut.FindAll(".ns-timeline-label").Count);

        var bar = Assert.Single(cut.FindAll(".ns-timeline-bar"));
        Assert.Equal("grid-column: 2 / 12; grid-row: 4", bar.GetAttribute("style"));
        Assert.Contains("ns-timeline-cut-start", bar.ClassList);
        Assert.Contains("ns-timeline-cut-end", bar.ClassList);
    }

    [Fact]
    public void AMark_DrawsOnItsDayAndNoBar()
    {
        var cut = Timeline([new(null, [Item("m", 4, 8) with { Mark = true }])]);

        Assert.Empty(cut.FindAll(".ns-timeline-bar"));
        Assert.Equal("grid-column: 6 / 7; grid-row: 3", cut.Find(".ns-timeline-mark").GetAttribute("style"));
    }

    [Fact]
    public void ASolidAndADashedLink_DrawApart_FromOneEndToTheOtherStart()
    {
        var cut = Timeline(
            [new(null, [Item("a", 0, 2), Item("b", 4, 6), Item("m", 8, 8) with { Mark = true }])],
            [new("a", "b"), new("b", "m", NsTimelineLinkStyle.Dashed)]);

        var links = cut.FindAll(".ns-timeline-link");

        Assert.Equal(2, links.Count);
        Assert.DoesNotContain("ns-timeline-link-dashed", links[0].ClassList);
        Assert.Contains("ns-timeline-link-dashed", links[1].ClassList);

        // In the links' units: a's end is day 2's far edge (3), b's start day 4's near edge (4);
        // a mark is joined at its middle.
        Assert.Equal("M 3 0.5 H 3.7 V 1.5 H 4", links[0].GetAttribute("d"));
        Assert.Equal("M 7 1.5 H 8.2 V 2.5 H 8.5", links[1].GetAttribute("d"));
        Assert.Equal("0 0 10 3", cut.Find(".ns-timeline-links").GetAttribute("viewBox"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("gone")]
    [InlineData("before")]
    public void ALinkWhoseEitherEndIsNotDrawn_DrawsNothing(string other)
    {
        var cut = Timeline(
            [new(null, [Item("a", 3, 4), Item("gone", -4, -2), Item("before", -3, 1)])],
            [new("a", other), new(other, "a")]);

        // "before" starts outside the range, so a link INTO it has no start to reach; one out of
        // it still leaves from its drawn end.
        var expected = other == "before" ? 1 : 0;

        Assert.Equal(expected, cut.FindAll(".ns-timeline-link").Count);
    }

    [Fact]
    public void Now_DrawsTheTodayLineOnItsDay_AndNullDrawsNone()
    {
        var cut = Timeline([new(null, [Item("a", 0, 2)])], now: First.AddDays(3));

        Assert.Equal("grid-column: 5", cut.Find(".ns-timeline-now").GetAttribute("style"));

        cut.Render(p => p.Add(x => x.Now, null));

        Assert.Empty(cut.FindAll(".ns-timeline-now"));

        cut.Render(p => p.Add(x => x.Now, Last.AddDays(1)));

        Assert.Empty(cut.FindAll(".ns-timeline-now"));
    }

    IRenderedComponent<NsTimeline> Tinted(NsTimelineScale scale, DateOnly to, params (DateOnly Day, NsTimeTint Tint)[] tints)
    {
        return Render<NsTimeline>(p => p
            .Add(x => x.Scale, scale)
            .Add(x => x.From, new DateOnly(2026, 12, 28))
            .Add(x => x.To, to)
            .Add(x => x.Groups, [new NsTimelineGroup("Obra", [new NsTimelineItem("a", "A", new(2026, 12, 29), new(2027, 1, 2))])])
            .Add(x => x.Tints, tints.ToDictionary(t => t.Day, t => t.Tint)));
    }

    static readonly DateOnly NewYear = new(2027, 1, 1);

    [Theory]
    [InlineData(NsTimelineScale.Days)]
    [InlineData(NsTimelineScale.Weeks)]
    [InlineData(NsTimelineScale.Months)]
    public void ATintedDay_WearsItsColourInItsColumn_AndOneOutsideTheRangeDrawsNothing(NsTimelineScale scale)
    {
        var cut = Tinted(scale, new(2027, 1, 6),
            (NewYear, new("#7986cb", "New Year")),
            (new(2027, 1, 3), new("grey")),
            (new(2026, 12, 27), new("grey", "Before")),
            (new(2027, 1, 7), new("grey", "After")));

        Assert.Equal(
            ["grid-column: 6; --ns-timeline-tint: #7986cb", "grid-column: 8; --ns-timeline-tint: grey"],
            cut.FindAll(".ns-timeline-tint").Select(t => t.GetAttribute("style")));
        Assert.DoesNotContain("Before", cut.Markup);
        Assert.DoesNotContain("After", cut.Markup);
    }

    /// <summary>The wash and the groups' ground share a layer, where the later one is on top.</summary>
    [Fact]
    public void ATintedDay_IsDrawnAfterTheRows()
    {
        var cut = Tinted(NsTimelineScale.Days, new(2027, 1, 6), (NewYear, new("grey")));

        var drawn = cut.Find(".ns-timeline-grid").Children.Select(e => e.ClassName).ToList();

        Assert.True(drawn.IndexOf("ns-timeline-tint") > drawn.LastIndexOf("ns-timeline-group"));
        Assert.True(drawn.IndexOf("ns-timeline-tint") > drawn.LastIndexOf("ns-timeline-track"));
    }

    [Fact]
    public void ATintedDaysName_IsSaidAfterItsFullDate_OnHoverAndToAScreenReader()
    {
        var cut = Tinted(NsTimelineScale.Days, new(2027, 1, 6),
            (NewYear, new("grey", "New Year")),
            (new(2027, 1, 2), new("grey")),
            (new(2027, 1, 3), new("grey", " ")));

        var days = cut.FindAll(".ns-timeline-day");

        Assert.Equal("Friday, January 1, 2027 · New Year", days[4].GetAttribute("title"));
        Assert.Equal("Friday, January 1, 2027 · New Year", days[4].QuerySelector(".ns-timeline-spoken")!.TextContent);
        Assert.Equal("1", days[4].QuerySelector("[aria-hidden=true]")!.TextContent);

        // A day with no name, or a blank one, is written as one with no tint.
        Assert.Equal("Thursday, December 31, 2026", days[3].GetAttribute("title"));
        Assert.Equal("Saturday, January 2, 2027", days[5].GetAttribute("title"));
        Assert.Equal("Sunday, January 3, 2027", days[6].GetAttribute("title"));
        Assert.All([days[3], days[5], days[6]], day => Assert.Empty(day.Children));
        Assert.Single(cut.FindAll(".ns-timeline-spoken"));
        Assert.All(cut.FindAll(".ns-timeline-month"), month => Assert.Null(month.GetAttribute("title")));
    }

    /// <summary>Weeks draw no date for the day itself, so its week's says it, once when the day is
    /// the one that names the week.</summary>
    [Fact]
    public void InWeeks_TheWeeksDateSaysItsNamedDays()
    {
        var cut = Tinted(NsTimelineScale.Weeks, new(2027, 1, 12),
            (NewYear, new("grey", "New Year")), (new(2027, 1, 4), new("grey", "Closed")));

        var weeks = cut.FindAll(".ns-timeline-week");
        string[] said =
        [
            "Monday, December 28, 2026\nFriday, January 1, 2027 · New Year",
            "Monday, January 4, 2027 · Closed",
            "Monday, January 11, 2027",
        ];

        Assert.Equal(said, weeks.Select(w => w.GetAttribute("title")));
        Assert.Equal(said[..2], cut.FindAll(".ns-timeline-week .ns-timeline-spoken").Select(s => s.TextContent));
        Assert.Equal("11", weeks[2].TextContent);
    }

    [Fact]
    public void InMonths_TheMonthSaysItsNamedDays()
    {
        var cut = Tinted(NsTimelineScale.Months, new(2027, 1, 12), (NewYear, new("grey", "New Year")));

        var months = cut.FindAll(".ns-timeline-month");

        Assert.Equal([null, "Friday, January 1, 2027 · New Year"], months.Select(m => m.GetAttribute("title")));
        Assert.Equal("Friday, January 1, 2027 · New Year", cut.Find(".ns-timeline-spoken").TextContent);
        Assert.Equal("January 2027", months[1].QuerySelector("span")!.TextContent);
    }

    [Fact]
    public void ATintsColour_ReachesTheStyleOnlyThroughNsColorText_AndTheDayStillSaysItsName()
    {
        var cut = Tinted(NsTimelineScale.Days, new(2027, 1, 6), (NewYear, new("red;background:url(//x)", "New Year")));

        Assert.DoesNotContain("url(", cut.Markup);
        Assert.DoesNotContain("--ns-timeline-tint", cut.Markup);
        Assert.Equal("Friday, January 1, 2027 · New Year", cut.FindAll(".ns-timeline-day")[4].GetAttribute("title"));
    }

    [Fact]
    public void WithNoTints_NoDayWearsAWash_AndEachSaysItsDateAlone()
    {
        var cut = Timeline([new("Obra", [Item("a", 0, 2)])]);

        Assert.Empty(cut.FindAll(".ns-timeline-tint"));
        Assert.Empty(cut.FindAll(".ns-timeline-spoken"));
        Assert.Null(cut.Find(".ns-timeline-month").GetAttribute("title"));
        Assert.Equal("Tuesday, December 1, 2026", cut.Find(".ns-timeline-day").GetAttribute("title"));
    }

    async Task Drag(IRenderedComponent<NsTimeline> cut, double grabX, double dropX, string drop = ".ns-timeline-track")
    {
        var bar = cut.Find(".ns-timeline-bar");
        await cut.InvokeAsync(() => bar.DragStart(new DragEventArgs { ClientX = grabX }));

        var target = cut.Find(drop);
        await cut.InvokeAsync(() => target.Drop(new DragEventArgs { ClientX = dropX }));
    }

    /// <summary>Grabbed on its second day (day 3), dropped on day 6: its first day moves three
    /// days, from the 3rd to the 6th. The timeline itself draws it where it was.</summary>
    [Fact]
    public async Task ADrop_ReportsTheItemAndTheDayItsFirstDayFallsOn()
    {
        Measures(100, 0.35);
        Measures(200, 0.65);

        var item = Item("a", 2, 4) with { Movable = true };
        var cut = Timeline([new(null, [item])], moves: true);

        await Drag(cut, 100, 200);

        Assert.Equal([new NsTimelineMove(item, First.AddDays(5))], _moved);
        Assert.Equal("grid-column: 4 / 7; grid-row: 3", cut.Find(".ns-timeline-bar").GetAttribute("style"));
    }

    /// <summary>The browser's answer to the grab is a round trip away, and a quick drag is dropped
    /// and over before it comes.</summary>
    [Fact]
    public async Task ADropBeforeTheGrabIsMeasured_ReportsTheMove()
    {
        var grabbed = JSInterop.Setup<double>("nsapp.fractionAcross", i => Equals(i.Arguments[1], 100d));
        Measures(200, 0.65);

        var item = Item("a", 2, 4) with { Movable = true };
        var cut = Timeline([new(null, [item])], moves: true);

        var grab = cut.InvokeAsync(() => cut.Find(".ns-timeline-bar").DragStartAsync(new DragEventArgs { ClientX = 100 }));
        var drop = cut.InvokeAsync(() => cut.Find(".ns-timeline-track").DropAsync(new DragEventArgs { ClientX = 200 }));
        await cut.InvokeAsync(() => cut.Find(".ns-timeline-bar").DragEndAsync(new DragEventArgs()));
        Assert.Empty(_moved);

        grabbed.SetResult(0.35);
        await Task.WhenAll(grab, drop);

        Assert.Equal([new NsTimelineMove(item, First.AddDays(5))], _moved);
    }

    [Fact]
    public async Task ADropOnTheBarItself_IsADropOnItsRow()
    {
        Measures(100, 0.25);
        Measures(200, 0.45);

        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }])], moves: true);

        await Drag(cut, 100, 200, ".ns-timeline-bar");

        Assert.Equal(First.AddDays(4), Assert.Single(_moved).Day);
    }

    [Fact]
    public async Task ADropOnItsOwnDay_ReportsNothing()
    {
        Measures(100, 0.35);
        Measures(200, 0.39);

        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }])], moves: true);

        await Drag(cut, 100, 200);

        Assert.Empty(_moved);
    }

    [Fact]
    public async Task ADropOnAnotherRow_ReportsNothing()
    {
        Measures(100, 0.35);
        Measures(200, 0.65);

        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }, Item("b", 0, 1) with { Movable = true }])], moves: true);

        var bar = cut.Find(".ns-timeline-bar");
        await cut.InvokeAsync(() => bar.DragStart(new DragEventArgs { ClientX = 100 }));

        var other = cut.FindAll(".ns-timeline-track")[1];
        await cut.InvokeAsync(() => other.Drop(new DragEventArgs { ClientX = 200 }));

        Assert.Empty(_moved);
    }

    [Fact]
    public async Task AMeasureThatThrows_ReportsNothing()
    {
        JSInterop.Setup<double>("nsapp.fractionAcross", _ => true).SetException(new JSException("gone"));

        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }])], moves: true);

        await Drag(cut, 100, 200);

        Assert.Empty(_moved);
    }

    [Fact]
    public void AnItemNotMovable_DoesNotDrag()
    {
        var cut = Timeline([new(null, [Item("a", 2, 4)])], moves: true);

        var bar = cut.Find(".ns-timeline-bar");

        Assert.Null(bar.GetAttribute("draggable"));
        Assert.Throws<MissingEventHandlerException>(() => bar.DragStart());
        Assert.Throws<MissingEventHandlerException>(() => cut.Find(".ns-timeline-track").Drop());
    }

    [Fact]
    public void AMovableItemNobodyListensTo_DoesNotDrag()
    {
        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }])]);

        Assert.Null(cut.Find(".ns-timeline-bar").GetAttribute("draggable"));
    }

    [Fact]
    public void AClickableItem_IsANativeButton_AndTheDragTakesNoTabStop()
    {
        var cut = Timeline([new(null, [Item("a", 2, 4) with { Movable = true }, Item("m", 6, 6) with { Mark = true }])], clicks: true, moves: true);

        var bar = cut.Find(".ns-timeline-bar");
        Assert.Equal("BUTTON", bar.TagName);
        Assert.Equal("button", bar.GetAttribute("type"));
        Assert.Equal("A", bar.GetAttribute("aria-label"));
        Assert.Equal("true", bar.GetAttribute("draggable"));
        Assert.Null(bar.GetAttribute("tabindex"));

        Assert.Equal("BUTTON", cut.Find(".ns-timeline-mark").TagName);

        foreach (var track in cut.FindAll(".ns-timeline-track"))
        {
            Assert.Equal("DIV", track.TagName);
            Assert.Null(track.GetAttribute("tabindex"));
        }
    }

    [Fact]
    public void AClick_ReportsItsItem()
    {
        NsTimelineItem? clicked = null;
        var item = Item("a", 2, 4);

        var cut = Render<NsTimeline>(p => p
            .Add(x => x.From, First)
            .Add(x => x.To, Last)
            .Add(x => x.Groups, [new NsTimelineGroup(null, [item])])
            .Add(x => x.OnClick, (NsTimelineItem i) => clicked = i));

        cut.Find(".ns-timeline-bar").Click();

        Assert.Same(item, clicked);
    }

    readonly List<NsTimelineGroup> _asked = [];

    IRenderedComponent<NsTimeline> Folding(IReadOnlyList<NsTimelineGroup> groups, params NsTimelineLink[] links)
    {
        return Render<NsTimeline>(p => p
            .Add(x => x.From, First)
            .Add(x => x.To, Last)
            .Add(x => x.Groups, groups)
            .Add(x => x.Links, links)
            .Add(x => x.OnFold, (NsTimelineGroup group) => _asked.Add(group)));
    }

    static NsTimelineGroup Group(string label, bool folded, params NsTimelineItem[] items)
    {
        return new NsTimelineGroup(label, items) { Folded = folded };
    }

    [Fact]
    public void AGroupsName_IsAButtonThatSaysWhetherItIsOpen_AsTheCallerHandsIt()
    {
        var cut = Folding([Group("Obra", false, Item("a", 0, 2))]);

        var name = cut.Find(".ns-timeline-group button");
        Assert.Equal("button", name.GetAttribute("type"));
        Assert.Equal("Obra", name.TextContent.Trim());
        Assert.Equal("true", name.GetAttribute("aria-expanded"));
        Assert.Null(name.GetAttribute("tabindex"));
        Assert.NotNull(name.QuerySelector(".ns-timeline-arrow"));

        cut.Render(p => p.Add(x => x.Groups, [Group("Obra", true, Item("a", 0, 2))]));

        Assert.Equal("false", cut.Find(".ns-timeline-group button").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void AGroupWithNoRowsOrNoName_DoesNotFold()
    {
        var cut = Folding([Group("Obra", true), Group(" ", true, Item("a", 0, 2))]);

        Assert.Equal("Obra", cut.Find(".ns-timeline-group").TextContent.Trim());
        Assert.Empty(cut.FindAll("button"));
        Assert.Empty(cut.FindAll(".ns-timeline-arrow"));
        Assert.Equal("A", cut.Find(".ns-timeline-label").TextContent);
        Assert.Equal("DIV", Assert.Single(cut.FindAll(".ns-timeline-bar")).TagName);
    }

    [Fact]
    public void WithNobodyListening_AFoldedGroupDrawsEveryRow_AndItsNameIsNoButton()
    {
        var cut = Timeline([Group("Obra", true, Item("a", 0, 2), Item("b", 3, 4))]);

        Assert.Equal(2, cut.FindAll(".ns-timeline-label").Count);
        Assert.Equal(2, cut.FindAll(".ns-timeline-bar").Count);
        Assert.Empty(cut.FindAll("button"));
        Assert.Empty(cut.FindAll(".ns-timeline-arrow"));
    }

    /// <summary>The 3rd to the 5th and the 9th to the 12th of a range that ends on the 10th, with a
    /// mark whose End is past them all; the group after takes the next row.</summary>
    [Fact]
    public void AFoldedGroup_DrawsOneBarFromItsFirstDayToItsLast_AndNoRows()
    {
        var cut = Folding(
        [
            Group("Obra", true, Item("b", 5, 7) with { Movable = true }, Item("a", 2, 4), Item("m", 3, 30) with { Mark = true }),
            Group("Techo", false, Item("c", 0, 0)),
        ]);

        Assert.Equal(["C"], cut.FindAll(".ns-timeline-label").Select(l => l.TextContent));
        Assert.Single(cut.FindAll(".ns-timeline-track"));
        Assert.Empty(cut.FindAll(".ns-timeline-mark"));
        Assert.Equal(["grid-row: 3", "grid-row: 4 / span 2"], cut.FindAll(".ns-timeline-group").Select(g => g.GetAttribute("style")));

        var bar = cut.FindAll(".ns-timeline-bar")[0];
        Assert.Equal("grid-column: 4 / 10; grid-row: 3", bar.GetAttribute("style"));
        Assert.Equal("ns-timeline-bar", bar.ClassName);
        Assert.Null(bar.GetAttribute("draggable"));
        Assert.Equal("-1", bar.GetAttribute("tabindex"));
        Assert.Equal("true", bar.GetAttribute("aria-hidden"));
        Assert.Throws<MissingEventHandlerException>(() => bar.DragStart());
        Assert.Equal(
            "--ns-timeline-days: 10; --ns-timeline-rows: var(--ns-timeline-header) var(--ns-timeline-header) repeat(1, var(--ns-timeline-row))",
            cut.Find(".ns-timeline-grid").GetAttribute("style"));
    }

    [Theory]
    [InlineData(-3, 1, "grid-column: 2 / 4; grid-row: 3", true, false)]
    [InlineData(8, 14, "grid-column: 10 / 12; grid-row: 3", false, true)]
    [InlineData(-3, 14, "grid-column: 2 / 12; grid-row: 3", true, true)]
    [InlineData(-3, -1, null, false, false)]
    [InlineData(10, 12, null, false, false)]
    public void AFoldedBar_IsCutAtTheRangesEdges(int from, int to, string? style, bool start, bool end)
    {
        var cut = Folding([Group("Obra", true, Item("a", from, to))]);

        if (style is null)
        {
            Assert.Empty(cut.FindAll(".ns-timeline-bar"));
            return;
        }

        var bar = cut.Find(".ns-timeline-bar");
        Assert.Equal(style, bar.GetAttribute("style"));
        Assert.Equal((start, end), (bar.ClassList.Contains("ns-timeline-cut-start"), bar.ClassList.Contains("ns-timeline-cut-end")));
    }

    [Fact]
    public void AFoldedGroupWithItemsOnBothSidesOfTheRangeAndNoneInIt_DrawsNoBar()
    {
        var cut = Folding([Group("Obra", true, Item("before", -5, -2), Item("after", 12, 14))]);

        Assert.Empty(cut.FindAll(".ns-timeline-bar"));
        Assert.Equal("false", cut.Find(".ns-timeline-group button").GetAttribute("aria-expanded"));
    }

    [Fact]
    public void APress_ReportsItsGroupAndDrawsNothingNew_AndTwoNamedAlikeFoldApart()
    {
        NsTimelineGroup[] groups =
        [
            Group("Obra", false, Item("a", 0, 2)) with { Id = "1" },
            Group("Obra", true, Item("b", 4, 6)) with { Id = "2" },
        ];
        var cut = Folding(groups);
        var before = Drawn();
        Assert.Equal(["true", "false"], cut.FindAll(".ns-timeline-group button").Select(b => b.GetAttribute("aria-expanded")));

        cut.FindAll(".ns-timeline-group button")[0].Click();
        cut.FindAll(".ns-timeline-group button")[1].Click();
        cut.Find(".ns-timeline-group + .ns-timeline-bar").Click();

        Assert.Equal([groups[0], groups[1], groups[1]], _asked);
        Assert.Equal(before, Drawn());

        // Without the handlers' and the references' numbers, which a render gives anew.
        string Drawn()
        {
            return Regex.Replace(cut.Markup, "blazor:[a-zA-Z:]+=\"[^\"]*\"", "");
        }
    }

    [Fact]
    public void AFoldedBar_WearsTheGroupsColourAndTooltip_OrTheHousesAndItsName()
    {
        var cut = Folding(
        [
            Group("Own", true, Item("a", 0, 2)) with { Color = "#7986cb", Tooltip = "Three days" },
            Group("House", true, Item("b", 0, 2) with { Color = "#7986cb" }),
            Group("Bad", true, Item("c", 0, 2)) with { Color = "red;background:url(//x)" },
        ]);

        var bars = cut.FindAll(".ns-timeline-bar");
        Assert.Equal(["Three days", "House", "Bad"], bars.Select(b => b.GetAttribute("title")));
        Assert.EndsWith("; --ns-timeline-color: #7986cb", bars[0].GetAttribute("style"));
        Assert.All(bars.Skip(1), b => Assert.DoesNotContain("--ns-timeline-color", b.GetAttribute("style")));
    }

    /// <summary>A header is a row and a half: the folded bar's middle is 0.75 down, the first row
    /// under the second header's 3.5.</summary>
    [Fact]
    public void ALinkToAnItemInAFoldedGroup_IsDrawnToTheGroupsBar()
    {
        var cut = Folding(
            [Group("Obra", true, Item("a", 0, 1), Item("b", 2, 3)), Group("Techo", false, Item("c", 6, 7))],
            new("a", "c"), new("c", "b"), new("a", "b"));

        Assert.Equal(["M 4 0.75 H 5.7 V 3.5 H 6", "M 8 3.5 H 8.3 V 0.75 H 0"], cut.FindAll(".ns-timeline-link").Select(l => l.GetAttribute("d")));
        Assert.Equal("0 0 10 4", cut.Find(".ns-timeline-links").GetAttribute("viewBox"));
    }

    [Theory]
    [InlineData(NsTimelineLinkStyle.Dashed, NsTimelineLinkStyle.Solid, false)]
    [InlineData(NsTimelineLinkStyle.Solid, NsTimelineLinkStyle.Dashed, false)]
    [InlineData(NsTimelineLinkStyle.Dashed, NsTimelineLinkStyle.Dashed, true)]
    public void LinksBetweenTheSameTwoBarsInOneDirection_AreOneLine_SolidIfAnyIs(NsTimelineLinkStyle one, NsTimelineLinkStyle other, bool dashed)
    {
        var cut = Folding(
            [Group("Obra", true, Item("a", 0, 1), Item("b", 2, 3)), Group("Techo", true, Item("c", 6, 7), Item("d", 8, 9))],
            new("a", "c", one), new("b", "d", other), new("d", "a", NsTimelineLinkStyle.Dashed));

        var links = cut.FindAll(".ns-timeline-link");
        Assert.Equal(2, links.Count);
        Assert.Equal(dashed, links[0].ClassList.Contains("ns-timeline-link-dashed"));
        Assert.Contains("ns-timeline-link-dashed", links[1].ClassList);
    }

    [Fact]
    public void AnItemWithNoClick_IsNoButton()
    {
        var cut = Timeline([new(null, [Item("a", 2, 4)])]);

        Assert.Equal("DIV", cut.Find(".ns-timeline-bar").TagName);
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void AColour_ReachesTheStyleOnlyThroughNsColorText()
    {
        var cut = Timeline(
        [
            new(null,
            [
                Item("hex", 0, 1) with { Color = "#7986cb" },
                Item("var", 2, 3) with { Color = "var(--x)" },
                Item("bad", 4, 5) with { Color = "red;background:url(//x)" },
                Item("none", 6, 7),
            ]),
        ]);

        var styles = cut.FindAll(".ns-timeline-bar").Select(b => b.GetAttribute("style")!).ToList();

        Assert.EndsWith("; --ns-timeline-color: #7986cb", styles[0]);
        Assert.All(styles.Skip(1), s => Assert.DoesNotContain("--ns-timeline-color", s));
        Assert.DoesNotContain("url(", cut.Markup);
    }
}
