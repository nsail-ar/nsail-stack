// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>What only a browser says of an open menu: where each row's icon, words and check are
/// drawn, and which keys open a submenu.</summary>
public sealed class NsMenuBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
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
    [InlineData(1280)]
    [InlineData(390)]
    public async Task EveryRowsWordsStartOnOneLine_WithAnIconAndWithout(int width)
    {
        await Open("mixed", width);

        var rows = await Rows();
        var icons = rows.Where(row => row.Icon is not null).ToArray();

        Assert.Equal(["Home", "Sign out", "Chosen", "My account", "Language"], rows.Select(row => row.Words));
        Assert.Equal(["Home", "My account"], icons.Select(row => row.Words));
        Assert.All(rows, row => Assert.Equal(rows[0].Start, row.Start, 1.0));
        Assert.All(icons, row => Assert.Equal(icons[0].Icon!.Value, row.Icon!.Value, 1.0));
        Assert.All(icons, row => Assert.True(row.Icon < row.Start, $"the icon of {row.Words} stands past its words"));
    }

    // 12px is the vendor's own padding of a dense row; the check also leaves the room of the
    // arrow another row draws.
    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task WithNoIcon_TheWordsStartAtTheRowsPadding_AndTheCheckStaysAtItsFarEdge(int width)
    {
        await Open("plain", width);

        var rows = await Rows();

        Assert.Equal(5, rows.Length);
        Assert.All(rows, row => Assert.Null(row.Icon));
        Assert.All(rows, row => Assert.Equal(12, row.Start, 0.5));
        Assert.Equal(48, Assert.Single(rows, row => row.Check is not null).Check!.Value, 0.5);
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("ArrowRight")]
    public async Task ByKeyboard_ASubmenusRowWithAnIconOpensIt(string key)
    {
        await Open("mixed", 1280, byKeyboard: true);

        await Assertions.Expect(Row("Home")).ToBeFocusedAsync();

        foreach (var name in new[] { "Sign out", "Chosen", "My account" })
        {
            await _page.Keyboard.PressAsync("ArrowDown");
            await Assertions.Expect(Row(name)).ToBeFocusedAsync();
        }

        await _page.Keyboard.PressAsync(key);
        await Assertions.Expect(Row("Password")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task ByClick_ASubmenusRowWithAnIconOpensIt()
    {
        await Open("mixed", 1280);

        await Row("My account").ClickAsync();
        await Assertions.Expect(Row("Password")).ToBeVisibleAsync();
    }

    public sealed record Drawn
    {
        public string Words { get; init; } = "";

        /// <summary>From the row's left edge to its words'.</summary>
        public double Start { get; init; }

        /// <summary>From the row's left edge to its icon's.</summary>
        public double? Icon { get; init; }

        /// <summary>From the check's right edge to the row's.</summary>
        public double? Check { get; init; }
    }

    async Task Open(string kind, int width, bool byKeyboard = false)
    {
        _page = await host.Open($"/?menu={kind}", width);

        var trigger = _page.GetByRole(AriaRole.Button, new() { Name = "Session", Exact = true });

        if (byKeyboard)
        {
            await trigger.FocusAsync();
            await _page.Keyboard.PressAsync("Enter");
        }
        else
        {
            await trigger.ClickAsync();
        }

        await Assertions.Expect(Row("Language")).ToBeVisibleAsync();
        await _page.EvaluateAsync("() => document.fonts.ready");
    }

    ILocator Row(string name)
    {
        var named = new LocatorGetByRoleOptions { Name = name, Exact = true };
        var menu = _page.GetByRole(AriaRole.Menu);

        return menu.GetByRole(AriaRole.Menuitem, named).Or(menu.GetByRole(AriaRole.Menuitemradio, named));
    }

    // The popover opens through a transition, so the boxes are read once it has ended.
    Task<Drawn[]> Rows()
    {
        return _page.EvaluateAsync<Drawn[]>("""
            async () => {
                await Promise.all(document.getAnimations().filter(a => a instanceof CSSTransition).map(a => a.finished.catch(() => null)));
                return [...document.querySelectorAll('.mud-popover-open .mud-menu-item')].map(row => {
                    const box = row.getBoundingClientRect();
                    const words = document.createRange();
                    const walker = document.createTreeWalker(row, NodeFilter.SHOW_TEXT, n => n.data.trim() ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_SKIP);
                    words.selectNodeContents(walker.nextNode());
                    const icon = row.querySelector(':scope > .mud-menu-item-icon');
                    const check = row.querySelector('.ns-menu-item-check');
                    return {
                        words: words.toString().trim(),
                        start: words.getBoundingClientRect().left - box.left,
                        icon: icon && icon.getBoundingClientRect().left - box.left,
                        check: check && box.right - check.getBoundingClientRect().right,
                    };
                });
            }
            """);
    }
}
