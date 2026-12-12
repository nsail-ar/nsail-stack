// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Dates;

namespace NSail.Types.Tests;

[Collection("TZDIR")]
public class ZonesTests
{
    [Fact]
    public void Resolves_the_canonical_id()
    {
        Assert.True(Zones.TryFind("America/Argentina/Buenos_Aires", out var zone));
        Assert.Equal(TimeSpan.FromHours(-3), zone.BaseUtcOffset);
    }

    [Fact]
    public void Resolves_a_windows_id()
    {
        if (!TimeZoneInfo.TryConvertWindowsIdToIanaId("Argentina Standard Time", out _))
        {
            return;
        }
        Assert.True(Zones.TryFind("Argentina Standard Time", out var zone));
        Assert.Equal(TimeSpan.FromHours(-3), zone.BaseUtcOffset);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Not/AZone")]
    public void Refuses_an_id_that_resolves_nowhere(string? id)
    {
        Assert.False(Zones.TryFind(id, out _));
        Assert.False(Zones.Exists(id));
    }

    [Fact]
    public void Find_throws_for_an_unknown_id()
    {
        Assert.Throws<TimeZoneNotFoundException>(() => Zones.Find("Not/AZone"));
    }

    [Fact]
    public void Resolves_an_alias_on_a_host_without_the_alias_files()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/share/zoneinfo/tzdata.zi")
            || !File.Exists("/usr/share/zoneinfo/America/Argentina/Buenos_Aires"))
        {
            return;
        }
        var dir = Path.Combine(Path.GetTempPath(), "tz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "America", "Argentina"));
        File.Copy("/usr/share/zoneinfo/America/Argentina/Buenos_Aires", Path.Combine(dir, "America", "Argentina", "Buenos_Aires"));
        File.Copy("/usr/share/zoneinfo/tzdata.zi", Path.Combine(dir, "tzdata.zi"));
        var before = Environment.GetEnvironmentVariable("TZDIR");
        try
        {
            Environment.SetEnvironmentVariable("TZDIR", dir);
            Assert.True(Zones.TryFind("America/Buenos_Aires", out var zone));
            Assert.Equal(TimeSpan.FromHours(-3), zone.BaseUtcOffset);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZDIR", before);
            Directory.Delete(dir, true);
        }
    }
}
