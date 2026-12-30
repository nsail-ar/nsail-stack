// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>The scroll edge of a panel as a browser paints it, read off the pixels: how dark each
/// row is, where the shadow ends and whether anything is left of it at rest.</summary>
public sealed class NsScrollShadowBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const string DarkDrawer = "#201f1b";
    const string LightDrawer = "#fcfbf9";
    const int Tallest = 40;

    // The ground of the panel down its start edge, where nothing of its content stands: each row's
    // mean over the eight pixels a dithered gradient repeats in.
    const string Painted = """
        async png => {
            const bytes = Uint8Array.from(atob(png), c => c.charCodeAt(0));
            const image = await createImageBitmap(new Blob([bytes], { type: 'image/png' }), { colorSpaceConversion: 'none' });
            const canvas = new OffscreenCanvas(image.width, image.height).getContext('2d');
            canvas.drawImage(image, 0, 0);
            const box = window.nsScroller.getBoundingClientRect();
            const top = Math.ceil(box.top);
            const data = canvas.getImageData(Math.ceil(box.left), top, 8, Math.floor(box.bottom) - top).data;
            return Array.from({ length: data.length / 32 }, (_, row) => [0, 1, 2].map(channel => {
                let sum = 0;
                for (let x = 0; x < 8; x++)
                    sum += data[row * 32 + x * 4 + channel];
                return sum / 8;
            }));
        }
        """;

    // A browser with no scroll timelines, which paints the covers instead.
    const string WithoutTimelines = """
        () => {
            let dropped = 0;
            for (const sheet of document.styleSheets)
                for (let i = sheet.cssRules.length - 1; i >= 0; i--)
                    if (sheet.cssRules[i].conditionText?.includes('animation-timeline')) {
                        sheet.deleteRule(i);
                        dropped++;
                    }
            return dropped;
        }
        """;

    IPage _page = null!;

    public static TheoryData<string, bool> Hosts => new()
    {
        { "content", true }, { "content", false },
        { "drawer", true }, { "drawer", false },
        { "modal", true }, { "modal", false },
        { "dialog", true }, { "dialog", false },
        { "menu", true }, { "menu", false },
    };

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_page is not null)
        {
            await _page.Context.DisposeAsync();
        }
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task APanelWithMoreToScroll_FadesAtBothEdges(string where, bool dark)
    {
        await Open($"/?frame={where}&dark={dark}");
        await Scroll(200);

        var rows = await Rows();

        AssertSoft(rows);
        AssertFades(rows);
        AssertFades([.. rows.Reverse()]);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task WithoutScrollTimelines_ItFadesAlike(string where, bool dark)
    {
        await Open($"/?frame={where}&dark={dark}");
        Assert.Equal(1, await _page.EvaluateAsync<int>(WithoutTimelines));
        await Scroll(200);

        var rows = await Rows();

        AssertSoft(rows, dithered: true);
        AssertFades(rows, dithered: true);
        AssertFades([.. rows.Reverse()], dithered: true);

        foreach (var end in new[] { 0, int.MaxValue })
        {
            await Scroll(end);
            AssertBareAt(await Rows(), top: end == 0);
        }
    }

    // Half of the first entry is under the search box.
    [Theory]
    [InlineData(true, DarkDrawer, 5, 8)]
    [InlineData(false, LightDrawer, 8, 14)]
    public async Task TheMenusShadow_IsAShadeOfItsGround(bool dark, string ground, int least, int most)
    {
        await Open($"/?frame=menu&dark={dark}");
        await Scroll(await _page.EvaluateAsync<int>("() => Math.round(window.nsScroller.querySelector('.mud-nav-link').getBoundingClientRect().height / 2)"));

        AssertStrength(await Rows(), ground, least, most);
    }

    [Fact]
    public async Task ALightMenuUnderTheDarkTheme_WearsTheLightStrength()
    {
        await Open($"/?frame=menu&dark=true&chrome={Uri.EscapeDataString(LightDrawer)}");
        await Scroll(200);

        AssertStrength(await Rows(), LightDrawer, 8, 14);
    }

    [Fact]
    public async Task WithNoThemePicked_ADeviceInDarkPaintsTheDarkOne()
    {
        await Open("/?frame=menu", deviceDark: true);
        await Scroll(200);

        AssertStrength(await Rows(), DarkDrawer, 5, 8);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task APanelWithNothingToScroll_ShowsNoShadow(string where, bool dark)
    {
        await Open($"/?frame={where}&dark={dark}&lines=2", height: 2000);
        Assert.Equal(0, await _page.EvaluateAsync<int>("() => window.nsScroller.scrollHeight - window.nsScroller.clientHeight"));

        AssertBare(await Rows());
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task APanelScrolledToAnEnd_ShowsNoShadowThere(string where, bool dark)
    {
        await Open($"/?frame={where}&dark={dark}");

        await Scroll(0);
        var start = await Rows();
        AssertBareAt(start, top: true);
        AssertFades([.. start.Reverse()]);

        await Scroll(int.MaxValue);
        var end = await Rows();
        AssertBareAt(end, top: false);
        AssertFades(end);
    }

    // A pixel at a time off the top: at no point does the shadow show an edge of its own.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ComingIntoSight_ItNeverShowsALine(bool dark, bool without)
    {
        await Open($"/?frame=content&dark={dark}");

        if (without)
        {
            await _page.EvaluateAsync<int>(WithoutTimelines);
        }

        foreach (var top in new[] { 1, 2, 4, 7, 12, 20, 30, 39, 41, 48, 56 })
        {
            await Scroll(top);
            AssertSoft(await Rows(), dithered: without);
        }
    }

    static void AssertStrength(double[][] rows, string ground, int least, int most)
    {
        Assert.Equal(ground, Hex(Ground(rows)));

        foreach (var edge in new[] { rows[0], rows[^1] })
        {
            Assert.All(Ground(rows).Zip(edge, (bare, painted) => bare - painted), drop => Assert.InRange(drop, least, most));
        }
    }

    static void AssertSoft(double[][] rows, bool dithered = false)
    {
        for (var row = 1; row < rows.Length; row++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                Assert.True(Math.Abs(rows[row][channel] - rows[row - 1][channel]) <= (dithered ? 1.1 : 1), $"row {row}: {Hex(rows[row - 1])} to {Hex(rows[row])}");
            }
        }
    }

    // Read on the brightest channel, which resolves the ramp the finest.
    static void AssertFades(double[][] rows, bool dithered = false)
    {
        var ground = Ground(rows);
        var channel = Array.IndexOf(ground, ground.Max());
        var drops = rows.Take(rows.Length / 2).Select(row => ground[channel] - row[channel]).ToArray();
        var height = Array.FindLastIndex(drops, drop => drop >= 0.5) + 1;
        var read = $"on {Hex(ground)}: {string.Join(' ', drops.Take(Tallest + 5).Select(drop => drop.ToString("0.#")))}";

        Assert.True(height is >= 24 and <= Tallest, $"{height}px {read}");
        Assert.True(drops.Zip(drops.Skip(1)).All(pair => pair.First >= pair.Second - (dithered ? 0.5 : 0)), read);

        // A mean over dithered pixels is off by as much as half a level.
        Assert.True(drops[height / 2] <= drops[0] / 3 + (dithered ? 0.5 : 0), read);

        foreach (var row in rows.Take(height))
        {
            var share = (ground[channel] - row[channel]) / ground[channel];

            Assert.All(ground.Zip(row), pair => Assert.True(Math.Abs(pair.First - pair.Second - pair.First * share) <= 1, $"{Hex(row)} {read}"));
        }
    }

    static void AssertBareAt(double[][] rows, bool top)
    {
        var ground = Ground(rows);

        Assert.All(top ? rows.Take(rows.Length / 2) : rows.Skip(rows.Length / 2), row => Assert.Equal(ground, row));
    }

    static void AssertBare(double[][] rows)
    {
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(rows[0], row));
    }

    static double[] Ground(double[][] rows)
    {
        return rows[rows.Length / 2];
    }

    static string Hex(double[] colour)
    {
        return "#" + string.Concat(colour.Select(channel => ((int)Math.Round(channel)).ToString("x2")));
    }

    async Task Open(string address, int height = 720, bool deviceDark = false)
    {
        _page = await host.Open(address, height: height, deviceDark: deviceDark);

        var scroller = address.Contains("frame=menu", StringComparison.Ordinal) ? ".ns-nav-drawer .ns-scroll-shadow"
            : address.Contains("frame=drawer", StringComparison.Ordinal) ? ".ns-drawer .ns-scroll-shadow"
            : address.Contains("frame=modal", StringComparison.Ordinal) ? ".ns-dialog .ns-scroll-shadow"
            : address.Contains("frame=dialog", StringComparison.Ordinal) ? ".mud-dialog .ns-scroll-shadow"
            : ".mud-main-content .ns-scroll-shadow";

        await _page.Locator(".ns-nav-drawer .mud-nav-link").First.WaitForAsync();
        await _page.Locator(scroller).WaitForAsync();
        await _page.EvaluateAsync("selector => { window.nsScroller = document.querySelector(selector); }", scroller);

        // A drawer slides in and a dialog fades in, and either takes the focus, whose ring crosses
        // the panel's edge.
        await _page.EvaluateAsync("""
            async () => {
                document.activeElement?.blur();
                await document.fonts.ready;
                await new Promise(done => setTimeout(done, 100));
                await Promise.all(document.getAnimations().filter(a => a.timeline === document.timeline && a.effect.getComputedTiming().endTime < 5000).map(a => a.finished.catch(() => {})));
            }
            """);
    }

    Task Scroll(int top)
    {
        return _page.EvaluateAsync("""
            async top => {
                window.nsScroller.scrollTop = top;
                for (let i = 0; i < 3; i++)
                    await new Promise(done => requestAnimationFrame(done));
            }
            """, top);
    }

    async Task<double[][]> Rows()
    {
        return await _page.EvaluateAsync<double[][]>(Painted, Convert.ToBase64String(await _page.ScreenshotAsync()));
    }
}
