// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;

namespace NSail.BaseServices.WebApp.Tests;

public class HouseCultureTests
{
    [Fact]
    public void ANameIsBuiltOnceFrozenWithTheHousePatterns()
    {
        var first = HouseCulture.For(new CultureInfo("es"));
        var second = HouseCulture.For(new CultureInfo("es"));

        Assert.Same(first, second);
        Assert.True(first.IsReadOnly);
        Assert.Equal("dd/MM/yyyy", first.DateTimeFormat.ShortDatePattern);
        Assert.Equal("HH:mm", first.DateTimeFormat.ShortTimePattern);
        Assert.Equal("es", first.Name);
    }
}
