// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>What only a browser says of the segmented control: which key moves the cursor and
/// where Tab leaves it, how wide each option is laid out, which words a narrow surface takes away
/// and what is painted on the picked one.</summary>
public sealed class NsSegmentedControlBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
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
    [InlineData("ltr")]
    [InlineData("rtl")]
    public async Task NeighboursTouch(string direction)
    {
        await Open("/?segmented=icons");
        await _page.EvaluateAsync("direction => document.documentElement.dir = direction", direction);

        var boxes = (await Boxes()).OrderBy(box => box.X).ToArray();

        Assert.Equal(3, boxes.Length);
        Assert.Equal(boxes[0].X + boxes[0].Width, boxes[1].X, 0.1);
        Assert.Equal(boxes[1].X + boxes[1].Width, boxes[2].X, 0.1);
        Assert.Single(boxes.Select(box => Math.Round(box.Height, 1)).Distinct());
    }

    [Fact]
    public async Task APress_ReportsOnce_AndThePickedOneNothing()
    {
        await Open("/?segmented=icons");

        await Option("Cronograma").ClickAsync();
        await Reported("timeline");
        await Assertions.Expect(Option("Cronograma")).ToBeCheckedAsync();
        await Assertions.Expect(Option("Lista")).Not.ToBeCheckedAsync();

        // The third press closes the wait: were the second reported, it would stand before it.
        await Option("Cronograma").ClickAsync();
        await Option("Tablero").ClickAsync();
        await Reported("timeline,board");
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("Space")]
    public async Task ByKeyboard_TheArrowsMove_AndOnlyEnterOrSpacePicks(string key)
    {
        await Open("/?segmented=icons");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Before" }).FocusAsync();

        await Press("Tab");
        await Assertions.Expect(Option("Lista")).ToBeFocusedAsync();

        await Press("ArrowRight");
        await Assertions.Expect(Option("Cronograma")).ToBeFocusedAsync();
        await Press("ArrowDown");
        await Assertions.Expect(Option("Tablero")).ToBeFocusedAsync();
        await Press("ArrowRight");
        await Assertions.Expect(Option("Lista")).ToBeFocusedAsync();
        await Press("ArrowLeft");
        await Assertions.Expect(Option("Tablero")).ToBeFocusedAsync();
        await Press("ArrowUp");
        await Assertions.Expect(Option("Cronograma")).ToBeFocusedAsync();
        await Assertions.Expect(Option("Lista")).ToBeCheckedAsync();
        Assert.Equal(0, await _page.EvaluateAsync<double>(
            "() => [...document.querySelectorAll('*')].reduce((most, e) => Math.max(most, e.scrollTop), 0)"));

        await Press(key);
        await Reported("timeline");
        await Press(key);
        await Press("ArrowRight");
        await Press(key);
        await Reported("timeline,board");
    }

    [Fact]
    public async Task RightToLeft_TheArrowsFollowTheEye()
    {
        await Open("/?segmented=icons");
        await _page.EvaluateAsync("() => document.documentElement.dir = 'rtl'");
        await Option("Lista").FocusAsync();

        await Press("ArrowLeft");
        await Assertions.Expect(Option("Cronograma")).ToBeFocusedAsync();
        await Press("ArrowRight");
        await Assertions.Expect(Option("Lista")).ToBeFocusedAsync();
    }

    // The option picked stands before the one reached, then after it: a second stop on either
    // side would hold the cursor in the group.
    [Theory]
    [InlineData("Lista", "Shift+Tab", "Before")]
    [InlineData("Lista", "Tab", "Nuevo")]
    [InlineData("Tablero", "Tab", "Nuevo")]
    [InlineData("Tablero", "Shift+Tab", "Before")]
    public async Task FromAnOptionReached_TabLeavesTheGroup_AndComesBackToThePicked(string picked, string key, string lands)
    {
        await Open("/?segmented=icons");

        if (picked != "Lista")
        {
            await Option(picked).ClickAsync();
            await Reported("board");
        }

        await Option(picked).FocusAsync();
        await Press(picked == "Lista" ? "ArrowRight" : "ArrowLeft");
        await Assertions.Expect(Option("Cronograma")).ToBeFocusedAsync();

        await Press(key);
        await Assertions.Expect(_page.GetByRole(AriaRole.Button, new() { Name = lands })).ToBeFocusedAsync();

        await Press(key == "Tab" ? "Shift+Tab" : "Tab");
        await Assertions.Expect(Option(picked)).ToBeFocusedAsync();
    }

    [Theory]
    [InlineData("icons", 800, true, "Lista,Cronograma,Tablero")]
    [InlineData("icons", 500, true, "")]
    [InlineData("mixed", 500, true, "Tablero")]
    [InlineData("icons", 800, false, "Lista,Cronograma,Tablero")]
    [InlineData("icons", 500, false, "Lista,Cronograma,Tablero")]
    public async Task TheWordsGo_OnlyUnderTheWidthNamed_AndEveryOptionKeepsItsName(string kind, int box, bool named, string words)
    {
        await Open($"/?segmented={kind}&box={box}&named={named}");

        var drawn = await _page.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('.ns-segment > .ns-button-label')].filter(l => l.getClientRects().length).map(l => l.textContent)");

        Assert.Equal(words, string.Join(",", drawn));

        foreach (var name in new[] { "Lista", "Cronograma", "Tablero" })
        {
            await Assertions.Expect(Option(name)).ToBeVisibleAsync();
        }
    }

    [Theory]
    [InlineData(800)]
    [InlineData(500)]
    public async Task NoOptionChangesItsWidth_WhenOneIsPicked(int box)
    {
        await Open($"/?segmented=mixed&named=true&box={box}");
        var before = (await Boxes()).Select(b => b.Width).ToArray();

        foreach (var (name, reports) in new[] { ("Cronograma", "timeline"), ("Tablero", "timeline,board") })
        {
            await Option(name).ClickAsync();
            await Reported(reports);
            await Assertions.Expect(Option(name)).ToBeCheckedAsync();

            Assert.Equal(before, (await Boxes()).Select(b => b.Width));
        }
    }

    [Fact]
    public async Task WordsWiderThanTheSurface_AreCutInsideIt()
    {
        await Open("/?segmented=long&box=320");

        var past = await _page.EvaluateAsync<double>("""
            () => {
                const group = document.querySelector('.ns-segmented');
                const right = Math.max(...[...group.children].map(s => s.getBoundingClientRect().right));
                return right - group.parentElement.getBoundingClientRect().right;
            }
            """);

        Assert.True(past <= 0, $"the options run {past}px past their surface");
    }

    [Theory]
    [InlineData("/?segmented=long&box=320", "Cronograma de todas las etapas del proyecto")]
    [InlineData("/?segmented=icons&box=500&named=true", "Cronograma")]
    public async Task AWordCutOrTakenAway_IsSaidByItsBubble(string address, string word)
    {
        await Open(address);
        await Option("Cronograma").HoverAsync();

        await Assertions.Expect(_page.Locator(".ns-whisper-open")).ToHaveTextAsync(word);
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task ThePickedOption_WearsTheSoftAccent_AndNeverTheMainActsFill(ColorScheme scheme)
    {
        await Open("/?segmented=icons");
        await _page.EmulateMediaAsync(new() { ColorScheme = scheme });

        // What each variable resolves to is read through a probe.
        const string Reading = """
            () => {
                const probe = document.createElement('i');
                document.querySelector('.ns-container').append(probe);
                const resolved = value => { probe.style.color = value; return getComputedStyle(probe).color; };
                const picked = getComputedStyle(document.querySelector('.ns-segment[aria-checked="true"]'));
                const other = getComputedStyle(document.querySelector('.ns-segment[aria-checked="false"]'));
                const main = getComputedStyle(document.querySelector('.mud-button-filled-primary'));
                const read = {
                    fill: picked.backgroundColor, soft: resolved('var(--ns-accent-soft)'), main: main.backgroundColor,
                    ink: picked.color, accentInk: resolved('var(--ns-accent-ink)'), otherFill: other.backgroundColor,
                    text: other.color, textInk: resolved('var(--mud-palette-text-primary)'),
                };
                probe.remove();
                return read;
            }
            """;

        var dark = scheme == ColorScheme.Dark;
        await _page.WaitForFunctionAsync("""
            dark => {
                const [r, g, b] = getComputedStyle(document.querySelector('.ns-segment[aria-checked="false"]')).color.match(/[\d.]+/g).map(Number);
                return (r + g + b > 382) === dark;
            }
            """, dark);

        var read = await _page.EvaluateAsync<Paint>(Reading);

        Assert.Equal(read.Soft, read.Fill);
        Assert.Equal(read.AccentInk, read.Ink);
        Assert.Equal(read.TextInk, read.Text);
        Assert.NotEqual(read.Main, read.Fill);
        Assert.NotEqual(read.OtherFill, read.Fill);
    }

    [Theory]
    [InlineData(ForcedColors.None)]
    [InlineData(ForcedColors.Active)]
    public async Task WithoutColour_ALineTellsThePickedOne(ForcedColors forced)
    {
        await Open("/?segmented=icons");
        await _page.EmulateMediaAsync(new() { ForcedColors = forced });

        var lines = await _page.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('.ns-segment')].map(s => {
                const mark = getComputedStyle(s, '::after');
                return mark.content === 'none' ? 'none' : `${mark.borderBottomStyle} ${mark.borderBottomWidth}`;
            })
            """);

        Assert.Equal(["solid 2px", "none", "none"], lines);
    }

    [Theory]
    [InlineData("/?segmented=icons")]
    [InlineData("/?segmented=icons&box=500&named=true")]
    [InlineData("/?segmented=mixed&box=500&named=true")]
    public async Task ItStandsLevelWithAButton_WithItsWordsAndWithout(string address)
    {
        await Open(address);

        var button = await _page.GetByRole(AriaRole.Button, new() { Name = "Nuevo" }).BoundingBoxAsync();

        Assert.All(await Boxes(), box => Assert.Equal(button!.Height, box.Height, 0.6));
    }

    public sealed record Paint
    {
        public string Fill { get; init; } = "";
        public string Soft { get; init; } = "";
        public string Main { get; init; } = "";
        public string Ink { get; init; } = "";
        public string AccentInk { get; init; } = "";
        public string OtherFill { get; init; } = "";
        public string Text { get; init; } = "";
        public string TextInk { get; init; } = "";
    }

    public sealed record Box
    {
        public double X { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
    }

    async Task Open(string address)
    {
        _page = await host.Open(address);
        await Assertions.Expect(_page.GetByRole(AriaRole.Radiogroup, new() { Name = "Vista" })).ToBeVisibleAsync();
        await _page.EvaluateAsync("() => document.fonts.ready");
    }

    ILocator Option(string name)
    {
        return _page.GetByRole(AriaRole.Radiogroup, new() { Name = "Vista" }).GetByRole(AriaRole.Radio, new() { Name = name });
    }

    Task Press(string key)
    {
        return _page.Keyboard.PressAsync(key);
    }

    Task Reported(string values)
    {
        return Assertions.Expect(_page.Locator("output")).ToHaveTextAsync(values);
    }

    Task<Box[]> Boxes()
    {
        return _page.EvaluateAsync<Box[]>("""
            () => [...document.querySelectorAll('.ns-segment')].map(s => s.getBoundingClientRect()).map(r => ({ x: r.x, width: r.width, height: r.height }))
            """);
    }
}
