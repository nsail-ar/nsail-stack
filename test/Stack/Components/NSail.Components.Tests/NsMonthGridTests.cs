// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>A month in whole weeks, each day with its entries: the caller hands in the entries,
/// today and the qualified days, and hears which entry or which day was pressed.</summary>
public sealed class NsMonthGridTests : BunitContext
{
    static readonly DateOnly December = new(2026, 12, 1);
    static readonly DateOnly Friday = new(2026, 12, 4);

    readonly List<NsMonthGridItem> _items = [];
    readonly List<DateOnly> _pressed = [];

    public NsMonthGridTests()
    {
        Services.AddSingleton(new LanguageProvider { Current = "en" });
        Services.AddStringsFromAssembly(typeof(NsMonthGrid).Assembly);
    }

    static NsMonthGridItem[] Entries(DateOnly day, int count)
    {
        return [.. Enumerable.Range(1, count).Select(i => new NsMonthGridItem(day, $"Entry {i}"))];
    }

    IRenderedComponent<NsMonthGrid> Grid(
        IReadOnlyList<NsMonthGridItem>? items = null,
        DateOnly? month = null,
        DateOnly? now = null,
        IReadOnlyDictionary<DateOnly, NsTimeTint>? tints = null,
        int? limit = null,
        bool hearsItems = false,
        bool hearsDays = false)
    {
        return Render<NsMonthGrid>(p =>
        {
            p.Add(x => x.Month, month ?? December)
                .Add(x => x.Items, items)
                .Add(x => x.Now, now)
                .Add(x => x.Tints, tints);

            if (limit is { } value)
            {
                p.Add(x => x.Limit, value);
            }

            if (hearsItems)
            {
                p.Add(x => x.OnClick, _items.Add);
            }

            if (hearsDays)
            {
                p.Add(x => x.OnDayClick, _pressed.Add);
            }
        });
    }

    static string Spoken(IElement day)
    {
        return day.QuerySelector(".ns-month-spoken")!.TextContent;
    }

    // Counted from the grid's first day, which is November 30 in December 2026.
    static IElement DayOf(IRenderedComponent<NsMonthGrid> cut, DateOnly date)
    {
        return cut.FindAll(".ns-month-day")[date.DayNumber - new DateOnly(2026, 11, 30).DayNumber];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(31)]
    public void AMonth_DrawsItsWholeWeeks_WithTheNeighboursMuted(int named)
    {
        var cut = Grid(month: new DateOnly(2026, 12, named));

        var days = cut.FindAll(".ns-month-day");

        Assert.Equal(35, days.Count);
        Assert.StartsWith("Monday, November 30, 2026", Spoken(days[0]), StringComparison.Ordinal);
        Assert.StartsWith("Sunday, January 3, 2027", Spoken(days[^1]), StringComparison.Ordinal);
        Assert.Equal(["30", "1", "2", "3"], cut.FindAll(".ns-month-outside .ns-month-number").Select(n => n.TextContent));
        Assert.Equal(
            ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"],
            cut.FindAll(".ns-month-weekday").Select(w => w.TextContent));
    }

    /// <summary>A month draws the weeks it touches, from four to six, never a fixed number.</summary>
    [Theory]
    [InlineData(2027, 2, 28)]
    [InlineData(2027, 5, 42)]
    public void AMonth_DrawsOnlyTheWeeksItTouches(int year, int month, int days)
    {
        Assert.Equal(days, Grid(month: new DateOnly(year, month, 1)).FindAll(".ns-month-day").Count);
    }

    [Fact]
    public void ANamedFirstDay_StartsEveryWeek()
    {
        var cut = Render<NsMonthGrid>(p => p
            .Add(x => x.Month, December)
            .Add(x => x.FirstDayOfWeek, DayOfWeek.Sunday));

        Assert.StartsWith("Sunday, November 29, 2026", Spoken(cut.Find(".ns-month-day")), StringComparison.Ordinal);
        Assert.Equal("Sun", cut.Find(".ns-month-weekday").TextContent);
    }

    [Fact]
    public void PastTheLimit_ADayShowsTheFirstEntriesInTheOrderHanded_AndHowManyAreLeft()
    {
        var handed = Entries(Friday, 5).Reverse().ToList();

        var day = DayOf(Grid(handed), Friday);

        Assert.Equal(["Entry 5", "Entry 4", "Entry 3"], day.QuerySelectorAll(".ns-month-item").Select(i => i.TextContent));
        Assert.Equal("+2 more", day.QuerySelector(".ns-month-more")!.TextContent);
        Assert.Equal("5", day.QuerySelector(".ns-month-count")!.TextContent);
    }

    [Theory]
    [InlineData(3, null, 3, null)]
    [InlineData(4, null, 3, "+1 more")]
    [InlineData(5, 5, 5, null)]
    [InlineData(5, 1, 1, "+4 more")]
    [InlineData(5, 0, 0, "+5 more")]
    public void TheLimit_IsThreeUnlessTheCallerSetsAnother(int count, int? limit, int drawn, string? more)
    {
        var cut = Grid(Entries(Friday, count), limit: limit);

        Assert.Equal(drawn, cut.FindAll(".ns-month-item").Count);
        Assert.Equal(more, cut.FindAll(".ns-month-more").SingleOrDefault()?.TextContent);
    }

    [Fact]
    public void AnEntryOutsideTheDaysDrawn_ShowsNowhere_AndOneInANeighbouringDayShowsThere()
    {
        var cut = Grid([new(new DateOnly(2027, 2, 4), "February"), new(new DateOnly(2027, 1, 3), "January")]);

        Assert.Equal("January", Assert.Single(cut.FindAll(".ns-month-item")).TextContent);
        Assert.Single(cut.FindAll(".ns-month-count"));
        Assert.NotNull(cut.FindAll(".ns-month-day")[^1].QuerySelector(".ns-month-item"));
    }

    [Fact]
    public void EachEntry_WearsItsOwnColor_AndTextThatIsNoColorNeverReachesTheStyle()
    {
        var items = Grid(
        [
            new(Friday, "a") { Color = "#7986cb" },
            new(Friday, "b") { Color = "red;background:url(//x)" },
            new(Friday, "c"),
        ]).FindAll(".ns-month-item");

        Assert.Equal(["--ns-month-color: #7986cb", null, null], items.Select(i => i.GetAttribute("style")));
    }

    [Fact]
    public void PressingAnEntry_ReportsThatEntryAndNotItsDay()
    {
        var entries = Entries(Friday, 3);
        var cut = Grid(entries, hearsItems: true, hearsDays: true);

        cut.FindAll("button.ns-month-item")[1].Click();

        Assert.Same(entries[1], Assert.Single(_items));
        Assert.Empty(_pressed);
    }

    [Theory]
    [InlineData("button.ns-month-head")]
    [InlineData("button.ns-month-more")]
    public void PressingADaysNumberOrItsCount_ReportsTheDayAlone(string selector)
    {
        var cut = Grid(Entries(Friday, 5), hearsItems: true, hearsDays: true);

        DayOf(cut, Friday).QuerySelector(selector)!.Click();

        Assert.Equal([Friday], _pressed);
        Assert.Empty(_items);
    }

    /// <summary>The grid keeps its elements from one month to the next, so what each reports is
    /// what it shows now.</summary>
    [Fact]
    public void AnotherMonth_IsReportedInItsOwnDays()
    {
        var cut = Grid(Entries(Friday, 1), hearsItems: true, hearsDays: true);
        var january = new NsMonthGridItem(new DateOnly(2027, 1, 1), "New year");

        cut.Render(p => p.Add(x => x.Month, new DateOnly(2027, 1, 1)).Add(x => x.Items, [january]));

        cut.Find("button.ns-month-head").Click();
        cut.Find("button.ns-month-item").Click();

        Assert.Equal([new DateOnly(2026, 12, 28)], _pressed);
        Assert.Same(january, Assert.Single(_items));
    }

    /// <summary>A native button is what Tab reaches and Enter and Space press.</summary>
    [Fact]
    public void EverythingPressed_IsANativeButtonInTheTabOrder()
    {
        var buttons = Grid(Entries(Friday, 5), hearsItems: true, hearsDays: true).FindAll("button");

        Assert.Equal(35 + 3 + 1, buttons.Count);
        Assert.All(buttons, button =>
        {
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.False(button.HasAttribute("tabindex"));
            Assert.False(button.HasAttribute("disabled"));
        });
    }

    [Theory]
    [InlineData(false, false, 0, 0)]
    [InlineData(true, false, 3, 0)]
    [InlineData(false, true, 0, 36)]
    public void OnlyWhatSomebodyListensTo_IsAButton(bool hearsItems, bool hearsDays, int items, int days)
    {
        var cut = Grid(Entries(Friday, 5), hearsItems: hearsItems, hearsDays: hearsDays);

        Assert.Equal(items, cut.FindAll("button.ns-month-item").Count);
        Assert.Equal(items + days, cut.FindAll("button").Count);
        Assert.Equal(3, cut.FindAll(".ns-month-item").Count);
        Assert.Equal(35, cut.FindAll(".ns-month-head").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDayHandedInAsToday_AndNoOther_IsMarked(bool hearsDays)
    {
        var cut = Grid(now: Friday, hearsDays: hearsDays);

        Assert.Equal("4", Assert.Single(cut.FindAll(".ns-month-today .ns-month-number")).TextContent);

        var current = Assert.Single(cut.FindAll("[aria-current]"));
        Assert.Equal("date", current.GetAttribute("aria-current"));
        Assert.StartsWith("Friday, December 4, 2026", Spoken(current), StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoTodayHandedIn_NoDayIsMarked()
    {
        var cut = Grid();

        Assert.Empty(cut.FindAll(".ns-month-today"));
        Assert.Empty(cut.FindAll("[aria-current]"));
    }

    [Fact]
    public void TodaysMark_IsAShapeAndAWeight_NotAColorAlone()
    {
        Assert.StartsWith("2px solid", Value(Everywhere, ".ns-month-today .ns-month-number", "border"), StringComparison.Ordinal);
        Assert.Equal("700", Value(Everywhere, ".ns-month-today .ns-month-number", "font-weight"));
    }

    [Fact]
    public void AQualifiedDay_AloneWearsItsWashAndItsLabel_WithItsEntriesStillDrawn()
    {
        var cut = Grid(
            Entries(Friday, 2),
            tints: new Dictionary<DateOnly, NsTimeTint> { [Friday] = new("#9e9e9e", "Holiday") });

        var tinted = Assert.Single(cut.FindAll(".ns-month-tinted"));

        Assert.StartsWith("Friday, December 4, 2026", Spoken(tinted), StringComparison.Ordinal);
        Assert.Equal("--ns-month-tint: #9e9e9e", tinted.GetAttribute("style"));
        Assert.Equal("Holiday", Assert.Single(cut.FindAll(".ns-month-tint-label")).TextContent);
        Assert.Equal(2, tinted.QuerySelectorAll(".ns-month-item").Length);
        Assert.Contains("var(--ns-month-tint, transparent) 10%, transparent", Value(Everywhere, ".ns-month-tinted", "background-color"), StringComparison.Ordinal);
    }

    [Fact]
    public void ATintThatIsNoColor_NeverReachesTheStyle_AndStillSaysItsLabel()
    {
        var cut = Grid(tints: new Dictionary<DateOnly, NsTimeTint> { [Friday] = new("red;background:url(//x)", "Holiday") });

        Assert.False(cut.Find(".ns-month-tinted").HasAttribute("style"));
        Assert.Equal("Holiday", cut.Find(".ns-month-tint-label").TextContent);
    }

    /// <summary>The vendor makes every button a flex box, where a long text is centered and loses
    /// its beginning: an entry is a block, and what it gives up is its end.</summary>
    [Fact]
    public void ALongText_IsCutAtItsEnd()
    {
        Assert.Equal("block", Value(Everywhere, ".ns-month-item", "display"));
        Assert.Equal("ellipsis", Value(Everywhere, ".ns-month-item", "text-overflow"));
        Assert.Equal("start", Value(Everywhere, ".ns-month-item", "text-align"));
    }

    [Fact]
    public void ANarrowGrid_ShowsEachDaysCountInsteadOfItsTexts()
    {
        Assert.Equal("inline-size", Value(Everywhere, ".ns-month", "container-type"));
        Assert.Equal("none", Value(Everywhere, ".ns-month-count", "display"));

        Assert.Equal("none", Value(Narrow, ".ns-month-item", "display"));
        Assert.Equal("none", Value(Narrow, ".ns-month-more", "display"));
        Assert.Equal("block", Value(Narrow, ".ns-month-count", "display"));

        // The head stays and takes the day whole, so pressing the day still reports it.
        Assert.Equal("1 1 auto", Value(Narrow, ".ns-month-head", "flex"));
        Assert.Null(Value(Narrow, ".ns-month-head", "display"));
    }

    [Fact]
    public void TheSevenColumns_ShareTheWidthAndNeverForceAScroll()
    {
        Assert.Equal("repeat(7, minmax(0, 1fr))", Value(Everywhere, ".ns-month", "grid-template-columns"));
        Assert.Null(Value(Narrow, ".ns-month", "grid-template-columns"));

        foreach (var cell in new[] { ".ns-month-day", ".ns-month-weekday" })
        {
            Assert.Equal("0", Value(Everywhere, cell, "min-inline-size"));
            Assert.Null(Value(Narrow, cell, "min-inline-size"));
        }
    }

    static readonly string Css = Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    // The one container query that names the grid, and the sheet without any query's rules.
    static readonly Regex Queries = new(@"@[a-z-]+[^{};]*\{(?:[^{}]*\{[^{}]*\})*[^{}]*\}");

    static readonly string Narrow = Assert.Single(
        Queries.Matches(Css).Select(query => query.Value),
        query => query.Contains(".ns-month", StringComparison.Ordinal) && query.StartsWith("@container (max-width: 599.98px)", StringComparison.Ordinal));

    static readonly string Everywhere = Queries.Replace(Css, string.Empty);

    static string? Value(string css, string selector, string property)
    {
        var body = css.StartsWith("@container", StringComparison.Ordinal) ? css[(css.IndexOf('{', StringComparison.Ordinal) + 1)..] : css;

        return Regex.Matches(body, @"([^{};]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(s => s.Trim() == selector))
            .SelectMany(rule => rule.Groups[2].Value.Split(';'))
            .Select(declaration => declaration.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim() == property)
            .Select(parts => parts[1].Trim())
            .LastOrDefault();
    }
}
