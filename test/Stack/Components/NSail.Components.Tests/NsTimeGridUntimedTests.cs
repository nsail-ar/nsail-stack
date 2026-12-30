// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>What belongs to a day and to no hour stands at the head of that day's column: it
/// takes no lane, moves no hour and is never the column's bare time. Where it lands on screen is
/// a browser's answer, read by NsTimeGridUntimedBrowserTests.</summary>
public sealed class NsTimeGridUntimedTests : BunitContext
{
    static readonly DateOnly Monday = new(2027, 1, 11);
    static readonly DateOnly Tuesday = new(2027, 1, 12);

    readonly List<NsTimeGridItem> _pressed = [];
    readonly List<DateTime> _times = [];

    public NsTimeGridUntimedTests()
    {
        Services.AddMudServices();
        Services.AddSingleton(new LanguageProvider { Current = "en" });
        Services.AddSingleton<MetadataProvider>();
        Services.AddStringsFromAssembly(typeof(NsTimeGrid).Assembly);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    static NsTimeGridItem[] Entries(DateOnly day, int count)
    {
        return [.. Enumerable.Range(1, count).Select(i => new NsTimeGridItem(day, $"Entry {i}"))];
    }

    IRenderedComponent<NsTimeGrid> Week(IReadOnlyList<NsTimeGridItem>? items, int? limit = null, bool hears = false)
    {
        return Render<NsTimeGrid>(p =>
        {
            p.Add(x => x.From, Monday)
                .Add(x => x.To, Monday.AddDays(6))
                .Add(x => x.Items, items)
                .Add(x => x.OnClickAt, _times.Add);

            if (limit is { } value)
            {
                p.Add(x => x.Limit, value);
            }

            if (hears)
            {
                p.Add(x => x.OnClick, _pressed.Add);
            }
        });
    }

    // Each day's cell at the head, in the columns' order.
    static List<List<string>> Days(IRenderedComponent<NsTimeGrid> cut)
    {
        return [.. cut.FindAll("div.ns-time-grid-untimed.d-flex > div")
            .Select(day => day.QuerySelectorAll(".ns-time-grid-entry").Select(e => e.TextContent).ToList())];
    }

    [Fact]
    public void EachEntry_StandsAtTheHeadOfItsOwnDay_InTheOrderHanded()
    {
        var cut = Week(
        [
            new(Tuesday, "Second floor painting"),
            new(Monday.AddDays(4), "Inventory"),
            new(Tuesday, "Audit") { Tooltip = "Audit of the year" },
            new(Monday.AddDays(7), "Next week"),
        ]);

        var days = Days(cut);

        Assert.Equal(7, days.Count);
        Assert.Equal(["Second floor painting", "Audit"], days[1]);
        Assert.Equal(["Inventory"], days[4]);
        Assert.Equal(3, days.Sum(day => day.Count));

        var entries = cut.FindAll(".ns-time-grid-entry");

        Assert.Equal("Second floor painting", entries[0].GetAttribute("title"));
        Assert.Equal("Audit of the year", entries[1].GetAttribute("title"));
        Assert.Empty(cut.FindAll(".ns-time-grid-column .ns-time-grid-entry"));
    }

    [Fact]
    public void TheShippedRule_CutsALabelThatDoesNotFitAtItsEnd()
    {
        var css = HouseStylesheet.Read();
        var start = css.IndexOf(".ns-time-grid-entry,\n.ns-time-grid-more {", StringComparison.Ordinal);

        Assert.True(start >= 0);

        var rule = css[start..css.IndexOf('}', start)];

        Assert.Contains("overflow: hidden", rule, StringComparison.Ordinal);
        Assert.Contains("white-space: nowrap", rule, StringComparison.Ordinal);
        Assert.Contains("text-overflow: ellipsis", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void ADayPastTheLimit_SaysHowManyAreLeft_AndUnfoldsInPlace()
    {
        var cut = Week(Entries(Tuesday, 5), limit: 3);

        Assert.Equal(3, Days(cut)[1].Count);

        var more = cut.Find("button.ns-time-grid-more");

        Assert.Equal("+2 more", more.TextContent);
        Assert.Equal("false", more.GetAttribute("aria-expanded"));
        Assert.Equal("+2 more, Tuesday, January 12, 2027", more.GetAttribute("aria-label"));

        more.Click();

        Assert.Equal(5, Days(cut)[1].Count);
        Assert.Equal("Show less", cut.Find("button.ns-time-grid-more").TextContent);
        Assert.Equal("true", cut.Find("button.ns-time-grid-more").GetAttribute("aria-expanded"));

        cut.Find("button.ns-time-grid-more").Click();

        Assert.Equal(3, Days(cut)[1].Count);
        Assert.Empty(_times);
    }

    [Fact]
    public void ADayAtTheLimit_HasNoCount()
    {
        Assert.Empty(Week(Entries(Tuesday, 3)).FindAll(".ns-time-grid-more"));
        Assert.Single(Week(Entries(Tuesday, 4)).FindAll(".ns-time-grid-more"));
    }

    // The gutter and the frame are sized from these lines: the tallest day's, and the standing
    // day's for a grid too narrow for the rest.
    [Fact]
    public void TheHeadsLines_AreTheTallestDaysAndTheStandingDays()
    {
        var cut = Week([.. Entries(Monday, 1), .. Entries(Tuesday, 5)]);

        var style = cut.Find(".ns-time-grid").GetAttribute("style");

        Assert.Equal("--ns-time-window: 12; --ns-time-untimed-all: 4; --ns-time-untimed-standing: 1", style);

        cut.Find("button.ns-time-grid-more").Click();

        Assert.Contains("--ns-time-untimed-all: 6", cut.Find(".ns-time-grid").GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void WithAListener_AnEntryIsANativeButtonThatReportsItself_AndTheColumnHearsNothing()
    {
        var items = Entries(Tuesday, 2);
        var cut = Week(items, hears: true);

        var entry = cut.FindAll("button.ns-time-grid-entry")[1];

        Assert.Equal("button", entry.GetAttribute("type"));

        entry.Click(new MouseEventArgs { Detail = 1 });

        Assert.Equal([items[1]], _pressed);
        Assert.Empty(_times);
        Assert.Null(entry.Closest(".ns-time-grid-column"));
    }

    [Fact]
    public void WithNoListener_AnEntryIsNoButtonAndTakesNoTabStop()
    {
        var cut = Week(Entries(Tuesday, 2));

        Assert.Equal(2, cut.FindAll("div.ns-time-grid-entry").Count);
        Assert.Empty(cut.FindAll("button"));
        Assert.Empty(cut.FindAll("[tabindex]"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGridHandedNoEntryOfItsDays_WritesNothingForThem(bool outside)
    {
        var cut = Week(outside ? Entries(Monday.AddDays(-1), 2) : null);

        Assert.DoesNotContain("untimed", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("data-ns-pinned", cut.Markup, StringComparison.Ordinal);
    }

    // A screen's read answers after the grid is already drawn.
    [Fact]
    public void EntriesHandedAfterTheFirstRender_AreDrawn()
    {
        var cut = Week(null);

        cut.Render(p => p.Add(x => x.Items, Entries(Tuesday, 5)));

        Assert.Equal(3, Days(cut)[1].Count);
        Assert.Single(cut.FindAll("button.ns-time-grid-more"));
        Assert.Contains("--ns-time-untimed-all: 4", cut.Find(".ns-time-grid").GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void Entries_TakeNoLaneAndMoveNoHour()
    {
        var cut = Render<NsTimeGrid>(p => p
            .Add(x => x.From, Tuesday)
            .Add(x => x.To, Tuesday)
            .Add(x => x.Items, Entries(Tuesday, 2))
            .AddChildContent<NsTimeBlock>(block => block
                .Add(b => b.Starts, Tuesday.ToDateTime(new TimeOnly(9, 0)))
                .Add(b => b.Duration, TimeSpan.FromHours(1))));

        var block = cut.Find(".ns-time-block").GetAttribute("style") ?? string.Empty;

        Assert.DoesNotContain("--ns-time-lane", block, StringComparison.Ordinal);
        Assert.Contains("--ns-time-window: 12;", cut.Find(".ns-time-grid").GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal(24, cut.FindAll(".ns-time-grid-column .ns-time-grid-hour").Count);
    }

    [Fact]
    public void AnEntryColorThatIsNotAColor_NeverReachesTheStyle()
    {
        var cut = Week(
        [
            new(Tuesday, "Painted") { Color = "#7986cb" },
            new(Tuesday, "Hostile") { Color = "red;background:url(//x)" },
        ]);

        var entries = cut.FindAll(".ns-time-grid-entry");

        Assert.Equal("--ns-time-entry-color: #7986cb", entries[0].GetAttribute("style"));
        Assert.True(string.IsNullOrEmpty(entries[1].GetAttribute("style")));
    }
}
