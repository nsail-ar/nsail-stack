// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Tones;

namespace NSail.Components.Tests;

/// <summary>nsail#2744: the elevation ring and the filled info alert both answer to which SCHEME
/// is lit rather than to a free pick's luminance, so unlike --ns-accent-ink they are not swept
/// across the accent cube — the house's own two schemes are the whole domain. This pins what
/// <see cref="NsTheme"/> emits for each; the stylesheet actually reading it is <see
/// cref="LightPaletteFollowupTests"/>.</summary>
public sealed class NsThemeSchemeVariablesTests : BunitContext
{
    static readonly Brand TwoSchemeBrand = new();

    public NsThemeSchemeVariablesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
    }

    [Fact]
    public void DarkPaintsTheWhiteRingAndRestatesTheVendorsFlatInfoFill()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(false);

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, true));

        var dark = BrandTheme.DefaultDark();

        Assert.Contains("--ns-elevation-ring:rgba(255,255,255,.06);", cut.Markup);
        Assert.Contains($"--ns-alert-info-bg:{dark.Info};", cut.Markup);
        Assert.Contains("--ns-alert-info-border:transparent;", cut.Markup);
        Assert.Contains($"--ns-alert-info-ink:{dark.TextOnInfo};", cut.Markup);
    }

    [Fact]
    public void LightPaintsTheBlackRingAndATintedInfoFace()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(true);

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, false));

        var light = BrandTheme.DefaultLight();
        var expectedBg = BrandTone.Mix(light.Surface, light.Info, NsTheme.AlertInfoTintWeight);

        Assert.Contains("--ns-elevation-ring:rgba(0,0,0,.08);", cut.Markup);
        Assert.Contains($"--ns-alert-info-bg:{expectedBg};", cut.Markup);
        Assert.Contains($"--ns-alert-info-border:{light.Info};", cut.Markup);
        Assert.Contains($"--ns-alert-info-ink:{light.TextPrimary};", cut.Markup);

        // Never the raw fill nor the vendor's own ink: a theme that painted the dark pair in
        // light would be invisible on the canvas rather than merely loud.
        Assert.DoesNotContain($"--ns-alert-info-bg:{light.Info};", cut.Markup);
    }

    /// <summary>nsail#5782 AC4, K3: the scroll edge is black in both schemes, light's fainter
    /// than dark's, and never an ink off the scheme's text.</summary>
    [Theory]
    [InlineData(true, "rgba(0,0,0,.21)")]
    [InlineData(false, "rgba(0,0,0,.042)")]
    public void TheScrollShadowIsBlackAtTheLitSchemesAlpha(bool dark, string expected)
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(!dark);

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, dark));

        Assert.Contains($"--ns-scroll-shadow:{expected};", cut.Markup);
    }

    /// <summary>nsail#7018 AC2: on each scheme's default drawer the scrolled edge lands a few levels
    /// under the ground on every channel — enough to read, never a line. Measured from the token
    /// the rail reads, over the chrome the rail paints.</summary>
    [Theory]
    [InlineData(true, "#201f1b", 5, 8)]
    [InlineData(false, "#fcfbf9", 8, 14)]
    public void TheScrollEdgeReadsOnTheDefaultDrawer(bool dark, string expected, int least, int most)
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(!dark);

        var brand = new Brand();

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, brand)
            .Add(x => x.Dark, dark));

        var alpha = double.Parse(
            Regex.Match(cut.Markup, @"--ns-scroll-shadow-on-chrome:rgba\(0,0,0,(\.\d+)\);").Groups[1].Value,
            CultureInfo.InvariantCulture);
        var chrome = (dark ? brand.Dark : brand.Light).Chrome;

        Assert.Equal(expected, chrome);

        foreach (var offset in new[] { 1, 3, 5 })
        {
            var ground = Convert.ToInt32(chrome.Substring(offset, 2), 16);
            var edge = (int)Math.Round(ground * (1 - alpha), MidpointRounding.AwayFromZero);

            Assert.InRange(ground - edge, least, most);
        }
    }

    /// <summary>nsail#5782 AC4, K3: the rail's edge follows the chrome it falls on. A light chrome
    /// under the dark scheme keeps light's faint band, where dark's would be a line; a dark chrome
    /// under the light scheme keeps the light scheme's.</summary>
    [Theory]
    [InlineData(true, "#201f1b", "rgba(0,0,0,.21)")]
    [InlineData(true, "#fcfbf9", "rgba(0,0,0,.042)")]
    [InlineData(false, "#fcfbf9", "rgba(0,0,0,.042)")]
    [InlineData(false, "#201f1b", "rgba(0,0,0,.042)")]
    public void TheRailsScrollShadowFollowsItsChrome(bool dark, string chrome, string expected)
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(!dark);

        var brand = new Brand();
        brand.Dark.Chrome = chrome;
        brand.Light.Chrome = chrome;

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, brand)
            .Add(x => x.Dark, dark));

        Assert.Contains($"--ns-scroll-shadow-on-chrome:{expected};", cut.Markup);
    }

    /// <summary>nsail#5782 K4: no pick and the device answering dark paints dark's shadow, the
    /// same as an explicit dark pick.</summary>
    [Fact]
    public void TheDevicesDarkBlockCarriesDarksScrollShadow()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true);

        var cut = Render<NsTheme>(p => p.Add(x => x.Brand, new Brand()));

        var block = cut.Markup[cut.Markup.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal)..];

        Assert.Contains("--ns-scroll-shadow:rgba(0,0,0,.21);", block);
        Assert.Contains("--ns-scroll-shadow-on-chrome:rgba(0,0,0,.21);", block);
    }

    [Fact]
    public void TheColorSchemeFollowsTheLitSchemeAndFlipsWithIt()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(false);

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, true));

        Assert.Contains("color-scheme:dark;", cut.Markup);

        cut.Render(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, false));

        Assert.Contains("color-scheme:light;", cut.Markup);
        Assert.DoesNotContain("color-scheme:dark;", cut.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheVendorsOwnScrollbarIsOffSoEveryScrollerInheritsTheHouses(bool dark)
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(dark);

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, TwoSchemeBrand)
            .Add(x => x.Dark, dark));

        Assert.DoesNotContain("scrollbar-color", cut.Markup);
        Assert.DoesNotContain("scrollbar-width", cut.Markup);
        Assert.DoesNotContain("::-webkit-scrollbar", cut.Markup);
        Assert.DoesNotContain("#c4c4c4", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }
    // nsail#3655: a Brand's colours are written into a page-wide <style>, so one that is not a
    // colour paints as its scheme's default and nothing of it reaches either stylesheet.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AColourThatIsNotOnePaintsAsTheSchemesDefault(bool dark)
    {
        const string planted = "red;} body{background:url(//x)}";

        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(dark);

        var brand = new Brand();

        foreach (var scheme in new[] { brand.Light, brand.Dark })
        {
            scheme.Info = planted;
            scheme.TextOnInfo = planted;
            scheme.TextOnChrome = planted;
            scheme.Accent = planted;
        }

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, brand)
            .Add(x => x.Dark, dark));

        var expected = dark ? BrandTheme.DefaultDark() : BrandTheme.DefaultLight();

        Assert.DoesNotContain("url(//x)", cut.Markup);
        Assert.DoesNotContain("red;", cut.Markup);
        Assert.Contains($"--ns-accent-ink:{expected.AccentInk};", cut.Markup);
        Assert.Contains($"--ns-accent-on-chrome:{expected.AccentOnChrome};", cut.Markup);
        Assert.Contains(dark ? $"--ns-alert-info-ink:{expected.TextOnInfo};" : $"--ns-alert-info-border:{expected.Info};", cut.Markup);
    }

    // Unset preference and a device that has not answered: the dark block the stylesheet
    // relights with carries the vendor's declarations too.
    [Fact]
    public void AColourThatIsNotOneReachesNotEvenTheDevicesDarkBlock()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true);

        var brand = new Brand();

        brand.Dark.Info = "red;} body{background:url(//x)}";
        brand.Dark.RowHover = "#fff;} *{display:none}";

        var cut = Render<NsTheme>(p => p.Add(x => x.Brand, brand));

        Assert.Contains("@media (prefers-color-scheme: dark)", cut.Markup);
        Assert.DoesNotContain("url(//x)", cut.Markup);
        Assert.DoesNotContain("display:none", cut.Markup);
    }

    // K1: every hex shape a Brand carries today, the eight-digit RowHover included, as written.
    [Fact]
    public void EveryHexABrandCarriesPaintsAsWritten()
    {
        JSInterop.Setup<bool>("mudThemeProvider.isDarkMode", _ => true).SetResult(true);

        var brand = new Brand();

        brand.Dark.Info = "#4af";
        brand.Dark.TextOnInfo = "#000a";

        var cut = Render<NsTheme>(p => p
            .Add(x => x.Brand, brand)
            .Add(x => x.Dark, true));

        Assert.Contains("--ns-alert-info-bg:#4af;", cut.Markup);
        Assert.Contains("--ns-alert-info-ink:#000a;", cut.Markup);
    }
}
