// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Playwright;
using NSail.Components.Browser.Tests.Fixtures;

namespace NSail.Components.Browser.Tests;

/// <summary>The Enter policy over a table, pressed with real keys: on one that declares nothing
/// the row is confirmed and the cursor goes down the column; on one whose written rows end at
/// their own confirm (<c>OnRowConfirmed</c>) the cursor is the screen's.</summary>
public sealed class NsTableEnterBrowserTests(BrowserHost host) : IClassFixture<BrowserHost>, IAsyncLifetime
{
    const int Quantity = 1;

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
    [InlineData(0, "A", "A2,B1")]
    [InlineData(1, "B", "A1,B2")]
    public async Task ARowThatEnds_IsConfirmed_AndTheNextKeysAreTheScreens(int row, string told, string values)
    {
        await Open("/?enter=cells&ends=true&places=true");

        await Edit(row);
        await Retype("2");
        await Press("Enter");

        await Told(told);
        await Assertions.Expect(Scan).ToBeFocusedAsync();
        await Type("779");
        await Settled();

        await Assertions.Expect(Scan).ToHaveValueAsync("779");
        await Values(values);
        await Open(0);
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
        await Told(told);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ARowThatEnds_WhereTheScreenPlacesNoCursor_KeepsItOnItsOwnPencil(int row)
    {
        await Open("/?enter=cells&ends=true");

        await Edit(row);
        await Press("Enter");

        await Assertions.Expect(Rows.Nth(row).Locator(".ns-row-edit")).ToBeFocusedAsync();
        await Settled();

        await Assertions.Expect(Rows.Nth(row).Locator(".ns-row-edit")).ToBeFocusedAsync();
        await Open(0);
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task ARowThatEnds_ConfirmedByItsTick_LeavesTheNextKeysToTheScreen()
    {
        await Open("/?enter=cells&ends=true&places=true");

        await Edit(0);
        await Retype("2");
        await _page.Locator(".ns-row-commit").ClickAsync();

        await Told("A");
        await Assertions.Expect(Scan).ToBeFocusedAsync();
        await Type("779");

        await Assertions.Expect(Scan).ToHaveValueAsync("779");
        await Values("A2,B1");
        await Open(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASearchingLookupsEnter_GetsTheSameAnswer(bool ends)
    {
        await Open($"/?enter=lookup&ends={ends}&places=true");

        await Edit(0);
        await Assertions.Expect(Box(0, 0)).ToHaveValueAsync("A");
        await Box(0, 0).FocusAsync();
        await Selected();
        await Type("Ban");
        await Press("Enter");

        if (ends)
        {
            await Told("Banana");
            await Settled();
            await Assertions.Expect(Scan).ToBeFocusedAsync();
            await Open(0);
        }
        else
        {
            await Assertions.Expect(Box(1, 0)).ToBeFocusedAsync();
            await Open(1);
        }

        await Values("Banana1,B1");
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public async Task ABoxDrawnWithoutOpeningTheRow_KeepsItsValue_AndOpensNothing(int row, bool places)
    {
        await Open($"/?enter=typed&ends=true&places={places}");

        await Box(row, Quantity).FocusAsync();
        await Retype("2");
        await Press("Enter");

        await Told(row == 0 ? "A" : "B");
        await Settled();

        await Assertions.Expect(places ? Scan : Box(row, Quantity)).ToBeFocusedAsync();
        await Values(row == 0 ? "A2,B1" : "A1,B2");
        await Open(0);
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task ARefusedRow_StaysOpenWithTheCursor_AndTheScreenIsNotTold()
    {
        await Open("/?enter=cells&ends=true&places=true&refuses=true");

        await Edit(0);
        await Press("Enter");

        await Assertions.Expect(_page.GetByText("No stock left.")).ToBeVisibleAsync();
        await Settled();

        await Assertions.Expect(Box(0, Quantity)).ToBeFocusedAsync();
        await Open(1);
        await Told("");
    }

    [Fact]
    public async Task ANewRow_WhereRowsEnd_AddsTheNextOne()
    {
        await Open("/?enter=cells&ends=true&places=true");

        await _page.Locator(".ns-cells-add").ClickAsync();
        await Assertions.Expect(Box(2, 0)).ToBeFocusedAsync();
        await Type("C");
        await Press("Enter");

        await Assertions.Expect(Rows).ToHaveCountAsync(4);
        await Assertions.Expect(Box(3, 0)).ToBeFocusedAsync();
        await Values("A1,B1,C0");
        await Open(1);
        await Told("");
    }

    [Theory]
    [InlineData("cells")]
    [InlineData("list")]
    public async Task WhereNothingIsDeclared_EnterGoesDownTheColumn_AndAddsAfterTheLast(string kind)
    {
        await Open($"/?enter={kind}");
        var column = kind == "list" ? 0 : Quantity;

        await Edit(0, column);
        await Retype("2");
        await Press("Enter");
        await Assertions.Expect(Box(1, column)).ToBeFocusedAsync();
        await Retype("3");
        await Press("Enter");

        await Assertions.Expect(Rows).ToHaveCountAsync(3);
        await Assertions.Expect(Box(2, 0)).ToBeFocusedAsync();
        await Values("A2,B3");
        await Open(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheArrows_MoveAtTheSameColumn_StopAtTheEnds_AndTellNobody(bool ends)
    {
        await Open($"/?enter=cells&ends={ends}&places=true");

        await Edit(0);
        await Retype("2");
        await Press("ArrowDown");
        await Assertions.Expect(Box(1, Quantity)).ToBeFocusedAsync();
        await Values("A2,B1");

        await Press("ArrowUp");
        await Assertions.Expect(Box(0, Quantity)).ToBeFocusedAsync();
        await Open(1);

        await Press("ArrowUp");
        await Assertions.Expect(Rows.Nth(0).Locator(".ns-row-edit")).ToBeFocusedAsync();
        await Open(0);

        await Edit(1);
        await Press("ArrowDown");
        await Assertions.Expect(Rows.Nth(1).Locator(".ns-row-edit")).ToBeFocusedAsync();
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
        await Told("");
    }

    ILocator Scan => _page.GetByLabel("Scan");

    ILocator Rows => _page.Locator(".ns-cells tbody > tr:not(.ns-table-problem), .ns-list-editor-item");

    // A list's row has no cells: its boxes are counted across the row.
    ILocator Box(int row, int column)
    {
        return Rows.Nth(row).Locator($"td:nth-child({column + 1}) input, .ns-list-editor-fields input").First;
    }

    async Task Open(string address)
    {
        _page = await host.Open(address);
        await Assertions.Expect(Rows).ToHaveCountAsync(2);
    }

    Task Open(int rows)
    {
        return Assertions.Expect(_page.Locator(".ns-row-commit")).ToHaveCountAsync(rows);
    }

    async Task Edit(int row, int column = Quantity)
    {
        await Rows.Nth(row).Locator(".ns-row-edit").ClickAsync();
        await Box(row, column).FocusAsync();
    }

    async Task Retype(string text)
    {
        await Press("Control+A");
        await Type(text);
    }

    Task Type(string text)
    {
        return _page.Keyboard.TypeAsync(text);
    }

    Task Press(string key)
    {
        return _page.Keyboard.PressAsync(key);
    }

    // The policy's own bound on a move (ns.js, until): past it a move not made is not coming.
    Task Settled()
    {
        return _page.EvaluateAsync("""
            async () => { for (let left = 40; left > 0; left--) await new Promise(requestAnimationFrame); }
            """);
    }

    // A focused lookup selects its text over the circuit: landing in the middle of a word, the next
    // letter would replace the ones before it.
    Task Selected()
    {
        return _page.WaitForFunctionAsync("""
            () => {
                const box = document.activeElement;
                return box.value.length > 0 && box.selectionStart === 0 && box.selectionEnd === box.value.length;
            }
            """);
    }

    Task Told(string rows)
    {
        return Assertions.Expect(_page.Locator("output")).ToHaveTextAsync(rows);
    }

    Task Values(string values)
    {
        return Assertions.Expect(_page.Locator("#values")).ToHaveTextAsync(values);
    }
}
