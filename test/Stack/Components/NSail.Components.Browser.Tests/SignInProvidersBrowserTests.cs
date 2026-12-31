// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>The sign-in providers' block laid out by a real browser: one button to a row, the
/// icons in one column and the names in another, whatever stands between them.</summary>
public sealed class SignInProvidersBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const string Four = "NSail,Google,Apple,Facebook";
    const string Refusal = "!This account could not sign in with the provider it was opened from";

    // A name's box is as wide as its column, so where a name ends is read off its text.
    const string Reading = """
        () => {
            const rect = e => e.getBoundingClientRect();
            const block = document.querySelector('.ns-sign-in-providers');
            const box = rect(block.parentElement);
            const inset = parseFloat(getComputedStyle(block.parentElement).paddingRight);
            const row = e => ({ left: rect(e).left, right: rect(e).right, top: rect(e).top, bottom: rect(e).bottom });
            return {
                left: rect(block).left,
                right: rect(block).right,
                roomLeft: box.left + inset,
                roomRight: box.right - inset,
                overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
                buttons: [...block.querySelectorAll('.mud-button-root')].map(e => {
                    const icon = rect(e.querySelector('.mud-button-icon-start svg'));
                    const label = e.querySelector('.ns-button-label');
                    const text = document.createRange();
                    text.selectNodeContents(label);
                    const style = getComputedStyle(e);
                    return {
                        ...row(e),
                        name: label.textContent.trim(),
                        iconLeft: icon.left,
                        iconRight: icon.right,
                        nameLeft: rect(label).left,
                        nameBoxRight: rect(label).right,
                        nameRight: text.getBoundingClientRect().right,
                        cut: label.scrollWidth > label.clientWidth && getComputedStyle(label).textOverflow === 'ellipsis',
                        outlined: style.backgroundColor === 'rgba(0, 0, 0, 0)' && style.borderTopWidth === '1px' && style.boxShadow === 'none'
                            && getComputedStyle(label).textTransform === 'none',
                    };
                }),
                texts: [...block.querySelectorAll(':scope > .ns-text-error')].map(row),
            };
        }
        """;

    IPage _page = null!;

    public record Row
    {
        public double Left { get; init; }
        public double Right { get; init; }
        public double Top { get; init; }
        public double Bottom { get; init; }
    }

    public sealed record Button : Row
    {
        public string Name { get; init; } = "";
        public double IconLeft { get; init; }
        public double IconRight { get; init; }
        public double NameLeft { get; init; }
        public double NameBoxRight { get; init; }
        public double NameRight { get; init; }
        public bool Cut { get; init; }
        public bool Outlined { get; init; }
    }

    public sealed record Read
    {
        public double Left { get; init; }
        public double Right { get; init; }

        /// <summary>The edges of the room the container leaves the block.</summary>
        public double RoomLeft { get; init; }

        public double RoomRight { get; init; }
        public double Overflow { get; init; }
        public Button[] Buttons { get; init; } = [];
        public Row[] Texts { get; init; } = [];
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
    [InlineData("NSail", 360)]
    [InlineData("NSail", 1280)]
    [InlineData("*Mail", 360)]
    [InlineData("*Mail", 1280)]
    [InlineData("*Mail,NSail", 360)]
    [InlineData("*Mail,NSail", 1280)]
    [InlineData("*Mail,NSail,Google", 360)]
    [InlineData("*Mail,NSail,Google", 1280)]
    [InlineData(Four, 360)]
    [InlineData(Four, 1280)]
    [InlineData("*Mail," + Four, 360)]
    [InlineData("*Mail," + Four, 1280)]
    public async Task EachButtonHasItsOwnRowAtTheBlocksWidth(string ways, int width)
    {
        var read = await Open(ways, width);

        Near(read.RoomLeft, read.Left);
        Near(read.RoomRight, read.Right);
        Assert.Equal(ways.Replace("*", "").Split(','), read.Buttons.Select(x => x.Name));
        StandsInRows(read, read.Buttons);
        Assert.All(read.Buttons, x => Near(read.Buttons[0].Bottom - read.Buttons[0].Top, x.Bottom - x.Top));
        Assert.All(read.Buttons, x => Assert.True(x.Outlined, x.ToString()));
    }

    [Theory]
    [InlineData(Four, 360)]
    [InlineData(Four, 1280)]
    [InlineData("*Mail," + Four, 360)]
    [InlineData("*Mail," + Four, 1280)]
    public async Task TheIconsAndTheNamesStandInTwoCentredColumns(string ways, int width)
    {
        var read = await Open(ways, width);

        SharesColumns(read);

        var longest = read.Buttons.MaxBy(x => x.NameRight)!;
        Assert.Equal("Facebook", longest.Name);
        Near(longest.IconLeft - longest.Left, longest.Right - longest.NameRight);
        Assert.All(read.Buttons, x => Assert.False(x.Cut, x.ToString()));
    }

    [Theory]
    [InlineData(360)]
    [InlineData(1280)]
    public async Task ARefusalTakesItsOwnRowAndMovesNeitherColumn(int width)
    {
        var plain = await Open(Four, width);
        await _page.Context.DisposeAsync();
        var refused = await Open($"NSail,{Refusal},Google,Apple,Facebook", width);

        SharesColumns(plain);
        SharesColumns(refused);
        Near(plain.Buttons[0].IconLeft, refused.Buttons[0].IconLeft);
        Near(plain.Buttons[0].NameLeft, refused.Buttons[0].NameLeft);
        Assert.Single(refused.Texts);
        StandsInRows(refused, [refused.Buttons[0], refused.Texts[0], .. refused.Buttons[1..]]);
    }

    [Fact]
    public async Task ANameTooLongForItsButtonIsCutInsideIt()
    {
        var read = await Open("NSail,Google,The regional federation of independent opticians,Facebook", 360);

        SharesColumns(read);
        StandsInRows(read, read.Buttons);
        Assert.Equal([false, false, true, false], read.Buttons.Select(x => x.Cut));
        Assert.All(read.Buttons, x => Assert.True(x.IconLeft > x.Left && x.NameBoxRight < x.Right, x.ToString()));
        Assert.True(read.Right <= read.RoomRight + 0.5, read.ToString());
        Near(0, read.Overflow);
    }

    static void StandsInRows(Read read, IReadOnlyList<Row> rows)
    {
        Assert.All(rows, x =>
        {
            Near(read.Left, x.Left);
            Near(read.Right, x.Right);
        });
        Assert.All(rows.Zip(rows.Skip(1)), x => Assert.True(x.Second.Top >= x.First.Bottom, $"{x.Second} is not under {x.First}"));
    }

    static void SharesColumns(Read read)
    {
        Assert.All(read.Buttons, x =>
        {
            Near(read.Buttons[0].IconLeft, x.IconLeft);
            Near(read.Buttons[0].NameLeft, x.NameLeft);
            Assert.True(x.NameLeft > x.IconRight, x.ToString());
        });
    }

    static void Near(double expected, double actual)
    {
        Assert.True(Math.Abs(expected - actual) <= 0.5, $"{expected} is {actual}");
    }

    async Task<Read> Open(string ways, int width)
    {
        _page = await host.Open($"/?providers={Uri.EscapeDataString(ways)}", width);
        await _page.Locator(".ns-sign-in-providers .mud-button-root").First.WaitForAsync();
        await _page.EvaluateAsync("() => document.fonts.ready");

        return await _page.EvaluateAsync<Read>(Reading);
    }
}
