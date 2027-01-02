// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>A searching lookup under a reader's real keys: a code nothing answered is replaced by
/// the next scan, and edited by whoever moves in it. Only a browser has the caret that tells the
/// two apart.</summary>
public sealed class NsAutocompleteScanBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const string Unknown = "2990000501011";
    const string Known = "7622201761288";

    IPage _page = null!;

    ILocator Box => _page.GetByRole(AriaRole.Combobox);

    ILocator Asked => _page.Locator("#asked");

    ILocator Picked => _page.Locator("#picked");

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
    [InlineData("scan", 0)]
    [InlineData("scan", 400)]
    [InlineData("held", 0)]
    [InlineData("held", 400)]
    public async Task TheNextScanReplacesACodeNothingAnswered(string kind, int wait)
    {
        await Open(kind, wait);

        await Scan(Unknown);
        await Missed(Unknown);
        await Scan(Unknown);
        await Missed(Unknown);
        await Scan(Known);

        await Assertions.Expect(Picked).ToHaveTextAsync(Known);
        await Assertions.Expect(Box).ToHaveValueAsync(kind == "scan" ? "" : Known);
        await AskedWhole();
    }

    // The answer is on screen before the Enter.
    [Theory]
    [InlineData("scan")]
    [InlineData("held")]
    public async Task ASlowReadersCodeIsReplacedToo(string kind)
    {
        await Open(kind);

        await _page.Keyboard.TypeAsync(Unknown);
        await Assertions.Expect(_page.Locator(".ns-lookup-none")).ToBeVisibleAsync();
        await _page.Keyboard.PressAsync("Enter");
        await Missed(Unknown);
        await Scan(Known);

        await Assertions.Expect(Picked).ToHaveTextAsync(Known);
        await AskedWhole();
    }

    // The Escape that closes the list gives the box back, empty or reading the value it holds.
    [Theory]
    [InlineData("scan", "")]
    [InlineData("held", "Banana")]
    public async Task AScanAfterAnEscapeIsAskedAlone(string kind, string reads)
    {
        await Open(kind);

        await Scan(Unknown);
        await Missed(Unknown);
        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Box).ToHaveValueAsync(reads);
        await Scan(Known);

        await Assertions.Expect(Picked).ToHaveTextAsync(Known);
        await AskedWhole();
    }

    [Fact]
    public async Task AnInsertedScanReplacesACodeNothingAnswered()
    {
        await Open("scan");

        await Scan(Unknown);
        await Missed(Unknown);
        await _page.Keyboard.InsertTextAsync($"{Known}\n");

        await Assertions.Expect(Picked).ToHaveTextAsync(Known);
        await Assertions.Expect(Box).ToHaveValueAsync("");
        await AskedWhole();
    }

    // No key goes down for an inserted text, so the page empties nothing and the field's cut alone
    // writes the box: the same code again included, which is no change to the vendor.
    [Theory]
    [InlineData("scan", Unknown)]
    [InlineData("scan", "7622209999999")]
    [InlineData("held", Unknown)]
    [InlineData("held", "7622209999999")]
    public async Task ATextInsertedAtTheEndReadsAloneInTheBox(string kind, string next)
    {
        await Open(kind);

        await Scan(Unknown);
        await Missed(Unknown);
        await _page.Keyboard.InsertTextAsync(next);

        await Assertions.Expect(Box).ToHaveValueAsync(next);
    }

    // The inserted code opens with the one nothing answered, so once the box is written with it, what
    // is typed after it looks like that one's own continuation.
    [Theory]
    [InlineData("scan", "777771", "", "7777712")]
    [InlineData("scan", "77777", "", "777772")]
    [InlineData("scan", "777771", "Backspace", "777772")]
    [InlineData("held", "777771", "", "7777712")]
    [InlineData("held", "77777", "", "777772")]
    [InlineData("held", "777771", "Backspace", "777772")]
    public async Task ATextInsertedOverTheUnansweredOneIsContinued(string kind, string next, string gesture, string reads)
    {
        await Open(kind);

        await Scan("77777");
        await Missed("77777");
        await _page.Keyboard.InsertTextAsync(next);
        await Missed(next);

        if (gesture.Length > 0)
        {
            await _page.Keyboard.PressAsync(gesture);
        }

        await _page.Keyboard.TypeAsync("2");

        await Assertions.Expect(Asked).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($",{reads}$"));
        await Assertions.Expect(Box).ToHaveValueAsync(reads);
    }

    [Fact]
    public async Task TheNextScanReplacesATermWithSeveralAnswers()
    {
        await Open("scan", 400);

        await Scan("Apple");
        await Assertions.Expect(_page.Locator(".mud-list-item")).ToHaveCountAsync(2);
        await Missed("Apple");
        await Scan(Known);

        await Assertions.Expect(Picked).ToHaveTextAsync(Known);
        await Assertions.Expect(Asked).Not.ToContainTextAsync($"Apple{Known[0]}");
    }

    // A code of one character typed again leaves the box reading what it read, and the next
    // character still continues it.
    [Fact]
    public async Task ACodeThatOpensWithTheUnansweredOneIsTypedWhole()
    {
        await Open("scan");

        await Scan("5");
        await Missed("5");
        await _page.Keyboard.TypeAsync("57");

        await Assertions.Expect(Box).ToHaveValueAsync("57");
        await Assertions.Expect(Asked).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(",57$"));
    }

    [Theory]
    [InlineData("scan", "Backspace", "8", "7622201761288")]
    [InlineData("scan", "End", "8", "76222017612898")]
    [InlineData("scan", "ArrowLeft", "8", "76222017612889")]
    [InlineData("scan", "Home", "8", "87622201761289")]
    [InlineData("scan", "click", "8", "76222017612898")]
    [InlineData("held", "Backspace", "8", "7622201761288")]
    [InlineData("held", "End", "8", "76222017612898")]
    [InlineData("held", "ArrowLeft", "8", "76222017612889")]
    [InlineData("held", "Home", "8", "87622201761289")]
    [InlineData("held", "click", "8", "76222017612898")]
    public async Task AGestureInTheTextEditsIt(string kind, string gesture, string typed, string reads)
    {
        await Open(kind);

        await Scan("7622201761289");
        await Missed("7622201761289");

        if (gesture == "click")
        {
            var box = (await Box.BoundingBoxAsync())!;

            // Past the end of the text, where a click puts the caret at its end.
            await _page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        }
        else
        {
            await _page.Keyboard.PressAsync(gesture);
        }

        await _page.Keyboard.TypeAsync(typed);

        await Assertions.Expect(Box).ToHaveValueAsync(reads);
        await Assertions.Expect(Asked).ToContainTextAsync(reads);
        await Assertions.Expect(Box).ToHaveValueAsync(reads);
    }

    [Theory]
    [InlineData("scan")]
    [InlineData("held")]
    public async Task ATermWithNoEnterIsContinued(string kind)
    {
        await Open(kind);

        await _page.Keyboard.TypeAsync("Vulc");
        await Assertions.Expect(_page.Locator(".ns-lookup-none")).ToBeVisibleAsync();
        await _page.Keyboard.TypeAsync("ano");

        await Assertions.Expect(Box).ToHaveValueAsync("Vulcano");
        await Assertions.Expect(Asked).ToContainTextAsync("Vulcano");
    }

    async Task Open(string kind, int wait = 0)
    {
        _page = await host.Open($"/?lookup={kind}&wait={wait}");

        await Assertions.Expect(Box).ToHaveValueAsync(kind == "held" ? "Banana" : "");

        // The vendor selects the box's text a round trip after the focus: a key pressed before that
        // lands would be selected, and replaced by the one after it.
        await _page.EvaluateAsync("""
            () => {
                const select = HTMLInputElement.prototype.select;
                HTMLInputElement.prototype.select = function () { select.call(this); window.nsSelected = true; };
            }
            """);
        await Box.ClickAsync();
        await _page.WaitForFunctionAsync("() => window.nsSelected === true");
    }

    // A reader's burst: no pause between its keys, and its Enter at the end.
    async Task Scan(string code)
    {
        await _page.Keyboard.TypeAsync(code);
        await _page.Keyboard.PressAsync("Enter");
    }

    // The box still shows the text and the list says nothing matched it, or draws its rows. Then the
    // pause before the next gesture, which no reader and no hand goes under.
    async Task Missed(string code)
    {
        await Assertions.Expect(_page.Locator(".ns-lookup-none, .mud-list-item").First).ToBeVisibleAsync();
        await Assertions.Expect(Box).ToHaveValueAsync(code);
        await _page.EvaluateAsync("async () => { for (let left = 20; left > 0; left--) await new Promise(requestAnimationFrame); }");
        await Assertions.Expect(Box).ToHaveValueAsync(code);
    }

    async Task AskedWhole()
    {
        var asked = (await Asked.TextContentAsync())!.Split(',');

        Assert.Contains(Known, asked);
        Assert.DoesNotContain(asked, term => term.Length > Known.Length);
    }
}
