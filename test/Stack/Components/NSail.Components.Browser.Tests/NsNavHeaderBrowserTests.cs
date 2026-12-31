// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>What stands between the lines of the menu's header, laid out by a real browser: the
/// name, the chip under it, the search box and the first entry.</summary>
public sealed class NsNavHeaderBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const string LongName = "Waterproofing and thermal insulation of the northern roof";

    const string Reading = """
        () => {
            const drawer = document.querySelector('.ns-nav-drawer');
            const rect = e => e.getBoundingClientRect();
            const brand = rect(drawer.querySelector('.ns-nav-brand'));
            const name = drawer.querySelector('.frame-name');
            const chip = drawer.querySelector('.mud-chip');
            const search = rect(drawer.querySelector('.ns-search-box'));
            const outline = rect(drawer.querySelector('.ns-search-box .mud-input-outlined-border'));
            const entry = rect(drawer.querySelector('.mud-nav-link'));
            const title = [...document.querySelectorAll('.mud-main-content *')].find(e => !e.children.length && e.textContent.trim() === 'Page');
            const middle = r => (r.top + r.bottom) / 2;
            const text = document.createRange();
            text.selectNodeContents(name);
            return {
                row: brand.height,
                nameTop: rect(name).top - brand.top,
                nameLines: rect(name).height / parseFloat(getComputedStyle(name).lineHeight),
                nameOffTitle: title ? middle(rect(name)) - middle(rect(title)) : 0,
                nameToChip: chip ? rect(chip).top - rect(name).bottom : 0,
                chipToSearch: chip ? search.top - rect(chip).bottom : 0,
                chipEnd: chip ? rect(drawer).right - rect(chip).right : 0,
                chipBeside: chip ? rect(chip).left - rect(name).right : 0,
                searchToEntry: entry.top - search.bottom,
                outlineOffMiddle: chip ? (outline.top - rect(chip).bottom) - (entry.top - outline.bottom) : 0,
                cut: [name, chip, drawer.querySelector('.frame-logo')].filter(e => e).some(e => {
                    const r = e === name ? text.getBoundingClientRect() : rect(e);
                    return r.left < brand.left || r.right > brand.right + 0.5 || r.top < brand.top || r.bottom > brand.bottom + 0.5
                        || e.scrollWidth > e.clientWidth + 2;
                }),
            };
        }
        """;

    IPage _page = null!;

    public sealed record Read
    {
        public double Row { get; init; }
        public double NameTop { get; init; }
        public double NameLines { get; init; }
        public double NameOffTitle { get; init; }
        public double NameToChip { get; init; }
        public double ChipToSearch { get; init; }
        public double ChipEnd { get; init; }
        public double ChipBeside { get; init; }
        public double SearchToEntry { get; init; }

        /// <summary>How far the box's painted outline is from standing midway between the chip and
        /// the first entry.</summary>
        public double OutlineOffMiddle { get; init; }

        public bool Cut { get; init; }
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
    [InlineData("line", false, "Store", 1280)]
    [InlineData("line", true, "Store", 1280)]
    [InlineData("line", false, LongName, 1280)]
    [InlineData("line", true, LongName, 1280)]
    [InlineData("stretch", false, "Store", 1280)]
    [InlineData("stretch", true, LongName, 1280)]
    [InlineData("line", false, "Store", 390)]
    [InlineData("line", true, LongName, 390)]
    public async Task AChipOnItsOwnLine_StandsBetweenTheNameAndTheSearchBoxWithNoBand(string chip, bool boxed, string name, int width)
    {
        await Open($"/?frame=menu&chip={chip}&boxed={boxed}&name={Uri.EscapeDataString(name)}", width);

        var read = await Now();

        Assert.True(name == LongName ? read.NameLines > 1.5 : Math.Abs(read.NameLines - 1) < 0.1, read.ToString());
        Near(0, read.NameToChip, read);
        Near(8, read.ChipToSearch, read);
        Near(8, read.SearchToEntry, read);
        Near(0, read.OutlineOffMiddle, read);
        Near(8, read.ChipEnd, read);
        Near(16, read.NameTop, read);
        Assert.False(read.Cut, read.ToString());
    }

    [Theory]
    [InlineData(null, false, 1280)]
    [InlineData(null, true, 1280)]
    [InlineData("beside", false, 1280)]
    [InlineData("beside", true, 1280)]
    [InlineData(null, false, 390)]
    [InlineData("beside", true, 390)]
    public async Task WithNoChipOnItsOwnLine_TheNameStaysLevelWithTheTitle(string? chip, bool boxed, int width)
    {
        await Open($"/?frame=menu&boxed={boxed}" + (chip is null ? "" : $"&chip={chip}"), width);

        var read = await Now();

        Near(64, read.Row, read);
        Near(16, read.NameTop, read);

        // At a phone's width the menu is a sheet over the title row, not beside it.
        if (width >= 960)
        {
            Near(0, read.NameOffTitle, read);
        }

        Near(8, read.SearchToEntry, read);
        Assert.False(read.Cut, read.ToString());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("beside", false)]
    [InlineData("beside", true)]
    public async Task ALongName_WrapsWholeAndClearOfItsChip(string? chip, bool boxed)
    {
        await Open($"/?frame=menu&boxed={boxed}&name={Uri.EscapeDataString(LongName)}" + (chip is null ? "" : $"&chip={chip}"));

        var read = await Now();

        Assert.True(read.NameLines > 1.5, read.ToString());
        Near(32 + 32 * Math.Round(read.NameLines), read.Row, read);
        Assert.True(read.ChipBeside >= 0, read.ToString());
        Assert.False(read.Cut, read.ToString());
    }

    static void Near(double expected, double actual, Read read)
    {
        Assert.True(Math.Abs(expected - actual) <= 0.5, $"{expected} is {actual} in {read}");
    }

    async Task Open(string address, int width = 1280)
    {
        _page = await host.Open(address, width);

        // Below its breakpoint the drawer closes itself, and the title row's toggle opens it.
        if (width < 960)
        {
            await _page.Locator(".ns-nav-drawer.mud-drawer--closed").WaitForAsync(new() { State = WaitForSelectorState.Attached });
            await _page.WaitForTimeoutAsync(400);
            await _page.Locator(".mud-main-content button").First.ClickAsync();
        }

        await _page.Locator(".ns-nav-drawer .mud-nav-link").First.WaitForAsync();
        await _page.EvaluateAsync("async () => { await document.fonts.ready; await new Promise(done => setTimeout(done, 400)); }");
    }

    Task<Read> Now()
    {
        return _page.EvaluateAsync<Read>(Reading);
    }
}
