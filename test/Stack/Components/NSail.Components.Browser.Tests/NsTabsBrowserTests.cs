// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>What only a browser says of a strip of tabs: how much room its words are given, when
/// it scrolls, and which tab a refused submit brings into it.</summary>
public sealed class NsTabsBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const int Phone = 390;

    IPage _page = null!;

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
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(2, null)]
    [InlineData(1, "first")]
    [InlineData(2, "first")]
    [InlineData(0, "last")]
    [InlineData(1, "both")]
    public async Task TabsThatFitWithLessRoom_AreWholeAndWithoutArrows(int shows, string? empty)
    {
        await Open($"/?tabs=three&shows={shows}&empty={empty}", Phone);

        if (empty is not null)
        {
            await Refuse(empty == "both" ? 2 : 1);
        }

        var strip = await Settled();

        Assert.Equal(0, strip.Arrows);
        Assert.All(strip.Tabs, tab => AssertWhole(strip, tab));
    }

    // The strip that was too narrow is the one that holds arrows to take back.
    [Fact]
    public async Task AStripWidenedUntilItsTabsFit_LosesItsArrows()
    {
        await Open("/?tabs=three", 320);
        Assert.Equal(2, (await Settled()).Arrows);

        await _page.SetViewportSizeAsync(Phone, 720);
        await Assertions.Expect(Arrows).ToHaveCountAsync(0);

        var strip = await Settled();

        Assert.Equal(0, strip.Arrows);
        Assert.All(strip.Tabs, tab => AssertWhole(strip, tab));
    }

    [Theory]
    [InlineData("first", 7, 0, 0)]
    [InlineData("last", 0, 7, 7)]
    [InlineData("both", 3, 0, 0)]
    public async Task ARefusalOnTabsNotShowing_BringsTheFirstMarkedOneIntoTheStrip(string empty, int shows, int marked, int lands)
    {
        await Open($"/?tabs=many&shows={shows}&empty={empty}", Phone);
        var before = await Settled();
        Assert.False(before.Holds(before.Tabs[marked]));

        await Refuse(empty == "both" ? 2 : 1);
        await _page.WaitForFunctionAsync("""
            index => {
                const strip = document.querySelector('.mud-tabs-tabbar-content').getBoundingClientRect();
                const tab = document.querySelectorAll('.mud-tab')[index].getBoundingClientRect();
                return tab.left >= strip.left - 0.5 && tab.right <= strip.right + 0.5;
            }
            """, lands);

        var after = await Settled();

        AssertWhole(after, after.Tabs[lands]);
        Assert.True(after.Tabs[lands].Dot);
        Assert.Equal(shows, Array.FindIndex(after.Tabs, tab => tab.Selected));
        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("0");

        // The strip's own arrows go on from there, to its other end.
        await Walk(lands == 0 ? Arrows.Last : Arrows.First, 7 - lands);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("both")]
    public async Task ARefusalOnTheTabShowing_TakesTheCursor_AndTheStripStays(string empty)
    {
        await Open($"/?tabs=many&empty={empty}", Phone);
        await Settled();
        await Arrows.Last.ClickAsync();
        var before = await Settled();
        Assert.False(before.Holds(before.Tabs[0]));

        await Refuse(empty == "both" ? 2 : 1);
        await Assertions.Expect(_page.GetByLabel("First")).ToBeFocusedAsync();

        var after = await Settled();

        Assert.Equal(before.Tabs.Select(tab => tab.Left), after.Tabs.Select(tab => tab.Left));
    }

    // 12px a side, and 8 more after a word that carries the mark.
    [Fact]
    public async Task TabsThatFit_KeepTheirUsualRoom()
    {
        await Open("/?tabs=three&shows=1&empty=first", 1280);
        await Refuse(1);

        var strip = await Settled();

        Assert.Equal(0, strip.Arrows);
        Assert.All(strip.Tabs, tab =>
        {
            Assert.Equal(12, tab.TextLeft - tab.Left, 0.1);
            Assert.Equal(tab.Dot ? 20 : 12, tab.Right - tab.TextRight, 0.1);
            Assert.Equal(48, tab.Bottom - tab.Top, 0.1);
        });
        Assert.Equal([true, false, false], strip.Tabs.Select(tab => tab.Dot));
        Assert.Equal(strip.Tabs[0].TextRight + 4, strip.Tabs[0].DotLeft, 0.1);
    }

    [Fact]
    public async Task TabsTooWideEvenTightened_ScrollBehindTheirArrows_AndTheLastIsReached()
    {
        await Open("/?tabs=many", Phone);

        Assert.Equal(2, (await Settled()).Arrows);

        await Walk(Arrows.Last, 7);
        await Tab("Adjuntos").ClickAsync();

        await Assertions.Expect(Tab("Adjuntos")).ToHaveAttributeAsync("aria-selected", "true");
    }

    [Theory]
    [InlineData(Phone, true)]
    [InlineData(1280, false)]
    public async Task TheActsTakeALineUnderTheTabs_OnlyWhereBothDoNotFit(int width, bool under)
    {
        await Open("/?tabs=three&acted=true", width);

        var strip = await Settled();
        var act = (await _page.GetByRole(AriaRole.Button, new() { Name = "Agregar" }).BoundingBoxAsync())!;

        Assert.Equal(0, strip.Arrows);
        Assert.All(strip.Tabs, tab => AssertWhole(strip, tab));
        Assert.Equal(under, act.Y >= strip.Tabs[0].Bottom);
    }

    [Fact]
    public async Task ATightenedTab_IsPressedOverTheWholeHeight_AndTheStripIsOneStop()
    {
        await Open("/?tabs=three", Phone);
        var strip = await Settled();

        foreach (var (tab, index) in strip.Tabs.Select((tab, index) => (tab, index)))
        {
            foreach (var (x, y) in new[] { (tab.Left + 1, strip.Top + 1), (tab.Right - 1, strip.Bottom - 1) })
            {
                Assert.Equal(index, await _page.EvaluateAsync<int>(
                    "([x, y]) => [...document.querySelectorAll('.mud-tab')].indexOf(document.elementFromPoint(x, y).closest('.mud-tab'))",
                    new[] { x, y }));
            }
        }

        await Tab("Detalles").FocusAsync();
        await _page.Keyboard.PressAsync("ArrowRight");
        await Assertions.Expect(Tab("Documentos")).ToBeFocusedAsync();
        await _page.Keyboard.PressAsync("ArrowLeft");
        await Assertions.Expect(Tab("Detalles")).ToBeFocusedAsync();
        await _page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(_page.GetByLabel("First")).ToBeFocusedAsync();
        await _page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(Tab("Detalles")).ToBeFocusedAsync();
    }

    public sealed record Strip
    {
        public int Arrows { get; init; }
        public double Left { get; init; }
        public double Right { get; init; }
        public double Top { get; init; }
        public double Bottom { get; init; }
        public Header[] Tabs { get; init; } = [];

        // Half a pixel: the vendor decides by whole ones.
        public bool Holds(Header tab)
        {
            return tab.Left >= Left - 0.5 && tab.Right <= Right + 0.5;
        }
    }

    public sealed record Header
    {
        public double Left { get; init; }
        public double Right { get; init; }
        public double Top { get; init; }
        public double Bottom { get; init; }
        public double TextLeft { get; init; }
        public double TextRight { get; init; }
        public int Lines { get; init; }
        public bool Selected { get; init; }
        public bool Dot { get; init; }
        public double DotLeft { get; init; }
        public double DotRight { get; init; }
    }

    static void AssertWhole(Strip strip, Header tab)
    {
        Assert.True(strip.Holds(tab), $"the tab stands at {tab.Left}-{tab.Right}, its strip at {strip.Left}-{strip.Right}");
        Assert.True(tab.TextLeft >= tab.Left && tab.TextRight <= tab.Right, "the words run past their tab");
        Assert.Equal(1, tab.Lines);

        if (tab.Dot)
        {
            Assert.True(tab.DotLeft >= tab.TextRight, "the mark covers the words");
            Assert.True(tab.DotRight <= tab.Right + 0.1, "the mark runs past its tab");
        }
    }

    ILocator Arrows => _page.Locator(".mud-tabs-scroll-button button");

    ILocator Tab(string name)
    {
        return _page.GetByRole(AriaRole.Tab, new() { Name = name });
    }

    // The slider is drawn by the vendor's first layout of the strip, the one that decides on the
    // arrows.
    async Task Open(string address, int width)
    {
        _page = await host.Open(address, width);
        await Assertions.Expect(_page.Locator(".mud-tab-slider")).ToBeAttachedAsync();
        await _page.EvaluateAsync("() => document.fonts.ready");
    }

    async Task Refuse(int marks)
    {
        await _page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(_page.Locator(".mud-tab .mud-badge-dot")).ToHaveCountAsync(marks);
    }

    // Presses an arrow until the strip holds the tab, one page at a time.
    async Task Walk(ILocator arrow, int index)
    {
        for (var strip = await Settled(); !strip.Holds(strip.Tabs[index]); strip = await Settled())
        {
            await arrow.ClickAsync(new() { Timeout = 5000 });
        }
    }

    // The strip once it has stood still for longer than the vendor takes to answer a change of
    // size, which it reports at most every 200ms.
    Task<Strip> Settled()
    {
        return _page.EvaluateAsync<Strip>("""
            async () => {
                const read = () => {
                    const box = e => e.getBoundingClientRect();
                    const strip = box(document.querySelector('.mud-tabs-tabbar-content'));
                    return {
                        arrows: document.querySelectorAll('.mud-tabs-scroll-button').length,
                        left: strip.left, right: strip.right, top: strip.top, bottom: strip.bottom,
                        tabs: [...document.querySelectorAll('.mud-tab')].map(tab => {
                            const words = document.createRange();
                            words.selectNodeContents([...tab.childNodes].find(n => n.nodeType === 3 && n.data.trim()));
                            const dot = tab.querySelector('.mud-badge-dot');
                            return {
                                left: box(tab).left, right: box(tab).right, top: box(tab).top, bottom: box(tab).bottom,
                                textLeft: box(words).left, textRight: box(words).right, lines: words.getClientRects().length,
                                selected: tab.getAttribute('aria-selected') === 'true',
                                dot: !!dot, dotLeft: dot ? box(dot).left : 0, dotRight: dot ? box(dot).right : 0,
                            };
                        }),
                    };
                };
                let last = '', since = performance.now();
                for (;;) {
                    const now = read(), text = JSON.stringify(now);
                    if (text !== last) { last = text; since = performance.now(); }
                    if (performance.now() - since > 800) return now;
                    await new Promise(done => setTimeout(done, 50));
                }
            }
            """);
    }
}
