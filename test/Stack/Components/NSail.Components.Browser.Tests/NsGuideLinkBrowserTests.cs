// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>Where the guide's "?" stands in a header, laid out by a real browser: clear of every
/// other control, and flush with the row's edge where it is the last one.</summary>
public sealed class NsGuideLinkBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    // A control answers a press where the browser's own hit test finds it, asked one pixel inside
    // its left and right edges and at its middle.
    const string Reading = """
        () => {
            const guide = document.querySelector('.ns-guide-link');
            const group = guide.closest('.ms-auto');
            const row = group.parentElement;
            const name = e => e.getAttribute('aria-label') ?? e.textContent.trim();
            const rect = e => e.getBoundingClientRect();
            const controls = [...row.querySelectorAll('a, button')].filter(e => rect(e).width > 0);
            const box = rect(guide);
            const overlaps = [];
            const deaf = [];
            for (const other of controls.filter(e => e !== guide)) {
                const r = rect(other);
                const width = Math.min(box.right, r.right) - Math.max(box.left, r.left);
                const height = Math.min(box.bottom, r.bottom) - Math.max(box.top, r.top);
                if (width > 0.01 && height > 0.01) {
                    overlaps.push(`${name(guide)} / ${name(other)}: ${width.toFixed(1)}x${height.toFixed(1)} px shared`);
                }
            }
            for (const control of controls) {
                const r = rect(control);
                const middle = (r.top + r.bottom) / 2;
                for (const x of [r.left + 1, (r.left + r.right) / 2, r.right - 1]) {
                    if (!control.contains(document.elementFromPoint(x, middle))) {
                        deaf.push(`${name(control)} at ${(x - r.left).toFixed(1)} of ${r.width.toFixed(1)} px`);
                    }
                }
            }
            const next = controls[controls.indexOf(guide) + 1];
            const icon = guide.querySelector('svg');
            return {
                overlaps,
                deaf,
                controls: controls.map(name),
                iconOnly: guide.classList.contains('mud-icon-button'),
                boxToRow: rect(row).right - box.right,
                glyphToRow: rect(row).right - rect(icon).right,
                toNext: next ? rect(next).left - box.right : null,
            };
        }
        """;

    const string CloseToRow = """
        () => {
            const close = document.querySelector('.ms-auto button[aria-label="Close"]');
            const row = close.closest('.ms-auto').parentElement;
            return row.getBoundingClientRect().right - close.getBoundingClientRect().right;
        }
        """;

    const string GlyphToAct = """
        () => {
            const act = [...document.querySelectorAll('button')].find(e => e.textContent.trim() === 'New');
            const icon = document.querySelector('.ns-guide-link svg');
            return act.getBoundingClientRect().right - icon.getBoundingClientRect().right;
        }
        """;

    IPage _page = null!;

    public sealed record Read
    {
        public string[] Overlaps { get; init; } = [];

        /// <summary>The points where a press meant for a control lands on something else.</summary>
        public string[] Deaf { get; init; } = [];

        public string[] Controls { get; init; } = [];
        public bool IconOnly { get; init; }
        public double BoxToRow { get; init; }
        public double GlyphToRow { get; init; }

        /// <summary>From the "?" to the control after it; none where it is the last.</summary>
        public double? ToNext { get; init; }

        public override string ToString()
        {
            return $"overlaps [{string.Join("; ", Overlaps)}], deaf [{string.Join("; ", Deaf)}], controls [{string.Join(", ", Controls)}], "
                + $"box to row {BoxToRow}, glyph to row {GlyphToRow}, to next {ToNext}";
        }
    }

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
    [InlineData("drawer", 1600)]
    [InlineData("drawer", 1280)]
    [InlineData("drawer", 390)]
    [InlineData("dialog", 1600)]
    [InlineData("dialog", 1280)]
    [InlineData("dialog", 390)]
    [InlineData("bar", 1280)]
    [InlineData("bar", 390)]
    [InlineData("main-after", 1280)]
    [InlineData("main-after", 390)]
    public async Task WithAControlAfterIt_NeitherCoversTheOther(string header, int width)
    {
        var read = await Open(header, width);

        Assert.True(read.IconOnly, read.ToString());
        Assert.True(read.Overlaps.Length == 0, read.ToString());
        Assert.True(read.Deaf.Length == 0, read.ToString());
        Near(4, read.ToNext, read);
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task LastInTheHeader_ItsGlyphEndsFlushWithTheRow(int width)
    {
        var read = await Open("main", width);

        Assert.True(read.IconOnly, read.ToString());
        Assert.Null(read.ToNext);
        Near(0, read.GlyphToRow, read);
        Assert.True(read.Overlaps.Length == 0, read.ToString());
    }

    [Theory]
    [InlineData(1600)]
    [InlineData(390)]
    public async Task LastInTheHeader_ItsGlyphEndsOnTheToolbarsLastAct(int width)
    {
        await Show("/?header=main&act=true", width, ".ns-guide-link");

        var distance = await _page.EvaluateAsync<double>(GlyphToAct);

        Assert.True(Math.Abs(distance) <= 0.5, $"The glyph ends {distance} px short of the act.");
    }

    [Theory]
    [InlineData("drawer", false, 1600)]
    [InlineData("drawer", true, 1600)]
    [InlineData("drawer", false, 390)]
    [InlineData("drawer", true, 390)]
    [InlineData("dialog", false, 1600)]
    [InlineData("dialog", true, 1600)]
    [InlineData("dialog", false, 390)]
    [InlineData("dialog", true, 390)]
    public async Task OnAnOverlay_CloseEndsFlushWithTheRowWithOrWithoutTheGuide(string header, bool guided, int width)
    {
        await Show($"/?header={header}&unguided={!guided}", width, ".ms-auto button[aria-label='Close']");

        Assert.Equal(guided ? 1 : 0, await _page.Locator(".ns-guide-link").CountAsync());

        var distance = await _page.EvaluateAsync<double>(CloseToRow);

        Assert.True(Math.Abs(distance) <= 0.5, $"Close ends {distance} px short of the row.");
    }

    [Theory]
    [InlineData("main", 1280)]
    [InlineData("main", 390)]
    [InlineData("drawer", 1280)]
    [InlineData("drawer", 390)]
    public async Task ShowingItsWord_ItKeepsItsOwnBox(string header, int width)
    {
        var read = await Open(header, width, worded: true);

        Assert.False(read.IconOnly, read.ToString());
        Assert.True(read.Overlaps.Length == 0, read.ToString());

        if (header == "main")
        {
            Near(0, read.BoxToRow, read);
        }
        else
        {
            Near(4, read.ToNext, read);
        }
    }

    static void Near(double expected, double? actual, Read read)
    {
        Assert.True(actual is { } value && Math.Abs(expected - value) <= 0.5, $"{expected} is {actual} in {read}");
    }

    async Task<Read> Open(string header, int width, bool worded = false)
    {
        await Show($"/?header={header}&worded={worded}", width, ".ns-guide-link");

        return await _page.EvaluateAsync<Read>(Reading);
    }

    async Task Show(string address, int width, string awaited)
    {
        _page = await host.Open(address, width);

        await _page.Locator(awaited).WaitForAsync();

        // Below its breakpoint the menu closes itself over the header.
        if (width < 960)
        {
            await _page.Locator(".ns-nav-drawer.mud-drawer--closed").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        }

        await _page.EvaluateAsync("async () => { await document.fonts.ready; await new Promise(done => setTimeout(done, 400)); }");
    }
}
