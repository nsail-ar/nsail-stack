// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

public class StoryTestsTests
{
    [Fact]
    public void ALineNamesAProjectAndMayNameAClassOfIt()
    {
        var (tests, unread) = StoryTests.Read("test/Apps/Shop/Shop.E2E CounterSaleTests\r\n\n  test\\Kits\\Sales\\Sales.Tests/  \ntest/Apps/Shop/Shop.E2E CounterSaleTests\n");

        Assert.Equal([new StoryTest("test/Apps/Shop/Shop.E2E", "CounterSaleTests"), new StoryTest("test/Kits/Sales/Sales.Tests")], tests);
        Assert.Empty(unread);
    }

    [Theory]
    [InlineData("test/Apps/Shop/Shop.E2E CounterSaleTests extra")]
    [InlineData("../outside/Tests")]
    [InlineData("test/Apps/Shop/Shop.E2E Counter.SaleTests")]
    [InlineData("test/a|b")]
    [InlineData("test/Shop --> x")]
    public void ALineThatDoesNotReadIsSetAsideAndTheRestStand(string line)
    {
        var (tests, unread) = StoryTests.Read($"{line}\ntest/Kits/Sales/Sales.Tests");

        Assert.Equal([new StoryTest("test/Kits/Sales/Sales.Tests")], tests);
        Assert.Equal([line], unread);
    }

    [Fact]
    public void TheNewestCommentsListIsTheStorysAndAnEmptyOneStands()
    {
        var first = $"Refined.\n{StoryTests.Marker([new StoryTest("test/Apps/Shop/Shop.E2E", "CounterSaleTests"), new StoryTest("test/Kits/Sales/Sales.Tests")])}";

        Assert.Null(StoryTests.Of(["no list here"]));
        Assert.Equal([new StoryTest("test/Apps/Shop/Shop.E2E", "CounterSaleTests"), new StoryTest("test/Kits/Sales/Sales.Tests")], StoryTests.Of(["no list here", first]));
        Assert.Equal([new StoryTest("test/Kits/Stock/Stock.Tests")], StoryTests.Of([first, $"Again.\r\n{StoryTests.Marker([new StoryTest("test/Kits/Stock/Stock.Tests")])}\r\n"]));
        Assert.Empty(StoryTests.Of([first, StoryTests.Marker([])])!);
    }
}
