// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Tones;

namespace NSail.Components;

/// <summary>One curated pair of <see cref="BrandTheme.Chrome"/> and <see cref="BrandTheme.Accent"/>,
/// the only way a tenant picks its brand's colours. A tenant stores the pair, never the key: the
/// editor marks the scheme <see cref="BrandSchemes.Of"/> finds for the stored one. <see cref="Key"/> names the row and
/// is what its display name is keyed from.</summary>
public sealed record BrandScheme(string Key, string Chrome, string Accent)
{
    /// <summary>Lays the pair on a theme with everything derived from it — the accent's states
    /// and its ink, the chrome's two inks — exactly as a save does.</summary>
    public BrandTheme Wear(BrandTheme theme)
    {
        var accents = BrandTone.Accents(Accent);
        var ink = BrandTone.Ink(Chrome);

        theme.Accent = Accent;
        theme.AccentHover = accents.Hover;
        theme.AccentPressed = accents.Pressed;
        theme.AccentFocus = accents.Focus;
        theme.TextOnAccent = accents.TextOn;
        theme.Chrome = Chrome;
        theme.TextOnChrome = ink.Primary;
        theme.TextOnChromeSecondary = ink.Secondary;

        return theme;
    }
}

/// <summary>The catalogue of colour schemes. Adding one is a row here and its display name:
/// <c>BrandSchemeTests</c> holds every row to the contrast floors in both lit schemes.</summary>
public static class BrandSchemes
{
    public const string HouseKey = "house";

    public static readonly IReadOnlyList<BrandScheme> All =
    [
        new(HouseKey, "#201f1b", "#F68E1E"),
        new("ember", "#2b1a14", "#ee8146"),
        new("terracotta", "#3a2a24", "#dc835a"),
        new("amber", "#2a2216", "#f2b01e"),
        new("sand", "#f3ece1", "#b45309"),
        new("rose", "#3a1f2b", "#ed7696"),
        new("crimson", "#2d1518", "#e47f82"),
        new("plum", "#2a1a35", "#b07ce8"),
        new("violet", "#231f3d", "#988bf3"),
        new("indigo", "#14213d", "#6a97f0"),
        new("navy", "#0b1626", "#38a3f5"),
        new("azure", "#201f1b", "#00a5ff"),
        new("ocean", "#0f2f3f", "#20b2c9"),
        new("steel", "#285a7a", "#f6b93b"),
        new("teal", "#0f2e2c", "#2dd4a7"),
        new("forest", "#14291c", "#5cc16f"),
        new("moss", "#2a2e1a", "#9bc53d"),
        new("slate", "#2b3340", "#7aa2d6"),
        new("graphite", "#242628", "#e0e0e0"),
        new("charcoal", "#111111", "#f6c90e"),
        new("black", "#000000", "#ffffff"),
        new("midnight", "#0a0a23", "#ff6fb4"),
        new("paper", "#fcfbf9", "#bf3f0c"),
        new("dawn", "#fcfbf9", "#F68E1E"),
        new("glacier", "#fcfbf9", "#00a5ff"),
        new("mist", "#eef2f6", "#1e6fd9"),
        new("mint", "#e8f3ee", "#177a54"),
        new("blush", "#f8ecee", "#c2255c"),
        new("lavender", "#efeaf7", "#6741d9"),
        new("sky", "#e6f1fb", "#0b7285"),
        new("stone", "#e7e5e4", "#c2410c"),
    ];

    public static BrandScheme? Find(string? key)
    {
        return key is null ? null : All.FirstOrDefault(s => s.Key == key);
    }

    /// <summary>The scheme whose pair is the stored one, or null when none is: hex compares by
    /// value, whatever its case or length (<c>#000</c> is <c>#000000</c>), so a pair the retired
    /// picker wrote in lower case still finds its row. Unlike <see cref="Nearest"/> it never
    /// answers a scheme that is only close.</summary>
    public static BrandScheme? Of(string? chrome, string? accent)
    {
        var pickedChrome = Rgb(chrome);
        var pickedAccent = Rgb(accent);

        if (pickedChrome is null || pickedAccent is null)
        {
            return null;
        }

        return All.FirstOrDefault(s => Rgb(s.Chrome) == pickedChrome && Rgb(s.Accent) == pickedAccent);
    }

    /// <summary>The scheme closest to a free pick, for a brand stored before the catalogue: the
    /// chrome weighs as much as the accent, distance in sRGB with the red-mean weighting. A slot that
    /// does not parse takes the house's, as <c>Brand.Checked</c> does, and the other slot decides.</summary>
    public static BrandScheme Nearest(string? chrome, string? accent)
    {
        var house = Find(HouseKey)!;
        var pickedChrome = Rgb(chrome) ?? Rgb(house.Chrome)!.Value;
        var pickedAccent = Rgb(accent) ?? Rgb(house.Accent)!.Value;

        return All.MinBy(s => Distance(pickedChrome, Rgb(s.Chrome)!.Value) + Distance(pickedAccent, Rgb(s.Accent)!.Value))!;
    }

    static double Distance((int R, int G, int B) first, (int R, int G, int B) second)
    {
        var mean = (first.R + second.R) / 2.0;
        var red = first.R - second.R;
        var green = first.G - second.G;
        var blue = first.B - second.B;

        return Math.Sqrt((2 + mean / 256) * red * red + 4 * green * green + (2 + (255 - mean) / 256) * blue * blue);
    }

    static (int R, int G, int B)? Rgb(string? color)
    {
        var hex = color?.TrimStart('#');

        if (hex is { Length: 3 or 4 })
        {
            hex = string.Concat(hex.Take(3).Select(c => $"{c}{c}"));
        }

        if (hex is not { Length: 6 or 8 } || !int.TryParse(hex[..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return (value >> 16 & 255, value >> 8 & 255, value & 255);
    }
}
