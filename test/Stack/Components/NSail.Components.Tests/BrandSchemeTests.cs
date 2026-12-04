// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Tones;

namespace NSail.Components.Tests;

/// <summary>The catalogue is the only way a brand is picked, so each row owes the floors a free
/// pick could not promise (ui/branding.md). The surface ladder is swept by
/// <c>BrandThemeContrastTests.Schemes</c>, which carries every row too.</summary>
public sealed class BrandSchemeTests
{
    const double BodyFloor = 4.5;
    const double MarkFloor = 3;

    public static TheoryData<string, string> Lit()
    {
        var data = new TheoryData<string, string>();

        foreach (var scheme in BrandSchemes.All)
        {
            data.Add(scheme.Key, "dark");
            data.Add(scheme.Key, "light");
        }

        return data;
    }

    static BrandTheme Worn(string key, string lit)
    {
        var scheme = BrandSchemes.Find(key)!;

        return scheme.Wear(lit == "dark" ? BrandTheme.DefaultDark() : BrandTheme.DefaultLight());
    }

    [Fact]
    public void TheCatalogueIsGenerousAndItsKeysAreUnique()
    {
        Assert.InRange(BrandSchemes.All.Count, 20, 40);
        Assert.Equal(BrandSchemes.All.Count, BrandSchemes.All.Select(s => s.Key).Distinct().Count());
        Assert.Equal(BrandTheme.DefaultDark().Chrome, BrandSchemes.Find(BrandSchemes.HouseKey)!.Chrome, ignoreCase: true);
        Assert.Equal(BrandTheme.DefaultDark().Accent, BrandSchemes.Find(BrandSchemes.HouseKey)!.Accent, ignoreCase: true);
    }

    [Theory]
    [MemberData(nameof(Lit))]
    public void TheBandAndItsMarksAreReadable(string key, string lit)
    {
        var theme = Worn(key, lit);
        var wash = BrandTone.Mix(theme.Chrome, theme.TextOnChrome, BrandTone.RailWeight);

        Assert.True(Ratio(theme.TextOnChrome, theme.Chrome) >= BodyFloor, $"{key} {lit}: band ink {Ratio(theme.TextOnChrome, theme.Chrome):0.00}");
        Assert.True(Ratio(theme.TextOnChromeSecondary, theme.Chrome) >= MarkFloor, $"{key} {lit}: quiet band ink {Ratio(theme.TextOnChromeSecondary, theme.Chrome):0.00}");
        Assert.True(Ratio(theme.AccentOnChrome, theme.Chrome) >= BodyFloor, $"{key} {lit}: selected entry on the band {Ratio(theme.AccentOnChrome, theme.Chrome):0.00}");
        Assert.True(Ratio(theme.AccentOnChrome, wash) >= BodyFloor, $"{key} {lit}: selected entry on its wash {Ratio(theme.AccentOnChrome, wash):0.00}");
    }

    [Theory]
    [MemberData(nameof(Lit))]
    public void TheButtonAndTheSelectedTabAreReadable(string key, string lit)
    {
        var theme = Worn(key, lit);

        Assert.True(Ratio(theme.TextOnAccent, theme.Accent) >= BodyFloor, $"{key} {lit}: button label {Ratio(theme.TextOnAccent, theme.Accent):0.00}");

        foreach (var rung in new[] { theme.Background, theme.Surface, theme.SurfaceRaised })
        {
            foreach (var ground in new[] { rung, BrandTone.Mix(rung, theme.Accent, 0.06), BrandTone.Mix(rung, theme.Accent, BrandTone.WashWeight) })
            {
                Assert.True(Ratio(theme.AccentInk, ground) >= BodyFloor, $"{key} {lit}: tab label on {ground} {Ratio(theme.AccentInk, ground):0.00}");
            }
        }
    }

    [Fact]
    public void OfFindsARowByValueAndNothingThatIsOnlyClose()
    {
        Assert.Equal(BrandSchemes.HouseKey, BrandSchemes.Of("#201F1B", "#f68e1e")!.Key);
        Assert.Equal("black", BrandSchemes.Of("#000", "#FFF")!.Key);
        Assert.Equal("azure", BrandSchemes.Of("#201f1b", "#00a5ff")!.Key);
        Assert.Equal("glacier", BrandSchemes.Of("#fcfbf9", "#00a5ff")!.Key);
        Assert.Equal("dawn", BrandSchemes.Of("#fcfbf9", "#F68E1E")!.Key);
        Assert.Null(BrandSchemes.Of("#0c1830", "#3aa0f0"));
        Assert.Null(BrandSchemes.Of("#201f1b", "rgb(1,2,3)"));
        Assert.Null(BrandSchemes.Of(null, null));
    }

    [Fact]
    public void ASchemeIsItsOwnNearest()
    {
        foreach (var scheme in BrandSchemes.All)
        {
            Assert.Equal(scheme.Key, BrandSchemes.Nearest(scheme.Chrome, scheme.Accent).Key);
        }
    }

    [Fact]
    public void AFreePickMapsToTheCloserScheme()
    {
        Assert.Equal("navy", BrandSchemes.Nearest("#0c1830", "#3aa0f0").Key);
        Assert.Equal(BrandSchemes.HouseKey, BrandSchemes.Nearest("nope", null).Key);
    }

    [Fact]
    public void AnUnreadableSlotDoesNotDiscardTheReadableOne()
    {
        Assert.Equal("steel", BrandSchemes.Nearest("#285a7a", "rgb(56,163,245)").Key);
    }

    static double Ratio(string first, string second)
    {
        var high = Math.Max(Relative(first), Relative(second));
        var low = Math.Min(Relative(first), Relative(second));

        return (high + 0.05) / (low + 0.05);
    }

    static double Relative(string color)
    {
        double Channel(int at)
        {
            var value = Convert.ToInt32(color.TrimStart('#')[at..(at + 2)], 16) / 255d;

            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
