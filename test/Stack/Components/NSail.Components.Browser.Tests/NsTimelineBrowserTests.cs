// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>How tall the timeline's box is, where it opens and what its pinned names cover, laid
/// out and painted by a real browser: how much of a panel its header, filters and footer take,
/// whether a tab's content has a size, and which of two things is drawn on top, is nothing the
/// markup or the stylesheet says. Nor are the width of a day in each scale, the day that stays in
/// the middle when it changes, or what the mouse drags.</summary>
public sealed class NsTimelineBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    // The box, the scroller around it (the page where there is none) and what stands in the box.
    // Bottom is where the box's rows end: its lower edge without the sideways scrollbar.
    const string Reading = """
        () => {
            const box = document.querySelector('.ns-timeline');
            let surface = box.parentElement;
            while (surface.parentElement && !/auto|scroll/.test(getComputedStyle(surface).overflowY))
                surface = surface.parentElement;
            const rect = e => e.getBoundingClientRect();
            const labels = box.querySelectorAll('.ns-timeline-label');
            const now = box.querySelector('.ns-timeline-now');
            const corner = rect(box.querySelector('.ns-timeline-corner'));
            const rtl = getComputedStyle(box).direction === 'rtl';
            // What the names leave open, between them and the box's far edge.
            const open = rtl
                ? [rect(box).right - box.clientWidth, corner.left]
                : [corner.right, rect(box).left + box.clientWidth];
            const top = rect(surface).top;
            const line = document.querySelector('.line');
            return {
                boxTop: rect(box).top, boxBottom: rect(box).bottom, boxHeight: rect(box).height,
                bottom: rect(box).top + box.clientHeight, bar: box.offsetHeight - box.clientHeight,
                rows: rect(box.firstElementChild).height, left: box.scrollLeft,
                boxScrolled: box.scrollTop > 0 && box.scrollTop + box.clientHeight >= box.scrollHeight - 1,
                surfaceTop: top, surfaceHeight: surface.clientHeight, surfaceBottom: top + surface.clientHeight,
                surfaceScrolls: surface.scrollHeight > surface.clientHeight,
                surfaceEnd: surface.scrollTop + surface.clientHeight >= surface.scrollHeight - 1,
                monthTop: rect(box.querySelector('.ns-timeline-month')).top,
                dayBottom: rect(box.querySelector('.ns-timeline-day') ?? box.querySelector('.ns-timeline-week, .ns-timeline-month')).bottom,
                rowHeight: rect(labels[0]).height,
                lastTop: rect(labels[labels.length - 1]).top, lastBottom: rect(labels[labels.length - 1]).bottom,
                below: line ? rect(line).bottom + parseFloat(getComputedStyle(line).marginBottom) - rect(box).bottom : 0,
                nowInView: !!now && rect(now).left > open[0] && rect(now).right < open[1],
                nowOffCentre: now ? Math.abs((rect(now).left + rect(now).right) / 2 - (open[0] + open[1]) / 2) : -1,
            };
        }
        """;

    static readonly string[] Lines = [".ns-timeline-now", ".ns-timeline-link:not(.ns-timeline-link-dashed)", ".ns-timeline-link-dashed"];

    // Every pinned name in view, a group's and a task's: the names' column over the row's whole
    // height, and the rest of a name longer than it. With them, what each line is behind.
    const string Names = """
        lines => {
            const box = document.querySelector('.ns-timeline');
            const rect = e => e.getBoundingClientRect();
            const corner = rect(box.querySelector('.ns-timeline-corner'));
            const behind = lines.map(line => rect(box.querySelector(line)));
            const floor = rect(box).top + box.clientHeight;
            const start = rect(box).left, end = start + box.clientWidth;
            return [...box.querySelectorAll('.ns-timeline-group, .ns-timeline-label')].map(row => {
                const group = row.matches('.ns-timeline-group');
                const name = rect(group ? row.firstElementChild : row);
                const top = Math.max(rect(row).top, corner.bottom), bottom = Math.min(rect(row).bottom, floor);
                const left = Math.max(start, Math.min(corner.left, name.left));
                const right = Math.min(end, Math.max(corner.right, name.right));
                return {
                    text: row.textContent.trim(), group, left, right, top, bottom, boxLeft: start, boxRight: end,
                    past: Math.max(corner.left - name.left, name.right - corner.right),
                    behind: behind.map(l => l.left >= left && l.right <= right && l.top < bottom && l.bottom > top),
                };
            }).filter(n => n.bottom - n.top >= 1);
        }
        """;

    const string Hidden = ".ns-timeline-now, .ns-timeline-links { visibility: hidden !important; }";

    const string ReadPicture = """
        const read = async png => {
            const image = new Image();
            image.src = 'data:image/png;base64,' + png;
            await image.decode();
            const context = new OffscreenCanvas(image.width, image.height).getContext('2d');
            context.drawImage(image, 0, 0);
            return context.getImageData(0, 0, image.width, image.height);
        };
        """;

    // The pixels, inside each area, where two pictures of the window differ.
    const string Differences = $$"""
        async ([one, other, areas]) => {
            {{ReadPicture}}
            const a = await read(one), b = await read(other);
            return areas.map(([left, top, right, bottom]) => {
                let count = 0;
                for (let y = Math.round(top); y < Math.round(bottom); y++)
                    for (let x = Math.round(left); x < Math.round(right); x++) {
                        const i = (y * a.width + x) * 4;
                        if ([0, 1, 2].some(c => a.data[i + c] !== b.data[i + c])) count++;
                    }
                return count;
            });
        }
        """;

    // The pixels, inside each area, that are not the color its line of pixels starts with.
    const string Unevenness = $$"""
        async ([png, areas]) => {
            {{ReadPicture}}
            const { data, width } = await read(png);
            return areas.map(([left, top, right, bottom]) => {
                let count = 0;
                for (let y = Math.round(top); y < Math.round(bottom); y++)
                    for (let x = Math.round(left); x < Math.round(right); x++)
                        if ([0, 1, 2].some(c => data[(y * width + x) * 4 + c] !== data[(y * width + Math.round(left)) * 4 + c])) count++;
                return count;
            });
        }
        """;

    IPage _page = null!;

    public sealed record Name
    {
        public string Text { get; init; } = "";
        public bool Group { get; init; }
        public double Left { get; init; }
        public double Right { get; init; }
        public double Top { get; init; }
        public double Bottom { get; init; }
        public double BoxLeft { get; init; }
        public double BoxRight { get; init; }

        // How far the name runs past the names' column.
        public double Past { get; init; }

        // By line, in the order of Lines: whether it passes behind this name.
        public bool[] Behind { get; init; } = [];
    }

    public sealed record Read
    {
        public double BoxTop { get; init; }
        public double BoxBottom { get; init; }
        public double BoxHeight { get; init; }
        public double Bottom { get; init; }
        public double Bar { get; init; }
        public double Rows { get; init; }
        public double Left { get; init; }
        public bool BoxScrolled { get; init; }
        public double SurfaceTop { get; init; }
        public double SurfaceHeight { get; init; }
        public double SurfaceBottom { get; init; }
        public bool SurfaceScrolls { get; init; }
        public bool SurfaceEnd { get; init; }
        public double MonthTop { get; init; }
        public double DayBottom { get; init; }
        public double RowHeight { get; init; }
        public double LastTop { get; init; }
        public double LastBottom { get; init; }
        public double Below { get; init; }
        public bool NowInView { get; init; }
        public double NowOffCentre { get; init; }

        public double Dates => DayBottom - MonthTop;

        // The box, and the line below it when there is one, end where the surface does.
        public bool Fills => !SurfaceScrolls && Math.Abs(SurfaceBottom - Below - BoxBottom) <= 3;

        public bool DatesOverTheLastRow => Math.Abs(MonthTop - BoxTop) < 1 && MonthTop >= SurfaceTop - 1
            && LastTop >= DayBottom - 1 && LastBottom <= SurfaceBottom + 1;
    }

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    // No page of any test here may have raised an error: a box resized from a ResizeObserver's
    // callback raises the browser's loop error.
    public async Task DisposeAsync()
    {
        if (_page is null)
        {
            return;
        }

        await Settled();
        var errors = await _page.EvaluateAsync<string[]>("() => window.nsErrors");
        await _page.Context.DisposeAsync();

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1366, 768)]
    [InlineData(1024, 720)]
    [InlineData(390, 844)]
    public async Task InAPanel_TheBoxEndsWithThePanel_AndTheDatesStandAboveTheLastRow(int width, int height)
    {
        await Open("/?host=panel", width, height);

        var read = await Until(r => r.Fills);
        Assert.True(read.Bar > 0, "the sideways scrollbar takes no room, so the reading proves nothing of it");
        Assert.True(read.NowInView);

        await Wheel();

        read = await Until(r => r.BoxScrolled);
        Assert.True(read.DatesOverTheLastRow, read.ToString());
    }

    [Fact]
    public async Task InATab_TheBoxEndsWithThePanel()
    {
        await Open("/?host=tab");
        await Tab("Schedule");
        await Until(r => r.Fills);

        await Wheel();

        var read = await Until(r => r.BoxScrolled);
        Assert.True(read.DatesOverTheLastRow, read.ToString());
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("tab")]
    public async Task TheBox_FollowsTheRoomThatChanges(string place)
    {
        await Open($"/?host={place}");

        if (place == "tab")
        {
            await Tab("Schedule");
        }

        var first = await Until(r => r.Fills);

        await Press("Line");
        var line = await Until(r => r.Fills && r.Below >= 24);
        Assert.True(line.BoxHeight < first.BoxHeight - 20, line.ToString());

        await Press("Filters");
        var filters = await Until(r => r.Fills && r.BoxHeight < line.BoxHeight - 60);

        await _page.SetViewportSizeAsync(1280, 900);
        await Until(r => r.Fills && Math.Abs(r.BoxHeight - filters.BoxHeight - 180) <= 2);

        await _page.SetViewportSizeAsync(1280, 720);
        await Press("Line");
        await Press("Filters");
        await Until(r => r.Fills && Math.Abs(r.BoxHeight - first.BoxHeight) <= 1);
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("tab")]
    public async Task WithNoRoomForFiveRows_TheBoxKeepsThem_AndTheSurfaceScrollsTheRest(string place)
    {
        await Open($"/?host={place}");

        if (place == "tab")
        {
            await Tab("Schedule");
        }

        // The window that leaves the surface a little more than the box's least, and the timeline,
        // under what stands above it, less.
        var read = await Until(r => r.Fills);
        var least = read.Dates + 5 * read.RowHeight + read.Bar;
        await _page.SetViewportSizeAsync(1280, (int)(720 - read.SurfaceHeight + least + 12));

        read = await Until(r => r.SurfaceScrolls && Math.Abs(r.BoxHeight - least) <= 1);

        await Wheel();

        read = await Until(r => r.BoxScrolled && r.SurfaceEnd);
        Assert.True(read.DatesOverTheLastRow, read.ToString());
    }

    [Fact]
    public async Task ShownFromAHiddenTab_ItOpensOnToday()
    {
        await Open("/?host=tab");
        await Tab("Schedule");

        var read = await Until(r => r.NowInView);
        Assert.True(read.Left > 0);
        Assert.True(read.NowOffCentre < 20, read.ToString());
        await Assertions.Expect(_page.Locator(".ns-timeline-month", new() { HasText = "December 2026" })).ToBeInViewportAsync();
    }

    [Fact]
    public async Task RightToLeft_ItOpensOnToday()
    {
        await Open("/?host=panel");
        await _page.EvaluateAsync("() => document.documentElement.dir = 'rtl'");
        await Press("Earlier");

        var read = await Until(r => r.NowInView && r.Left < 0);
        Assert.True(read.NowOffCentre < 20, read.ToString());
    }

    [Fact]
    public async Task ShownFromAHiddenTab_WithTodayOutsideItsDays_ItOpensOnTheFirst()
    {
        await Open("/?host=tab&now=2027-06-01");
        await Tab("Schedule");
        await Settled();

        Assert.Equal(0, (await Now()).Left);
    }

    [Fact]
    public async Task BackFromAnotherTab_ItStaysWhereThePersonLeftIt()
    {
        await Open("/?host=tab");
        await Tab("Schedule");
        await Until(r => r.NowInView && r.Fills);
        await _page.EvaluateAsync("() => document.querySelector('.ns-timeline').scrollTo(320, 96)");

        await Tab("Data");
        await Assertions.Expect(_page.Locator(".ns-timeline")).ToBeHiddenAsync();
        await Settled();
        await Tab("Schedule");
        await Settled();

        var left = await _page.EvaluateAsync<double[]>(
            "() => { const box = document.querySelector('.ns-timeline'); return [box.scrollLeft, box.scrollTop]; }");
        Assert.Equal([320, 96], left);
    }

    [Fact]
    public async Task AnotherFirstDay_OpensAgain_AndTheSameOneStays()
    {
        await Open("/?host=panel");
        await Until(r => r.NowInView);
        await _page.EvaluateAsync("() => document.querySelector('.ns-timeline').scrollLeft = 320");

        await Press("Row");
        await Assertions.Expect(_page.Locator(".ns-timeline-label")).ToHaveCountAsync(31);
        await Settled();
        Assert.Equal(320, (await Now()).Left);

        await Press("Earlier");
        await Until(r => r.NowInView);
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("open")]
    public async Task RowsThatFit_AreTheBoxsHeight(string place)
    {
        await Open($"/?host={place}&rows=4");
        await Settled();

        var read = await Now();
        Assert.Equal(read.Rows + read.Bar, read.BoxHeight, 1.0);
        Assert.True(place == "open" || !read.SurfaceScrolls, read.ToString());
    }

    [Fact]
    public async Task OnASurfaceThatDoesNotScroll_TheWindowBoundsTheBox()
    {
        await Open("/?host=open");
        await Settled();

        var read = await Now();
        Assert.True(read.Rows > 720);
        Assert.InRange(read.BoxHeight, 600, 720);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-64)]
    public async Task AMovableBar_DragsToAnotherDay(int scrolled)
    {
        await Open("/?host=panel");
        await Until(r => r.NowInView);
        await _page.EvaluateAsync("by => document.querySelector('.ns-timeline').scrollLeft += by", scrolled);

        await DragFiveDays();
    }

    // Slower than any drag: the bar is dropped before the grab's measure is back.
    [Fact]
    public async Task AMovableBar_DroppedBeforeItsGrabIsMeasured_StillMoves()
    {
        await Open("/?host=panel");
        await Until(r => r.NowInView);
        await _page.EvaluateAsync("""
            () => {
                const measure = nsapp.fractionAcross;
                nsapp.fractionAcross = (track, x) => {
                    const fraction = measure(track, x);
                    return new Promise(done => setTimeout(() => done(fraction), 1000));
                };
            }
            """);

        await DragFiveDays();
    }

    async Task DragFiveDays()
    {
        var day = await _page.Locator(".ns-timeline-day").First.EvaluateAsync<double>("e => e.getBoundingClientRect().width");
        var bar = await _page.Locator(".ns-timeline-movable").BoundingBoxAsync() ?? throw new InvalidOperationException("no bar");
        var y = bar.Y + bar.Height / 2;

        await _page.Mouse.MoveAsync(bar.X + 8, y);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(bar.X + 20, y, new() { Steps = 4 });
        await _page.Mouse.MoveAsync((float)(bar.X + 8 + 5 * day), y, new() { Steps = 8 });
        await _page.Mouse.UpAsync();

        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("2026-12-31");
    }

    // The path counts days and rows in its own box; what it joins is read on screen.
    [Fact]
    public async Task ALink_LeavesItsBarsEnd_AndReachesTheOthersStart()
    {
        await Open("/?host=panel");
        await Until(r => r.NowInView);

        var off = await _page.EvaluateAsync<double[]>("""
            () => {
                const path = document.querySelector('.ns-timeline-link').getBoundingClientRect();
                const bars = [...document.querySelectorAll('.ns-timeline-bar')].slice(0, 2).map(b => b.getBoundingClientRect());
                const middle = r => (r.top + r.bottom) / 2;
                return [path.left - bars[0].right, path.right - bars[1].left, path.top - middle(bars[0]), path.bottom - middle(bars[1])];
            }
            """);

        Assert.All(off, gap => Assert.InRange(gap, -4, 4));
    }

    // Read from the picture, because the lines answer no hit test: whatever changes over a name
    // when the lines are taken away is a line drawn over it.
    [Theory]
    [InlineData(1280, 720, false)]
    [InlineData(390, 844, false)]
    [InlineData(1280, 720, true)]
    [InlineData(390, 844, true)]
    public async Task NoLine_IsDrawnOverAPinnedName(int width, int height, bool rightToLeft)
    {
        await OpenNamed(width, height, rightToLeft);
        await NamesCoverTheLines();

        // Each line behind the column and then behind the part of the long name that runs past it,
        // with the rows at the top and moved.
        var seen = new HashSet<(int Line, bool Group)>();
        var past = new HashSet<int>();

        foreach (var down in new[] { 0, 40 })
        {
            for (var line = 0; line < Lines.Length; line++)
            {
                foreach (var beyond in new[] { false, true })
                {
                    await Bring(line, beyond, down);

                    foreach (var name in await NamesCoverTheLines())
                    {
                        if (name.Behind[line])
                        {
                            seen.Add((line, name.Group));

                            if (beyond && name.Past > 0)
                            {
                                past.Add(line);
                            }
                        }
                    }
                }
            }
        }

        Assert.Equal(2 * Lines.Length, seen.Count);
        Assert.Equal(Lines.Length, past.Count);
    }

    // The reading above, over a name put back under the lines: it finds that kind and no other.
    [Theory]
    [InlineData(".ns-timeline-group > span", true)]
    [InlineData(".ns-timeline-label", false)]
    public async Task ANameUnderTheLines_IsFound(string name, bool group)
    {
        await OpenNamed(1280, 720, rightToLeft: false);
        await _page.AddStyleTagAsync(new() { Content = name + " { z-index: auto !important; }" });
        await Bring(line: 0, beyond: false, down: 0);

        var names = await _page.EvaluateAsync<Name[]>(Names, Lines);
        var changed = await Changed(names.Select(n => new[] { n.Left, n.Top, n.Right, n.Bottom }).ToArray());
        var crossed = names.Zip(changed).Where(pair => pair.Second > 0).Select(pair => pair.First.Group).ToArray();

        Assert.NotEmpty(crossed);
        Assert.All(crossed, kind => Assert.Equal(group, kind));
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(390, 844)]
    public async Task AGroupsRow_IsOneColor_AndTheLinesCrossTheDaysItsNameLeavesFree(int width, int height)
    {
        await OpenNamed(width, height, rightToLeft: false);
        var groups = (await _page.EvaluateAsync<Name[]>(Names, Lines)).Where(n => n.Group).ToArray();
        Assert.Equal(3, groups.Length);

        // Past the short name, the today line is there at every height of the row.
        var last = groups[^1];
        var free = await Changed([[last.Right, last.Top, last.BoxRight, last.Bottom]]);
        Assert.True(free[0] >= Math.Floor(last.Bottom - last.Top), $"{free[0]} pixels of the lines over the free days");

        // Without its text and the lines, each height of a row is one color from end to end.
        await _page.AddStyleTagAsync(new() { Content = Hidden + ".ns-timeline-group { color: transparent !important; }" });
        await Settled();
        var picture = await Picture();
        var uneven = await _page.EvaluateAsync<int[]>(
            Unevenness,
            new object[] { picture, groups.Select(n => new[] { n.BoxLeft, n.Top, n.BoxRight, n.Bottom }).ToArray() });
        Assert.All(uneven, count => Assert.Equal(0, count));
    }

    // The scales, on a range of 850 days that is wider than the box in the three.
    const string Scaling = """
        () => {
            const box = document.querySelector('.ns-timeline');
            const rect = e => e.getBoundingClientRect();
            const corner = rect(box.querySelector('.ns-timeline-corner'));
            const track = rect(box.querySelector('.ns-timeline-track'));
            const day = track.width / 850;
            const rtl = getComputedStyle(box).direction === 'rtl';
            const middle = rtl
                ? (rect(box).right - box.clientWidth + corner.left) / 2
                : (corner.right + rect(box).left + box.clientWidth) / 2;
            return {
                day, left: box.scrollLeft, top: box.scrollTop,
                middle: Math.floor((rtl ? track.right - middle : middle - track.left) / day),
                nowDay: Math.round((new Date('2026-12-28') - new Date('2026-08-30')) / 864e5),
            };
        }
        """;

    public sealed record Scaled
    {
        public double Day { get; init; }
        public double Left { get; init; }
        public double Top { get; init; }
        public int Middle { get; init; }
        public int NowDay { get; init; }
    }

    Task<Scaled> Scale()
    {
        return _page.EvaluateAsync<Scaled>(Scaling);
    }

    async Task ChangeTo(string scale)
    {
        await Press(scale);
        await Assertions.Expect(_page.Locator(scale == "Days" ? ".ns-timeline:not(.ns-timeline-weeks):not(.ns-timeline-months)" : $".ns-timeline-{scale.ToLowerInvariant()}")).ToHaveCountAsync(1);
        await Settled();
    }

    async Task OpenScaled(string scale, string more = "", int width = 1280)
    {
        await Open($"/?host=panel&scale={scale}{more}", width);
        await Until(r => r.NowInView);
        await Settled();
    }

    async Task<LocatorBoundingBoxResult> Box(string selector)
    {
        return await _page.Locator(selector).First.BoundingBoxAsync() ?? throw new InvalidOperationException(selector);
    }

    [Fact]
    public async Task ADay_IsNarrowerInWeeks_AndNarrowerStillInMonths_AndAWholeMonthsNameIsWhole()
    {
        await OpenScaled("Days");
        var widths = new List<double>();

        foreach (var scale in new[] { "Days", "Weeks", "Months" })
        {
            await ChangeTo(scale);
            widths.Add((await Scale()).Day);

            // The first and the last are cut by the range.
            var cut = await _page.EvaluateAsync<string[]>("""
                () => {
                    const cut = [];
                    for (const month of [...document.querySelectorAll('.ns-timeline-month')].slice(1, -1)) {
                        const name = month.firstElementChild, english = name.textContent;
                        const spanish = new Date(english.trim() + ' 1').toLocaleString('es', { month: 'long' }) + english.trim().slice(-5);
                        for (const text of [english, spanish]) {
                            name.textContent = text;
                            if (name.getBoundingClientRect().width > month.clientWidth) cut.push(text);
                        }
                        name.textContent = english;
                    }
                    return cut;
                }
                """);
            Assert.Empty(cut);
        }

        Assert.True(widths[0] > widths[1] * 1.5 && widths[1] > widths[2] * 1.5, string.Join(" ", widths));
        Assert.Equal(4, widths[2], 0.1);
    }

    [Theory]
    [InlineData("Days", 14)]
    [InlineData("Weeks", 28)]
    // Its last day holds the mark, which is wider than the day.
    [InlineData("Months", 122)]
    public async Task ARangeThatFits_FillsItsSurface(string scale, int days)
    {
        await Open($"/?host=panel&scale={scale}&days={days}&now=2026-09-01");
        await Settled();

        var over = await _page.EvaluateAsync<double[]>("""
            () => {
                const box = document.querySelector('.ns-timeline');
                return [box.firstElementChild.getBoundingClientRect().width - box.clientWidth, box.scrollWidth - box.clientWidth];
            }
            """);
        Assert.All(over, gap => Assert.InRange(gap, -1, 1));
    }

    [Theory]
    [InlineData("Weeks")]
    [InlineData("Months")]
    public async Task InEveryScale_ALinkMeetsItsBars(string scale)
    {
        await OpenScaled(scale);

        var off = await _page.EvaluateAsync<double[]>("""
            () => {
                const path = document.querySelector('.ns-timeline-link').getBoundingClientRect();
                const [from, to] = [...document.querySelectorAll('.ns-timeline-bar')].map(b => b.getBoundingClientRect());
                const middle = r => (r.top + r.bottom) / 2;
                return [path.left - from.right, path.right - to.left, path.top - middle(from), path.bottom - middle(to)];
            }
            """);

        Assert.All(off, gap => Assert.InRange(gap, -4, 4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherScale_KeepsTheDayInTheMiddle_AndTheRows(bool rightToLeft)
    {
        await OpenScaled("Days");

        if (rightToLeft)
        {
            await _page.EvaluateAsync("() => document.documentElement.dir = 'rtl'");
            await Settled();
        }

        // Far enough in for the narrowest scale to centre it, and nowhere near today.
        await _page.EvaluateAsync("by => document.querySelector('.ns-timeline').scrollTo(by, 100)", rightToLeft ? -12000 : 12000);
        await Settled();
        var first = await Scale();
        Assert.Equal(100, first.Top);
        Assert.True(first.Middle - first.NowDay > 100, first.ToString());

        foreach (var scale in new[] { "Weeks", "Months", "Days", "Months", "Weeks", "Days" })
        {
            await ChangeTo(scale);
            var read = await Scale();
            Assert.Equal((first.Middle, first.Top), (read.Middle, read.Top));
        }
    }

    [Fact]
    public async Task ADayTheEndsDoNotLetReachTheMiddle_IsAsNearAsTheyAllow()
    {
        await OpenScaled("Days");
        await _page.EvaluateAsync("() => document.querySelector('.ns-timeline').scrollLeft = 0");
        await Settled();

        await ChangeTo("Months");

        Assert.Equal(0, (await Scale()).Left);
    }

    [Fact]
    public async Task AScaleChangedInAClosedTab_KeepsTheDayInTheMiddle()
    {
        await Open("/?host=tab&scale=Days");
        await Tab("Schedule");
        await Until(r => r.NowInView);
        await _page.EvaluateAsync("() => document.querySelector('.ns-timeline').scrollTo(12000, 100)");
        await Settled();
        var first = await Scale();

        await Tab("Data");
        await Assertions.Expect(_page.Locator(".ns-timeline")).ToBeHiddenAsync();
        await ChangeTo("Weeks");
        await Tab("Schedule");
        await Settled();

        var read = await Scale();
        Assert.Equal((first.Middle, first.Top), (read.Middle, read.Top));
    }

    [Theory]
    [InlineData("Days")]
    [InlineData("Weeks")]
    [InlineData("Months")]
    public async Task ABarOfOneDay_IsAsWideAsAMark_OnItsDay_AndIsPressed(string scale)
    {
        await OpenScaled(scale);

        // The bar's width, a mark's, and how far each one's middle is from its day's.
        var read = await _page.EvaluateAsync<double[]>("""
            () => {
                const rect = e => e.getBoundingClientRect();
                const middle = r => (r.left + r.right) / 2;
                const track = rect(document.querySelector('.ns-timeline-track'));
                const index = Math.round((new Date('2026-12-29') - new Date('2026-08-30')) / 864e5);
                const day = track.left + (index + 0.5) * track.width / 850;
                const bar = document.querySelector('.ns-timeline-bar[aria-label=Day]');
                const mark = document.querySelector('.ns-timeline-mark');
                return [rect(bar).width, mark.offsetWidth, middle(rect(bar)) - day, middle(rect(mark)) - day];
            }
            """);
        Assert.True(read[0] >= read[1] - 0.01, string.Join(" ", read));
        Assert.All(read[2..], off => Assert.InRange(off, -0.6, 0.6));

        await _page.GetByRole(AriaRole.Button, new() { Name = "Day", Exact = true }).ClickAsync();
        await _page.GetByRole(AriaRole.Button, new() { Name = "Mark", Exact = true }).ClickAsync();
        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("Day;Mark;");
    }

    async Task Drag(float x, float y, float byX, float byY)
    {
        await _page.Mouse.MoveAsync(x, y);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(x + byX, y + byY, new() { Steps = 5 });
        await _page.Mouse.UpAsync();
        await Settled();
    }

    Task<string> Cursor(float x, float y)
    {
        return _page.EvaluateAsync<string>("at => getComputedStyle(document.elementFromPoint(at.x, at.y)).cursor", new { x = (double)x, y = (double)y });
    }

    // From the free days of a row, from a group's, from a bar that does not move and from a mark.
    [Theory]
    [InlineData("Days", ".ns-timeline-label:text-is('Fixed')", 300)]
    [InlineData("Days", ".ns-timeline-group > span", 300)]
    [InlineData("Days", ".ns-timeline-bar[aria-label=Fixed]", null)]
    [InlineData("Weeks", ".ns-timeline-mark", null)]
    [InlineData("Months", ".ns-timeline-movable, .ns-timeline-bar[aria-label=Movable]", null)]
    public async Task TheMouse_DragsTheTimeline_AndReportsNoClickNorMove(string scale, string from, int? beside)
    {
        await OpenScaled(scale);
        // Room to go both ways, with the group's row still in view.
        await _page.EvaluateAsync("""
            () => {
                const box = document.querySelector('.ns-timeline');
                box.scrollTo(Math.max(box.scrollLeft, 100), 10);
            }
            """);
        await Settled();
        var start = await Scale();

        var box = await Box(from);
        var x = box.X + (beside ?? box.Width / 2);
        var y = box.Y + box.Height / 2;
        Assert.Equal("grab", await Cursor(x, y));

        await _page.Mouse.MoveAsync(x, y);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(x - 90, y - 30, new() { Steps = 5 });
        Assert.Equal("grabbing", await Cursor(x - 90, y - 30));

        var read = await Scale();
        Assert.Equal((start.Left + 90, start.Top + 30), (read.Left, read.Top));

        // Back past where it began, and let go over the names.
        await _page.Mouse.MoveAsync(x + 50, y + 10, new() { Steps = 5 });
        await _page.Mouse.UpAsync();
        await Settled();
        read = await Scale();
        Assert.Equal((start.Left - 50, start.Top - 10), (read.Left, read.Top));
        Assert.NotEqual("grabbing", await Cursor(x, y));

        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("");
        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("");
    }

    [Theory]
    [InlineData(".ns-timeline-label:text-is('Fixed')")]
    [InlineData(".ns-timeline-group > span")]
    [InlineData(".ns-timeline-day >> visible=true")]
    [InlineData(".ns-timeline-month >> visible=true")]
    public async Task TheNamesAndTheDates_StartNoDrag(string from)
    {
        await OpenScaled("Days");
        var start = await Scale();
        var name = await Box(".ns-timeline-corner");
        var box = await Box(from);

        // A date is pressed where it can be seen, beside the names.
        var x = from.Contains("day") || from.Contains("month") ? name.X + name.Width + 200 : box.X + 20;
        var y = box.Y + box.Height / 2;
        Assert.DoesNotContain("grab", await Cursor(x, y));

        await Drag(x, y, 80, 40);

        Assert.Equal(start, await Scale());
    }

    [Fact]
    public async Task AClickRightAfterADrag_ReportsItsItem_AndSoDoesAPressThatBarelyMoved()
    {
        await OpenScaled("Days");
        var bar = await Box(".ns-timeline-bar[aria-label=Fixed]");
        var x = bar.X + bar.Width / 2;
        var y = bar.Y + bar.Height / 2;

        await Drag(x, y, -60, 0);
        await _page.Mouse.ClickAsync(x - 60, y);
        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("Fixed;");

        var start = await Scale();
        await Drag(x - 60, y, 3, 0);
        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("Fixed;Fixed;");
        Assert.Equal(start, await Scale());

        await Drag(x - 60, y, 4, 0);
        Assert.Equal(start.Left - 4, (await Scale()).Left);
        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("Fixed;Fixed;");
    }

    // The finger's scroll is the browser's own, so the page's drag must leave its press alone; the
    // same events from a mouse are taken, or the reading would prove nothing.
    [Theory]
    [InlineData("touch", 0)]
    [InlineData("mouse", 60)]
    public async Task AFingersPress_IsNotTakenByTheDrag(string pointer, int moved)
    {
        await OpenScaled("Days");
        var start = await Scale();

        await _page.EvaluateAsync("""
            pointer => {
                const track = document.querySelector('.ns-timeline-track');
                // No pointer of the browser's stands behind these events to capture.
                document.querySelector('.ns-timeline').setPointerCapture = () => { };
                const fire = (type, x, buttons) => track.dispatchEvent(new PointerEvent(type, {
                    bubbles: true, cancelable: true, pointerType: pointer, pointerId: 7, button: 0, buttons, clientX: x, clientY: 300,
                }));
                fire('pointerdown', 700, 1);
                fire('pointermove', 670, 1);
                fire('pointermove', 640, 1);
                fire('pointerup', 640, 0);
            }
            """, pointer);
        await Settled();

        Assert.Equal(start.Left + moved, (await Scale()).Left);
    }

    [Theory]
    [InlineData("Days", false)]
    [InlineData("Weeks", false)]
    [InlineData("Days", true)]
    [InlineData("Weeks", true)]
    public async Task AMovableBar_MovesAlone_InDaysAndInWeeks_OverShadedDaysToo(string scale, bool shaded)
    {
        await OpenScaled(scale, $"&shaded={shaded}");
        await Assertions.Expect(_page.Locator(".ns-timeline-tint")).ToHaveCountAsync(shaded ? 850 : 0);
        var start = await Scale();
        var bar = await Box(".ns-timeline-movable");
        var y = bar.Y + bar.Height / 2;

        await _page.Mouse.MoveAsync(bar.X + 6, y);
        await _page.Mouse.DownAsync();
        await _page.Mouse.MoveAsync(bar.X + 16, y, new() { Steps = 4 });
        await _page.Mouse.MoveAsync((float)(bar.X + 6 + 5 * start.Day), y, new() { Steps = 8 });
        await _page.Mouse.UpAsync();

        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("2026-12-31");
        await Assertions.Expect(_page.Locator("data")).ToHaveTextAsync("");
        Assert.Equal(start, await Scale());
    }

    // Read from the picture, as the lines are: what changes when the washes are taken away is what
    // they paint.
    [Theory]
    [InlineData("Days", false)]
    [InlineData("Weeks", false)]
    [InlineData("Months", false)]
    [InlineData("Days", true)]
    public async Task AShadedDay_IsUnderWhatIsDrawnOnIt_AndUnderTheNamesAndTheDates(string scale, bool rightToLeft)
    {
        await OpenScaled(scale, "&shaded=true");

        if (rightToLeft)
        {
            await _page.EvaluateAsync("() => document.documentElement.dir = 'rtl'");
            await Press("Earlier");
            await Until(r => r.NowInView);
            await Settled();
        }

        var ends = await _page.EvaluateAsync<double[]>("""
            () => {
                const rect = s => document.querySelector(s).getBoundingClientRect();
                const wash = rect('.ns-timeline-tint');
                return [wash.top - rect('.ns-timeline-corner').bottom, wash.bottom - rect('.ns-timeline-grid').bottom];
            }
            """);
        Assert.All(ends, gap => Assert.InRange(gap, -1, 1));

        // Rows scrolled under the dates, the first ones still in view.
        await _page.EvaluateAsync("() => document.querySelector('.ns-timeline').scrollTop = 10");
        await Settled();

        // Pixels inside each edge, clear of what an edge shares with the ground beside it.
        var areas = await _page.EvaluateAsync<double[][]>("""
            () => {
                const box = document.querySelector('.ns-timeline');
                const rect = s => box.querySelector(s).getBoundingClientRect();
                const inside = (r, by) => [r.left + by, r.top + by, r.right - by, r.bottom - by];
                const middle = r => [(r.left + r.right) / 2 - 2, (r.top + r.bottom) / 2 - 2, (r.left + r.right) / 2 + 2, (r.top + r.bottom) / 2 + 2];
                const view = box.getBoundingClientRect(), corner = rect('.ns-timeline-corner');
                const track = box.querySelectorAll('.ns-timeline-track')[1].getBoundingClientRect(), group = rect('.ns-timeline-group');
                const floor = view.top + box.clientHeight;
                const bar = rect('.ns-timeline-bar[aria-label=Fixed]'), now = rect('.ns-timeline-now');
                const rtl = getComputedStyle(box).direction === 'rtl';
                const free = rtl ? [view.right - box.clientWidth + 1, corner.left - 1] : [corner.right + 1, view.left + box.clientWidth - 1];
                return [
                    [view.left + 1, view.top + 1, view.left + box.clientWidth - 1, corner.bottom - 1],
                    [corner.left + 1, corner.bottom + 1, corner.right - 1, floor - 1],
                    inside(bar, 5),
                    middle(rect('.ns-timeline-mark')),
                    [Math.ceil(now.left), corner.bottom + 1, Math.floor(now.right), floor - 1],
                    [free[0], track.top + 1, free[1], track.top + 3],
                    [free[0], Math.max(group.top, corner.bottom) + 1, free[1], group.bottom - 2],
                ];
            }
            """);
        Assert.All(areas, area => Assert.True(area[2] > area[0] && area[3] > area[1], string.Join(" ", area)));

        var painted = await Changed(areas, ".ns-timeline-tint { visibility: hidden !important; }");
        var where = string.Join(" ", painted);
        Assert.True(painted[..5].All(count => count == 0), $"dates, names, bar, mark, today line, free row, group's row: {where}");

        // The free pixels of a row and of a group's, but for the lines that cross them.
        foreach (var free in new[] { 5, 6 })
        {
            var area = areas[free];
            Assert.True(painted[free] > 0.7 * (area[2] - area[0]) * (area[3] - area[1]), where);
        }
    }

    [Theory]
    [InlineData("Days", ".ns-timeline-day", "31.* · Closed$")]
    [InlineData("Weeks", ".ns-timeline-week", "28[^·]*31[^·]* · Closed$")]
    public async Task AShadedDaysName_IsReadWithItsDate_AndDrawnNowhere(string scale, string date, string read)
    {
        await OpenScaled(scale, "&shaded=true");
        var named = _page.Locator(date, new() { Has = _page.Locator(".ns-timeline-spoken") });

        await Assertions.Expect(named).ToHaveCountAsync(1);
        await Assertions.Expect(named.Locator(".ns-timeline-spoken")).ToHaveTextAsync(new Regex(read));

        // The picture is the same without it, and so is the width of what scrolls.
        var width = await _page.EvaluateAsync<int>("() => document.querySelector('.ns-timeline').scrollWidth");
        var painted = await Changed([[0, 0, 1280, 720]], ".ns-timeline-spoken { display: none !important; }");
        Assert.Equal(0, painted[0]);
        await _page.AddStyleTagAsync(new() { Content = ".ns-timeline-spoken { display: none !important; }" });
        Assert.Equal(width, await _page.EvaluateAsync<int>("() => document.querySelector('.ns-timeline').scrollWidth"));
    }

    async Task OpenNamed(int width, int height, bool rightToLeft)
    {
        await Open("/?host=panel&named=true", width, height);

        if (rightToLeft)
        {
            await _page.EvaluateAsync("() => document.documentElement.dir = 'rtl'");
            await Press("Earlier");
        }

        await Until(r => r.NowInView && r.Fills);
        await Settled();
    }

    // Scrolls the line to the middle of the names' column, or of what the long name has past it.
    async Task Bring(int line, bool beyond, int down)
    {
        await _page.EvaluateAsync("""
            ([line, beyond, down]) => {
                const box = document.querySelector('.ns-timeline');
                const middle = (a, b) => (a + b) / 2;
                const corner = box.querySelector('.ns-timeline-corner').getBoundingClientRect();
                const names = [...box.querySelectorAll('.ns-timeline-group > span')].map(e => e.getBoundingClientRect());
                const long = names.reduce((a, b) => b.width > a.width ? b : a);
                const rtl = getComputedStyle(box).direction === 'rtl';
                const to = !beyond ? middle(corner.left, corner.right)
                    : rtl ? middle(long.left, corner.left) : middle(corner.right, long.right);
                const rect = box.querySelector(line).getBoundingClientRect();
                box.scrollTop = down;
                box.scrollLeft += Math.round(middle(rect.left, rect.right) - to);
            }
            """, new object[] { Lines[line], beyond, down });
        await Settled();
    }

    async Task<Name[]> NamesCoverTheLines()
    {
        var names = await _page.EvaluateAsync<Name[]>(Names, Lines);
        var changed = await Changed(names.Select(n => new[] { n.Left, n.Top, n.Right, n.Bottom }).ToArray());

        Assert.Contains(names, n => n.Group);
        Assert.Contains(names, n => !n.Group);
        Assert.All(names.Zip(changed), pair => Assert.True(pair.Second == 0, $"{pair.Second} pixels of a line over '{pair.First.Text}'"));

        return names;
    }

    // How many pixels of each area the lines paint, or whatever else the style hides.
    async Task<int[]> Changed(double[][] areas, string hidden = Hidden)
    {
        var with = await Picture();
        var style = await _page.AddStyleTagAsync(new() { Content = hidden });
        await Settled();
        var without = await Picture();
        await style.EvaluateAsync("e => e.remove()");
        await Settled();

        return await _page.EvaluateAsync<int[]>(Differences, new object[] { with, without, areas });
    }

    async Task<string> Picture()
    {
        return Convert.ToBase64String(await _page.ScreenshotAsync());
    }

    async Task Open(string address, int width = 1280, int height = 720)
    {
        _page = await host.Open(address, width, height);
        await _page.Locator(".ns-timeline").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await Settled();
    }

    Task Tab(string name)
    {
        return _page.GetByRole(AriaRole.Tab, new() { Name = name }).ClickAsync();
    }

    Task Press(string name)
    {
        return _page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
    }

    // The wheel turned over the timeline until neither it nor what is around it moves.
    async Task Wheel()
    {
        await _page.Locator(".ns-timeline").HoverAsync();

        for (var i = 0; i < 40; i++)
        {
            await _page.Mouse.WheelAsync(0, 200);
            await Settled();
        }
    }

    // Two frames: what one asks of the next is done.
    Task Settled()
    {
        return _page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(done))))");
    }

    Task<Read> Now()
    {
        return _page.EvaluateAsync<Read>(Reading);
    }

    async Task<Read> Until(Func<Read, bool> holds)
    {
        var patience = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            var read = await Now();

            if (holds(read))
            {
                return read;
            }

            Assert.True(DateTime.UtcNow < patience, read.ToString());
            await Settled();
        }
    }
}
