// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>The splash is drawn before any theme exists, so a brand's dark mark reaches it by the
/// OS scheme on the first frame and by the splash's own painted ground once the script has read it.</summary>
public sealed class NsSplashDarkLogoTests : BunitContext
{
    void Setup()
    {
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.Loading"] = "Cargando"
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
    }

    [Fact]
    public void ADarkMarkRidesTheFirstFrameAndTheScript()
    {
        Setup();

        var cut = Render<NsSplash>(parameters => parameters
            .Add(splash => splash.LogoUrl, "/api/branding/logo")
            .Add(splash => splash.DarkLogoUrl, "/api/branding/logo?dark=true"));

        var source = cut.Find("picture > source");

        Assert.Equal("(prefers-color-scheme: dark)", source.GetAttribute("media"));
        Assert.Equal("/api/branding/logo?dark=true", source.GetAttribute("srcset"));
        Assert.Equal("/api/branding/logo?dark=true", cut.Find("#ns-splash-logo").GetAttribute("data-dark-logo"));
        Assert.Equal("/api/branding/logo", cut.Find("picture > img").GetAttribute("src"));
    }

    [Fact]
    public void WithoutADarkMarkTheOneLogoServesBothGrounds()
    {
        Setup();

        var cut = Render<NsSplash>(parameters => parameters.Add(splash => splash.LogoUrl, "/api/branding/logo"));

        Assert.Empty(cut.FindAll("picture > source"));
        Assert.Null(cut.Find("#ns-splash-logo").GetAttribute("data-dark-logo"));
    }

    // A host may render the splash ahead of NsTheme's <style>: read at parse time the ground is
    // transparent and the OS scheme would pick the mark. The fetch waits for the ground to be
    // painted, with DOMContentLoaded only as the last resort, so the mark does not wait for a
    // parser-blocking loader script either.
    [Fact]
    public void TheMarkIsPickedOnceTheGroundIsPainted()
    {
        Setup();

        var cut = Render<NsSplash>(parameters => parameters
            .Add(splash => splash.LogoUrl, "/api/branding/logo")
            .Add(splash => splash.DarkLogoUrl, "/api/branding/logo?dark=true"));

        var script = string.Concat(cut.FindAll("script").Select(s => s.TextContent));
        var wait = Regex.Match(script, @"function whenGroundPainted\(then\) \{(.+?)\n    \}\n", RegexOptions.Singleline).Groups[1].Value;

        Assert.Matches(@"whenGroundPainted\(\(\) => fetch\(logoUrl\(host\)", script);
        Assert.Single(Regex.Matches(script, @"fetch\(logoUrl\("));
        Assert.Contains("new MutationObserver", wait, StringComparison.Ordinal);
        Assert.Contains("if (groundChannels())", wait, StringComparison.Ordinal);
        Assert.Contains("document.addEventListener(\"DOMContentLoaded\", settle)", wait, StringComparison.Ordinal);
    }

    // The ground is read off the computed background, which the browser always writes as
    // rgb()/rgba() numbers: a pattern that takes none of them leaves the OS scheme to pick the
    // mark, and an app whose own theme is dark under a light OS wears the light mark.
    [Theory]
    [InlineData("rgb(18, 18, 18)", new[] { "18", "18", "18" })]
    [InlineData("rgba(250, 249, 247, 0.5)", new[] { "250", "249", "247", "0.5" })]
    public void TheGroundsChannelsAreReadOffItsComputedColour(string computed, string[] channels)
    {
        Setup();

        var cut = Render<NsSplash>(parameters => parameters
            .Add(splash => splash.LogoUrl, "/api/branding/logo")
            .Add(splash => splash.DarkLogoUrl, "/api/branding/logo?dark=true"));

        var script = string.Concat(cut.FindAll("script").Select(s => s.TextContent));
        var pattern = Regex.Match(script, @"backgroundColor\.match\(/(.+?)/g\)").Groups[1].Value;

        Assert.Equal(channels, Regex.Matches(computed, pattern).Select(m => m.Value).ToArray());
    }

    [Fact]
    public void HandedNoLogoTheSplashWearsTheHouseMarkAndItsDarkMark()
    {
        Setup();
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/house/mark.svg", "/house/mark-dark.svg")));

        var cut = Render<NsSplash>();

        var host = cut.Find("#ns-splash-logo");

        Assert.Equal("/house/mark.svg", host.GetAttribute("data-logo"));
        Assert.Equal("/house/mark-dark.svg", host.GetAttribute("data-dark-logo"));
        Assert.Equal("/house/mark-dark.svg", cut.Find("picture > source").GetAttribute("srcset"));
        Assert.Equal("/house/mark.svg", cut.Find("picture > img").GetAttribute("src"));
    }

    [Fact]
    public void AHouseMarkWithNoDarkUrlServesBothGrounds()
    {
        Setup();
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/house/mark.svg")));

        var cut = Render<NsSplash>();

        Assert.Equal("/house/mark.svg", cut.Find("picture > img").GetAttribute("src"));
        Assert.Empty(cut.FindAll("picture > source"));
        Assert.Null(cut.Find("#ns-splash-logo").GetAttribute("data-dark-logo"));
    }

    [Fact]
    public void ANamedLogoBeatsTheHouseMark()
    {
        Setup();
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/house/mark.svg", "/house/mark-dark.svg")));

        var cut = Render<NsSplash>(parameters => parameters
            .Add(splash => splash.LogoUrl, "/api/branding/logo")
            .Add(splash => splash.DarkLogoUrl, "/api/branding/logo?dark=true"));

        Assert.Equal("/api/branding/logo", cut.Find("#ns-splash-logo").GetAttribute("data-logo"));
        Assert.Equal("/api/branding/logo?dark=true", cut.Find("#ns-splash-logo").GetAttribute("data-dark-logo"));
    }
}
