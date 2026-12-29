// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>How the words of a table's cells break, laid out by a real browser: a word is split
/// when its own characters stand on two lines, which neither the markup nor the stylesheet
/// says.</summary>
public sealed class NsTableWordsBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    // Split: the words of the drawn body cells that stand on more than one line, each cut to its
    // start.
    const string Reading = """
        () => {
            const scroller = document.querySelector('.ns-table .mud-table-container');
            const split = [];
            const lines = [];
            for (const cell of scroller.querySelectorAll('tbody td')) {
                if (!cell.getClientRects().length)
                    continue;
                const walker = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
                const tops = new Set();
                while (walker.nextNode()) {
                    for (const match of walker.currentNode.data.matchAll(/\S+/g)) {
                        const range = document.createRange();
                        range.setStart(walker.currentNode, match.index);
                        range.setEnd(walker.currentNode, match.index + match[0].length);
                        const stands = new Set([...range.getClientRects()].map(r => Math.round(r.top)));
                        if (stands.size > 1)
                            split.push(match[0].slice(0, 16));
                        stands.forEach(top => tops.add(top));
                    }
                }
                if (cell.matches('.ns-col-money, .ns-col-whole'))
                    lines.push(tops.size);
            }
            return {
                split,
                oneLine: lines.every(count => count === 1),
                rows: scroller.querySelectorAll('tbody tr').length,
                stacked: !scroller.querySelector('thead tr').getClientRects().length,
                headers: [...scroller.querySelectorAll('th')].filter(h => h.getClientRects().length).map(h => h.textContent.trim()),
                overflow: scroller.scrollWidth - scroller.clientWidth,
                page: document.documentElement.scrollWidth - document.documentElement.clientWidth,
                room: scroller.clientWidth,
            };
        }
        """;

    static readonly string Broken = TableScreen.Url[..16];

    IPage _page = null!;

    public sealed record Read
    {
        public string[] Split { get; init; } = [];
        public bool OneLine { get; init; }
        public int Rows { get; init; }
        public bool Stacked { get; init; }
        public string[] Headers { get; init; } = [];
        public double Overflow { get; init; }
        public double Page { get; init; }
        public double Room { get; init; }

        public override string ToString()
        {
            return $"split [{string.Join(", ", Split)}], headers [{string.Join(", ", Headers)}], "
                + $"overflow {Overflow}, page {Page}, room {Room}, stacked {Stacked}, one line {OneLine}";
        }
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

        await Settled();
        var errors = await _page.EvaluateAsync<string[]>("() => window.nsErrors");
        await _page.Context.DisposeAsync();

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("plain", false, 1280)]
    [InlineData("text", false, 1280)]
    [InlineData("status", false, 1280)]
    [InlineData("plain", true, 1440)]
    [InlineData("text", true, 1440)]
    [InlineData("status", true, 1440)]
    [InlineData("text", false, 1920)]
    public async Task WithRoomForEveryWord_NoneIsSplit(string cell, bool whole, int width)
    {
        await Open($"/?table={cell}&whole={whole}", width);

        var read = await Now();

        Assert.False(read.Stacked, read.ToString());
        Assert.True(read.Split.Length == 0, read.ToString());
        AssertHolds(read);
    }

    [Theory]
    [InlineData("plain", false, 1280)]
    [InlineData("text", false, 1280)]
    [InlineData("status", false, 1280)]
    [InlineData("plain", true, 1440)]
    [InlineData("text", true, 1440)]
    [InlineData("text", false, 1024)]
    public async Task ALinkTooWideForTheRow_BreaksAlone(string cell, bool whole, int width)
    {
        await Open($"/?table={cell}&whole={whole}&link=true", width);

        AssertOnlyTheLinkBreaks(await Now());
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("text")]
    public async Task TheWordsHold_WhileTheWindowNarrowsAndWidens(string cell)
    {
        await Open($"/?table={cell}&link=true", 1920);

        foreach (var width in new[] { 1920, 1440, 1366, 1280, 1152, 1052, 1024, 1280, 1920 })
        {
            await _page.SetViewportSizeAsync(width, 720);
            await Settled();

            AssertOnlyTheLinkBreaks(await Now());
        }
    }

    // The window never moves: only the table's own container does.
    [Fact]
    public async Task TheWordsHold_WhileTheContainerNarrowsAndWidens()
    {
        await Open("/?table=plain&link=true", 1440);
        var wide = await Now();

        await Press("Aside");
        var narrow = await Now();
        Assert.True(narrow.Room < wide.Room - 200, narrow.ToString());
        AssertOnlyTheLinkBreaks(narrow);

        await Press("Aside");
        var again = await Now();
        Assert.Equal(wide.Room, again.Room);
        AssertOnlyTheLinkBreaks(again);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("text")]
    public async Task TheWordsHold_WhenACellsTextChanges(string cell)
    {
        await Open($"/?table={cell}");
        Assert.Empty((await Now()).Split);

        await Press("Text");
        await Assertions.Expect(_page.GetByText("Desaprobado")).ToBeVisibleAsync();
        await Settled();

        AssertOnlyTheLinkBreaks(await Now());
    }

    [Fact]
    public async Task TheWordsHold_WhenRowsArrive()
    {
        await Open("/?table=text");

        await Press("Row");
        await Assertions.Expect(_page.GetByText("Reprogramado")).ToBeVisibleAsync();
        await Settled();

        var read = await Now();
        Assert.Equal(3, read.Rows);
        AssertOnlyTheLinkBreaks(read);
    }

    // The words fit as they were first drawn and not in the wider letters, which move no row, cell
    // or container: the browser's word that a typeface loaded is all that says so.
    [Fact]
    public async Task TheTableHolds_WhenAWiderTypefaceArrives()
    {
        await Open("/?table=plain", 1280);
        Assert.Empty((await Now()).Split);

        await _page.EvaluateAsync("""
            () => {
                const wider = document.createElement('style');
                wider.textContent = '.ns-table td { letter-spacing: 8px !important }';
                document.head.append(wider);
                document.fonts.dispatchEvent(new Event('loadingdone'));
            }
            """);
        await Settled();

        var read = await Now();
        Assert.NotEmpty(read.Split);
        AssertHolds(read);
    }

    // The columns are those the table draws when a cell's word weighs nothing in what it sheds.
    [Theory]
    [InlineData(965, "Nombre,Estado,Lugar,Código,Cliente,Notas,Total,")]
    [InlineData(1000, "Nombre,Estado,Lugar,Código,Cliente,Responsable,Notas,Total,")]
    [InlineData(1280, "Nombre,Estado,Lugar,Código,Cliente,Responsable,Tipo,Notas,Total,")]
    public async Task NoColumnHides_ToKeepAWordWhole(int width, string headers)
    {
        await Open("/?table=plain&whole=true&link=true", width);

        var read = await Now();

        Assert.True(headers == string.Join(',', read.Headers), read.ToString());
        AssertHolds(read);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("text")]
    public async Task ACardWrapsTheLink_AndWidensNothing(string cell)
    {
        await Open($"/?table={cell}&link=true&whole=true", 390);

        var read = await Now();

        Assert.True(read.Stacked, read.ToString());
        Assert.Contains(Broken, read.Split);
        AssertHolds(read, column: false);
    }

    static void AssertOnlyTheLinkBreaks(Read read)
    {
        Assert.False(read.Stacked, read.ToString());
        Assert.True(read.Split.Length > 0 && read.Split.All(word => word == Broken), read.ToString());
        AssertHolds(read);
    }

    static void AssertHolds(Read read, bool column = true)
    {
        Assert.True(read.Overflow <= 0 && read.Page <= 0, read.ToString());
        Assert.True(!column || read.OneLine, read.ToString());
    }

    async Task Open(string address, int width = 1280)
    {
        _page = await host.Open(address, width);
        await _page.Locator(".ns-table tbody td").First.WaitForAsync();
        await _page.EvaluateAsync("() => document.fonts.ready.then(() => true)");
        await Settled();
    }

    async Task Press(string name)
    {
        await _page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
        await Settled();
    }

    // Four frames: a circuit's answer, the fit it asks for and the one that lets go of it.
    Task Settled()
    {
        return _page.EvaluateAsync("""
            async () => {
                await new Promise(done => setTimeout(done, 150));
                for (let i = 0; i < 4; i++)
                    await new Promise(done => requestAnimationFrame(done));
            }
            """);
    }

    Task<Read> Now()
    {
        return _page.EvaluateAsync<Read>(Reading);
    }
}
