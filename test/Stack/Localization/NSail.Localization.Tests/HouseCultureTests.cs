// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;

namespace NSail.Localization.Tests;

public sealed class HouseCultureTests
{
    static readonly DateTime _moment = new(2027, 3, 5, 18, 30, 0);

    [Fact]
    public void A_name_is_built_once_and_frozen_whatever_its_case()
    {
        var first = HouseCulture.For("es");

        Assert.Same(first, HouseCulture.For("es"));
        Assert.Same(first, HouseCulture.For("ES"));
        Assert.True(first.IsReadOnly);
        Assert.Equal("es", first.Name);
    }

    [Theory]
    [InlineData("en", "03/05/2027", "03/05/2027 18:30")]
    [InlineData("es", "05/03/2027", "05/03/2027 18:30")]
    public void A_date_is_padded_in_the_languages_own_order_on_a_24_hour_clock(string name, string date, string general)
    {
        var culture = HouseCulture.For(name);

        Assert.Equal(date, _moment.ToString("d", culture));
        Assert.Equal(general, _moment.ToString("g", culture));
        Assert.Equal("18:30:00", _moment.ToString("T", culture));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void The_short_date_is_the_padded_pattern_of_the_stock_culture(string name)
    {
        var stock = new CultureInfo(name, useUserOverride: false);
        var culture = HouseCulture.For(name);

        Assert.Equal(DateFormatSegments.Pattern(stock), culture.DateTimeFormat.ShortDatePattern);
        Assert.Equal("HH:mm", culture.DateTimeFormat.ShortTimePattern);
        Assert.Equal("HH:mm:ss", culture.DateTimeFormat.LongTimePattern);
    }
}
