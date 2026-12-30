// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;
using Xunit.Abstractions;

namespace NSail.Components.Browser.Tests;

/// <summary>Where a time grid's untimed entries land, laid out by a real browser: their edges
/// against their columns', what stays on screen when the hours scroll, the hour the grid stands
/// at under them and what a narrow grid shows, none of which the markup says.</summary>
public sealed class NsTimeGridUntimedBrowserTests(BrowserHost host, ITestOutputHelper output)
    : IClassFixture<BrowserHost>, IAsyncLifetime
{
    // Hours are read in the track's own unit: what stands right under the pinned head, and how
    // many stand open below it.
    const string Reading = """
        () => {
            const rect = e => e.getBoundingClientRect();
            const shown = e => e.getClientRects().length > 0;
            const scroll = document.querySelector('.ns-time-grid-scroll');
            const columns = [...scroll.querySelectorAll('.ns-time-grid-column')];
            const names = scroll.querySelectorAll('.ns-time-grid-head.d-flex > div');
            const cells = [...scroll.querySelectorAll('div.ns-time-grid-untimed.d-flex > div')];
            const head = rect(scroll.querySelector('.ns-time-grid-head.d-flex'));
            const row = scroll.querySelector('div.ns-time-grid-untimed.d-flex');
            const spacer = scroll.querySelector('.ns-time-grid-gutter > .ns-time-grid-untimed');
            const floor = row ? rect(row).bottom : head.bottom;
            const column = columns.find(shown);
            const hour = rect(column.querySelector('.ns-time-grid-hour')).height;
            const gutter = scroll.querySelector('.ns-time-grid-gutter .ns-time-grid-hour');
            const entries = [...scroll.querySelectorAll('.ns-time-grid-entry')].filter(shown);
            return {
                top: (floor - rect(column.querySelector('.ns-time-grid-hour')).top) / hour,
                open: (rect(scroll).bottom - floor) / hour,
                scrolled: scroll.scrollTop,
                columns: columns.filter(shown).length,
                widest: Math.max(0, ...cells.map((c, i) => !shown(c) ? 0 : Math.max(
                    Math.abs(rect(c).left - rect(columns[i]).left), Math.abs(rect(c).right - rect(columns[i]).right),
                    Math.abs(rect(names[i]).left - rect(columns[i]).left), Math.abs(rect(names[i]).right - rect(columns[i]).right)))),
                outside: entries.filter(e => rect(e).left < rect(e.parentElement).left || rect(e).right > rect(e.parentElement).right).length,
                column: rect(column).width,
                gutter: Math.abs(rect(gutter).top - rect(column.querySelector('.ns-time-grid-hour')).top),
                spacer: spacer ? rect(spacer).height : 0,
                head: row ? rect(row).height : 0,
                entries: entries.map(e => e.textContent),
                onTop: entries.filter(e => {
                    const r = rect(e);
                    return document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2) === e;
                }).length,
                first: entries.length ? rect(entries[0]).top : 0,
                name: head.top,
                cut: entries.filter(e => e.scrollWidth > e.clientWidth).length,
                blocks: [...scroll.querySelectorAll('.ns-time-block')].filter(shown)
                    .map(b => `${(rect(b).left - rect(b.parentElement).left).toFixed(1)} ${rect(b).width.toFixed(1)} ${((rect(b).top - rect(b.parentElement).top) / hour).toFixed(2)}`),
            };
        }
        """;

    IPage _page = null!;

    public sealed record Read
    {
        public double Top { get; init; }
        public double Open { get; init; }
        public double Scrolled { get; init; }
        public int Columns { get; init; }
        public double Widest { get; init; }
        public int Outside { get; init; }
        public double Column { get; init; }
        public double Gutter { get; init; }
        public double Spacer { get; init; }
        public double Head { get; init; }
        public string[] Entries { get; init; } = [];
        public int OnTop { get; init; }
        public double First { get; init; }
        public double Name { get; init; }
        public int Cut { get; init; }
        public string[] Blocks { get; init; } = [];
    }

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_page is null)
        {
            return;
        }

        var errors = await _page.EvaluateAsync<string[]>("() => window.nsErrors");
        await _page.Context.DisposeAsync();

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(1366)]
    [InlineData(1280)]
    [InlineData(1152)]
    [InlineData(1052)]
    [InlineData(1024)]
    [InlineData(712)]
    [InlineData(390)]
    public async Task WhenTheHoursScroll_TheEntriesStayWithTheDayNames_OnTheirColumnsEdges(int width)
    {
        await Open("/?grid=all", width);

        var read = await Reads();
        output.WriteLine($"{width}: {read.Columns} columns of {read.Column:0.#}px, edges off by {read.Widest:0.##}px");

        Assert.True(read.Widest < 0.5, read.ToString());
        Assert.Equal(0, read.Outside);
        Assert.Equal(read.Head, read.Spacer);
        Assert.True(read.Gutter < 0.5, read.ToString());
        Assert.True(read.Cut >= 1, "the long entry is not cut");

        await _page.EvaluateAsync("() => document.querySelector('.ns-time-grid-scroll').scrollTop += 300");

        var scrolled = await Reads();

        Assert.True(scrolled.Scrolled > read.Scrolled + 200, scrolled.ToString());
        Assert.Equal(read.First, scrolled.First, 0.5);
        Assert.Equal(read.Name, scrolled.Name, 0.5);
        Assert.Equal(scrolled.Entries.Length, scrolled.OnTop);
        Assert.True(scrolled.Widest < 0.5, scrolled.ToString());
    }

    [Theory]
    [InlineData("2027-01-11T02:00")]
    [InlineData("2027-01-12T14:00")]
    public async Task TheGrid_OpensOnTheSameHourUnderTheEntries_AsWithNone(string now)
    {
        await Open($"/?grid=none&now={now}");
        var bare = await Reads();

        await Open($"/?grid=all&now={now}");
        var read = await Reads();

        Assert.True(read.Head > 0);
        Assert.Equal(bare.Top, read.Top, 0.05);
        Assert.Equal(bare.Open, read.Open, 0.05);
        Assert.Equal(bare.Blocks, read.Blocks);

        if (now.EndsWith("02:00", StringComparison.Ordinal))
        {
            Assert.InRange(read.Top, 7.9, 8.5);
        }
    }

    [Fact]
    public async Task EntriesThatArriveOrUnfold_LeaveTheHoursWhereTheyStand()
    {
        await Open("/?grid=none");
        var bare = await Reads();

        await Press("Arrive");
        await _page.Locator(".ns-time-grid-more").WaitForAsync();
        var folded = await Reads();

        await _page.Locator(".ns-time-grid-more").ClickAsync();
        await _page.GetByText("Deliveries").WaitForAsync();
        var unfolded = await Reads();

        Assert.True(unfolded.Head > folded.Head && folded.Head > 0, unfolded.ToString());

        foreach (var read in new[] { folded, unfolded })
        {
            Assert.Equal(bare.Top, read.Top, 0.05);
            Assert.Equal(bare.Open, read.Open, 0.05);
            Assert.Equal(bare.Blocks, read.Blocks);
            Assert.Equal(read.Head, read.Spacer);
        }
    }

    [Fact]
    public async Task APressOnBareTime_ReportsTheSameDayAndMinute_WithEntriesAsWithNone()
    {
        var bare = await PressedOnBareTime("none");

        Assert.StartsWith("2027-01-13 10:", bare, StringComparison.Ordinal);
        Assert.Equal(bare, await PressedOnBareTime("all"));
    }

    // The same pixel of the third day's column: ten hours and a half down.
    async Task<string> PressedOnBareTime(string kind)
    {
        await Open($"/?grid={kind}");

        var column = _page.Locator(".ns-time-grid-column").Nth(2);
        var hour = (await column.Locator(".ns-time-grid-hour").Nth(0).BoundingBoxAsync())!.Height;

        await column.ClickAsync(new() { Position = new() { X = 20, Y = hour * 10.5f } });
        await _page.WaitForFunctionAsync("() => document.querySelector('output').textContent !== ''");

        return await _page.Locator("output").InnerTextAsync();
    }

    [Fact]
    public async Task AnEntry_IsPressedFromTheKeyboard_AndTheBareTimeHearsNothing()
    {
        await Open("/?grid=all");
        var audit = _page.GetByRole(AriaRole.Button, new() { Name = "Audit" });

        await audit.FocusAsync();
        await _page.Keyboard.PressAsync("Enter");
        await Heard("Audit;");

        await _page.Keyboard.PressAsync("Space");
        await Heard("Audit;Audit;");

        await audit.ClickAsync();
        await Heard("Audit;Audit;Audit;");
    }

    [Theory]
    [InlineData(712)]
    [InlineData(390)]
    public async Task TooNarrowForItsDays_OnlyTheStandingDaysEntriesShow(int width)
    {
        await Open("/?grid=all", width);

        var read = await Reads();

        Assert.Equal(1, read.Columns);
        Assert.Equal(3, read.Entries.Length);
        Assert.Contains("Audit", read.Entries);
        Assert.DoesNotContain("Holiday cover", read.Entries);
        Assert.DoesNotContain("On call", read.Entries);
        Assert.Equal(read.Head, read.Spacer);
    }

    [Fact]
    public async Task AFittedGrid_KeepsHoursInViewUnderADayOfManyEntries()
    {
        await Open("/?grid=many&fits=true");

        await _page.Locator(".ns-time-grid-more").ClickAsync();
        await _page.GetByText("Entry 40").WaitForAsync(new() { State = WaitForSelectorState.Attached });

        var read = await Reads();

        Assert.InRange(read.Head, 1, 720 * 0.4 + 1);
        Assert.Equal(read.Head, read.Spacer);

        await _page.GetByText("Entry 40").ScrollIntoViewIfNeededAsync();
        await _page.GetByText("Entry 40").ClickAsync();
        await Heard("Entry 40;");
    }

    async Task Open(string address, int width = 1280)
    {
        if (_page is not null)
        {
            await _page.Context.DisposeAsync();
        }

        _page = await host.Open(address, width);
        await _page.Locator(".ns-time-grid-column").First.WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await _page.WaitForFunctionAsync("() => document.querySelector('.ns-time-grid-scroll').scrollTop > 0");
    }

    Task<Read> Reads()
    {
        return _page.EvaluateAsync<Read>(Reading);
    }

    Task Press(string name)
    {
        return _page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
    }

    Task Heard(string words)
    {
        return _page.WaitForFunctionAsync("words => document.querySelector('output').textContent === words", words);
    }
}
