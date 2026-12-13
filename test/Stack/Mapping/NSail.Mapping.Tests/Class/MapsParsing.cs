// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Problems;

namespace NSail.Mapping.Tests.Class;

public sealed class MapsParsing
{
    [Theory]
    [InlineData("42")]
    [InlineData("A,B")]
    [InlineData("-1")]
    public void An_enum_text_naming_no_member_is_an_invalid_format(string text)
    {
        var exception = Assert.Throws<BusinessException>(() => Maps.ParseEnum<Plain>(text, "Kind"));

        Assert.Equal("InvalidFormat", Assert.Single(exception.Issues).Code);
    }

    [Theory]
    [InlineData("A", Plain.A)]
    [InlineData("b", Plain.B)]
    [InlineData("1", Plain.B)]
    public void An_enum_text_naming_a_member_is_read(string text, Plain expected)
    {
        Assert.Equal(expected, Maps.ParseEnum<Plain>(text, "Kind"));
    }

    [Fact]
    public void A_flags_enum_takes_a_combination()
    {
        Assert.Equal(Bits.X | Bits.Y, Maps.ParseEnum<Bits>("X,Y", "Kind"));
        Assert.Equal((Bits)3, Maps.ParseEnum<Bits>("3", "Kind"));
    }

    [Fact]
    public void A_date_time_with_no_zone_is_read_as_utc()
    {
        var moment = Maps.ParseValue<DateTime>("2026-03-01T10:00:00", "At");

        Assert.Equal(DateTimeKind.Utc, moment.Kind);
        Assert.Equal(new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc), moment);
    }

    [Fact]
    public void A_date_time_with_an_offset_is_converted_to_utc()
    {
        var moment = Maps.ParseValue<DateTime>("2026-03-01T10:00:00-03:00", "At");

        Assert.Equal(DateTimeKind.Utc, moment.Kind);
        Assert.Equal(new DateTime(2026, 3, 1, 13, 0, 0, DateTimeKind.Utc), moment);
    }

    [Fact]
    public void A_date_time_offset_with_no_zone_is_read_as_utc()
    {
        Assert.Equal(TimeSpan.Zero, Maps.ParseValue<DateTimeOffset>("2026-03-01T10:00:00", "At").Offset);
    }

    [Fact]
    public void A_date_time_offset_with_an_offset_is_converted_to_utc()
    {
        Assert.Equal(TimeSpan.Zero, Maps.ParseValue<DateTimeOffset>("2026-03-01T10:00:00-03:00", "At").Offset);
    }

    [Fact]
    public void A_date_time_that_is_none_is_an_invalid_format()
    {
        Assert.Throws<BusinessException>(() => Maps.ParseValue<DateTime>("not a date", "At"));
    }

    public enum Plain
    {
        A,
        B
    }

    [Flags]
    public enum Bits
    {
        X = 1,
        Y = 2
    }
}
