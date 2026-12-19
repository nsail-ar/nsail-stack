// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Dates;


namespace NSail.Types.Tests;

public sealed class FactWhenAttribute : FactAttribute
{
    public FactWhenAttribute(string probe, string reason)
    {
        var present = typeof(ZonesTests).GetProperty(probe)!.GetValue(null) is true;
        Skip = present ? null : reason;
    }
}

public class ZonesTests
{
    const string Zoneinfo = "/usr/share/zoneinfo";

    public static bool HasWindowsIds => TimeZoneInfo.TryConvertWindowsIdToIanaId("Argentina Standard Time", out _);

    public static bool HasZoneinfo => OperatingSystem.IsLinux()
        && File.Exists(Zoneinfo + "/tzdata.zi")
        && File.Exists(Zoneinfo + "/America/Argentina/Buenos_Aires");

    [Fact]
    public void Resolves_the_canonical_id()
    {
        Assert.True(Zones.TryFind("America/Argentina/Buenos_Aires", out var zone));
        Assert.Equal(TimeSpan.FromHours(-3), zone.BaseUtcOffset);
    }

    [FactWhen(nameof(HasWindowsIds), "the runtime has no Windows to IANA conversion")]
    public void Resolves_a_windows_id()
    {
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

    [FactWhen(nameof(HasWindowsIds), "the runtime has no Windows to IANA conversion")]
    public void Canonical_converts_a_windows_id()
    {
        Assert.Equal("America/Buenos_Aires", Zones.Canonical("Argentina Standard Time"));
    }

    [Fact]
    public void Canonical_keeps_an_iana_id()
    {
        Assert.Equal("America/Argentina/Buenos_Aires", Zones.Canonical("America/Argentina/Buenos_Aires"));
    }

    [Theory]
    [InlineData("Mid-Atlantic Standard Time")]
    [InlineData("Nowhere Standard Time")]
    public void Canonical_keeps_a_windows_id_with_no_iana_equivalent(string id)
    {
        Assert.Equal(id, Zones.Canonical(id));
    }

    [Fact]
    public void LocalId_is_the_host_zone_canonicalized()
    {
        Assert.Equal(Zones.Canonical(TimeZoneInfo.Local.Id), Zones.LocalId);
        Assert.True(Zones.Exists(Zones.LocalId));
    }

    [FactWhen(nameof(HasZoneinfo), "the host has no /usr/share/zoneinfo with tzdata.zi")]
    public void Resolves_an_alias_on_a_host_without_the_alias_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "America", "Argentina"));
        File.Copy(Zoneinfo + "/America/Argentina/Buenos_Aires", Path.Combine(dir, "America", "Argentina", "Buenos_Aires"));
        File.Copy(Zoneinfo + "/tzdata.zi", Path.Combine(dir, "tzdata.zi"));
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
