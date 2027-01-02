// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>The companion region's two sizes as a browser draws them: what each covers, where the
/// keys and the focus go, and what the page under it keeps.</summary>
public sealed class NsCompanionBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const double Side = 380;
    const double Measure = 42 * 16;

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
    [InlineData(960)]
    [InlineData(1280)]
    public async Task Asked_ItCoversTheWholeWindow_AndAskedAgainItReturnsToTheSide(int width)
    {
        await Open(width);

        await Press("Size");
        await ExpectFilled(width);
        await Assertions.Expect(Button("Size")).ToBeFocusedAsync();

        Assert.True(await CoversEverything());

        await Press("Size");
        await ExpectSide(width);
        await Assertions.Expect(Button("Size")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task AnOpenAside_IsCoveredToo_AndStandsToItsLeftAfterwards()
    {
        await Open(1280, "/companion?aside=companion%2Fcard");

        var aside = _page.Locator(".ns-drawer.mud-drawer--open");
        await Assertions.Expect(aside).ToBeVisibleAsync();

        await Press("Size");
        await ExpectFilled(1280);
        Assert.True(await CoversEverything());

        await Press("Size");
        await ExpectSide(1280);
        await Assertions.Expect(aside).ToBeVisibleAsync();

        var box = (await aside.BoundingBoxAsync())!;
        Assert.Equal(1280 - Side, box.X + box.Width, 1.0);
    }

    [Theory]
    [InlineData(960)]
    [InlineData(1280)]
    [InlineData(1600)]
    public async Task FillingTheScreen_TheThreadAndTheBoxShareOneColumn_AndATableTakesMore(int width)
    {
        await Open(width);
        await Press("Size");
        await ExpectFilled(width);

        var drawn = await _page.EvaluateAsync<Column>("""
            () => {
                const box = el => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right }; };
                const bubbles = [...document.querySelectorAll('.ns-companion .ns-bubble')];
                return {
                    ours: box(bubbles[0]),
                    theirs: box(bubbles[1]),
                    wide: box(bubbles[2].querySelector('table')),
                    wideBubble: box(bubbles[2]),
                    beside: box(bubbles[2].querySelector('p')),
                    narrowBubble: box(bubbles[3]),
                    note: box(bubbles[4]),
                    composer: box(document.querySelector('.ns-companion .ns-send')),
                };
            }
            """);

        Assert.Equal(Measure, drawn.Composer.Width, 1.0);
        Assert.Equal(width / 2.0, drawn.Composer.Middle, 1.0);

        // The side each stands on is the column's, 8px in for its tail.
        Assert.Equal(drawn.Composer.Right - 8, drawn.Ours.Right, 1.0);
        Assert.Equal(drawn.Composer.Left + 8, drawn.Theirs.Left, 1.0);
        Assert.Equal(drawn.Composer.Left, drawn.Note.Left, 1.0);
        Assert.Equal(drawn.Composer.Right, drawn.Note.Right, 1.0);
        Assert.Equal(drawn.Theirs.Left, drawn.NarrowBubble.Left, 1.0);
        Assert.All(new[] { drawn.Ours, drawn.Theirs, drawn.NarrowBubble, drawn.Beside }, box => Assert.InRange(box.Width, 400, Measure));

        Assert.True(drawn.Wide.Width > Measure, $"the table is {drawn.Wide.Width}px wide");
        Assert.InRange(drawn.WideBubble.Left, 0, drawn.Composer.Left);
        Assert.InRange(drawn.WideBubble.Right, drawn.Composer.Right, width);
        Assert.Equal(width / 2.0, drawn.Beside.Middle, 1.0);
    }

    [Fact]
    public async Task Escape_ReturnsItToTheSide_ThenCloses_AndThePageBehindNeverHearsIt()
    {
        await Open(1280);
        await Press("Size");
        await ExpectFilled(1280);

        await _page.Keyboard.PressAsync("Escape");
        await ExpectSide(1280);

        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Region).ToHaveCountAsync(0);
        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("0");
    }

    [Fact]
    public async Task AMenuOpenInside_TakesEscapeFirst()
    {
        await Open(1280);
        await Press("Size");
        await ExpectFilled(1280);

        await Button("Options").ClickAsync();
        var option = _page.GetByRole(AriaRole.Menuitem, new() { Name = "Option", Exact = true });
        await Assertions.Expect(option).ToBeVisibleAsync();

        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(option).ToBeHiddenAsync();
        await ExpectFilled(1280);

        await Assertions.Expect(Button("Options")).ToBeFocusedAsync();
        await _page.Keyboard.PressAsync("Escape");
        await ExpectSide(1280);
    }

    // The page under it is hidden with its boxes standing, so its keys are asked about too.
    [Fact]
    public async Task ThePagesOwnSaveKey_IsNotPressedUnseen()
    {
        await Open(1280);
        await Press("Size");
        await ExpectFilled(1280);

        await _page.Keyboard.PressAsync("Control+s");
        await Press("Size");
        await ExpectSide(1280);
        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("0");

        await _page.Keyboard.PressAsync("Control+s");
        await Assertions.Expect(_page.Locator("output")).ToHaveTextAsync("1");
    }

    [Theory]
    [InlineData("Second")]
    [InlineData("Filter")]
    [InlineData("Modal")]
    [InlineData("Aside")]
    public async Task AMoveOfTheAddress_ReturnsItToTheSide(string move)
    {
        await Open(1280);
        await Press("Size");
        await ExpectFilled(1280);

        await Press(move);
        await ExpectSide(1280);

        switch (move)
        {
            // The arrival's focus lands on the screen's name, which a page still hidden refuses.
            case "Second":
                await Assertions.Expect(_page.GetByRole(AriaRole.Heading, new() { Name = "Second" })).ToBeFocusedAsync();
                break;
            case "Modal" or "Aside":
                await Assertions.Expect(_page.GetByText("Card", new() { Exact = true })).ToBeVisibleAsync();
                await _page.Keyboard.PressAsync("Escape");
                await Assertions.Expect(_page.GetByText("Card", new() { Exact = true })).ToHaveCountAsync(0);
                await ExpectSide(1280);
                break;
        }
    }

    [Fact]
    public async Task AMoveTheGuardStops_LeavesItFillingTheScreen_WithTheQuestionOnTop()
    {
        await Open(1280);
        await Press("Change");
        await Press("Size");
        await ExpectFilled(1280);

        await Press("Second");

        var question = _page.Locator(".mud-dialog");
        await Assertions.Expect(question).ToBeVisibleAsync();
        await ExpectFilled(1280);
        Assert.True(await question.EvaluateAsync<bool>("""
            el => { const r = el.getBoundingClientRect(); return el.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)); }
            """));

        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(question).ToHaveCountAsync(0);
        await ExpectFilled(1280);
        Assert.EndsWith("/companion", _page.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FillingTheScreen_TabNeverReachesThePage_AndThePageIsThereAfterIt()
    {
        await Open(1280);

        var typed = _page.GetByLabel("Typed");
        await typed.FillAsync("half written");
        var scrolled = await _page.EvaluateAsync<double>("() => { const s = document.querySelector('#ns-content .ns-scroll-shadow'); s.scrollTop = 1e6; return s.scrollTop; }");
        Assert.True(scrolled > 0);
        var page = await PageWidth();

        await Press("Size");
        await ExpectFilled(1280);
        Assert.Equal(page, await PageWidth());

        await _page.GetByLabel("Message").FocusAsync();
        Assert.Empty(await Walk());

        await Press("Size");
        await ExpectSide(1280);
        Assert.Equal(scrolled, await _page.EvaluateAsync<double>("() => document.querySelector('#ns-content .ns-scroll-shadow').scrollTop"));
        await Assertions.Expect(typed).ToHaveValueAsync("half written");
        Assert.NotEmpty(await Walk());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NarrowedWhileItFillsTheScreen_TheXAndEscapeCloseIt(bool byEscape)
    {
        await Open(1280);
        await Press("Size");
        await ExpectFilled(1280);

        await _page.SetViewportSizeAsync(390, 720);
        await ExpectFilled(390);

        // The map folds when the vendor reports the new width, which is what the region reads too.
        await Assertions.Expect(_page.Locator(".ns-nav-drawer.mud-drawer--closed")).ToHaveCountAsync(1);

        var exit = _page.Locator(".ns-companion-exit").GetByRole(AriaRole.Button);
        await Assertions.Expect(exit).ToBeVisibleAsync();

        if (byEscape)
        {
            await _page.Keyboard.PressAsync("Escape");
        }
        else
        {
            await exit.ClickAsync();
        }

        await Assertions.Expect(Region).ToHaveCountAsync(0);
    }

    public sealed record Edges
    {
        public double Left { get; init; }

        public double Right { get; init; }

        public double Width => Right - Left;

        public double Middle => (Left + Right) / 2;
    }

    public sealed record Column
    {
        public Edges Ours { get; init; } = new();

        public Edges Theirs { get; init; } = new();

        public Edges Wide { get; init; } = new();

        public Edges WideBubble { get; init; } = new();

        /// <summary>The words in the bubble that holds the wide table.</summary>
        public Edges Beside { get; init; } = new();

        public Edges NarrowBubble { get; init; } = new();

        public Edges Note { get; init; } = new();

        public Edges Composer { get; init; } = new();
    }

    ILocator Region => _page.Locator(".ns-companion");

    ILocator Button(string name)
    {
        return _page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    Task Press(string name)
    {
        return Button(name).ClickAsync();
    }

    async Task Open(int width, string address = "/companion")
    {
        _page = await host.Open(address, width);

        await Press("Door");
        await ExpectSide(width);
        await _page.EvaluateAsync("() => document.fonts.ready");
    }

    Task ExpectSide(int width)
    {
        return ExpectBox(width - Side, Side);
    }

    Task ExpectFilled(int width)
    {
        return ExpectBox(0, width);
    }

    async Task ExpectBox(double left, double width)
    {
        var box = "";

        try
        {
            await _page.WaitForFunctionAsync("""
                ([left, width]) => {
                    const box = document.querySelector('.ns-companion')?.getBoundingClientRect();
                    return box && Math.abs(box.left - left) < 1 && Math.abs(box.width - width) < 1 && box.top === 0 && Math.abs(box.height - innerHeight) < 1;
                }
                """, new[] { left, width }, new() { Timeout = 10000 });
        }
        catch (TimeoutException)
        {
            box = await _page.EvaluateAsync<string>("() => JSON.stringify(document.querySelector('.ns-companion')?.getBoundingClientRect() ?? 'closed')");
        }

        Assert.True(box.Length == 0, $"the region should stand at {left}px, {width}px wide, and is {box}");
    }

    // The corners, the middle and the map's own place all answer with the region.
    Task<bool> CoversEverything()
    {
        return _page.EvaluateAsync<bool>("""
            () => [[2, 2], [innerWidth - 3, 2], [2, innerHeight - 3], [innerWidth - 3, innerHeight - 3], [innerWidth / 2, innerHeight / 2], [140, 300]]
                .every(([x, y]) => document.elementFromPoint(x, y)?.closest('.ns-companion'))
            """);
    }

    Task<double> PageWidth()
    {
        return _page.EvaluateAsync<double>("() => document.querySelector('#ns-content').getBoundingClientRect().width");
    }

    // What takes the focus outside the region, over more stops than the region holds.
    async Task<string[]> Walk()
    {
        var outside = new List<string>();

        for (var i = 0; i < 30; i++)
        {
            await _page.Keyboard.PressAsync("Tab");

            var landed = await _page.EvaluateAsync<string?>("""
                () => {
                    const el = document.activeElement;
                    return !el || el === document.body || el.closest('.ns-companion') ? null : el.outerHTML.slice(0, 120);
                }
                """);

            if (landed is not null)
            {
                outside.Add(landed);
            }
        }

        return [.. outside];
    }
}
