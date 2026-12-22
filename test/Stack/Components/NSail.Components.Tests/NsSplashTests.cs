// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

public sealed class NsSplashTests : BunitContext
{
    public NsSplashTests()
    {
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
    }

    [Fact]
    public void WithoutALogoNoMarkIsDrawnAndTheSplashStillStands()
    {
        var cut = Render<NsSplash>();

        Assert.Empty(cut.FindAll("#ns-splash-logo"));
        Assert.NotNull(cut.Find("#ns-splash"));
        Assert.NotNull(cut.Find(".ns-splash-track"));
    }

    [Fact]
    public void TheSvgAllowlistTheScriptFiltersWithIsInjectedFromTheSanitizer()
    {
        var cut = Render<NsSplash>();
        var script = cut.Find("script").TextContent;

        foreach (var element in NSail.Icons.SvgSanitizer.AllowedElements)
        {
            Assert.Contains("\"" + element.ToLowerInvariant() + "\"", script, StringComparison.Ordinal);
        }

        foreach (var function in NSail.Icons.SvgSanitizer.AllowedFunctions)
        {
            Assert.Contains("\"" + function.ToLowerInvariant() + "\"", script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheInlinedMarkIsABlockSoNoBaselineGapSitsUnderIt()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var script = cut.Find("script").TextContent;

        Assert.Contains("root.style.display = \"block\";", script, StringComparison.Ordinal);
        Assert.True(
            script.IndexOf("root.style.display", StringComparison.Ordinal) < script.IndexOf("window.nsapp.fitMark(root)", StringComparison.Ordinal),
            "the svg must be a block before fitMark measures it");
    }

    [Fact]
    public void TheInlinedMarkIsFittedToItsArtworkAndKeepsItsRatio()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var script = cut.Find("script").TextContent;

        Assert.Contains("window.nsapp.fitMark(root);", script, StringComparison.Ordinal);
        Assert.Contains("root.setAttribute(\"preserveAspectRatio\", \"xMidYMid meet\");", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMarkIsDrawnInASquareRegionCentredOnTheAxis()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var region = cut.Find("#ns-splash-logo").GetAttribute("style");
        var image = cut.Find("#ns-splash-logo img").GetAttribute("style");

        Assert.Contains($"width:{NsSplash.MarkHeight}px", region, StringComparison.Ordinal);
        Assert.Contains($"height:{NsSplash.MarkHeight}px", region, StringComparison.Ordinal);
        Assert.Contains("align-items:center", region, StringComparison.Ordinal);
        Assert.Contains("justify-content:center", region, StringComparison.Ordinal);
        Assert.Contains("object-fit:contain", image, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBlockIsOneFixedWidthWithFixedSpacingAndTheNameDoesNotSizeIt()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo").Add(c => c.BrandUrl, "api/branding/public"));
        var block = cut.Find("#ns-splash-block");
        var script = cut.Find("script").TextContent;

        Assert.Contains($"width:{NsSplash.BlockWidth}px", block.GetAttribute("style"), StringComparison.Ordinal);
        Assert.DoesNotContain("gap-", block.ClassName ?? "", StringComparison.Ordinal);
        Assert.Contains($"margin-bottom:{NsSplash.MarkGap}px", cut.Find("#ns-splash-logo").GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains($"margin-bottom:{NsSplash.NameGap}px", cut.Find("#ns-splash-name").GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains($"margin-top:{NsSplash.LoadingGap}px", cut.Find("#ns-splash-loading").GetAttribute("style"), StringComparison.Ordinal);
        Assert.DoesNotContain("measureNaturalWidth", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongNameBreaksInsideTheBlockRatherThanSpillingPastIt()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.BrandUrl, "api/branding/public"));
        var name = cut.Find("#ns-splash-name").GetAttribute("style");

        Assert.Contains("width:100%", name, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap:break-word", name, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFourRowsStackInOrderBeforeTheTwoHiddenSwapsAndTheBarAndTextTakeTheBlocksWidth()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var rows = cut.Find("#ns-splash-block").Children;

        // The fifth and sixth children are the refused browser's notice and the boot's failure,
        // hidden: shown, either takes the bar's and the percentage's place, so the block still
        // stands at four rows.
        Assert.Equal(["ns-splash-logo", "ns-splash-name", "", "ns-splash-loading", "ns-splash-refused", "ns-splash-failed"], rows.Select(r => r.Id ?? "").ToArray());
        Assert.True(rows[4].HasAttribute("hidden"));
        Assert.True(rows[5].HasAttribute("hidden"));
        Assert.Contains("width:100%", rows[4].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("width:100%", rows[5].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("ns-splash-track", rows[2].ClassName, StringComparison.Ordinal);
        Assert.Contains("width:100%", rows[2].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("width:100%", rows[3].GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("text-align:center", rows[3].GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheFirstFrameIsABlockToo()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));

        Assert.Contains("display:block", cut.Find("#ns-splash-logo > picture").GetAttribute("style"), StringComparison.Ordinal);
        Assert.Contains("display:block", cut.Find("#ns-splash-logo img").GetAttribute("style"), StringComparison.Ordinal);
    }

    // An SVG with only a viewBox has no size of its own: drawn at width:auto it measures 0x0.
    [Fact]
    public void TheFirstFramesImgFillsTheSquareByItsRatio()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var picture = cut.Find("#ns-splash-logo > picture").GetAttribute("style");
        var image = cut.Find("#ns-splash-logo img").GetAttribute("style");

        Assert.Contains("width:100%", picture, StringComparison.Ordinal);
        Assert.Contains("height:100%", picture, StringComparison.Ordinal);
        Assert.Contains("width:100%", image, StringComparison.Ordinal);
        Assert.Contains("height:100%", image, StringComparison.Ordinal);
        Assert.Contains("object-fit:contain", image, StringComparison.Ordinal);
        Assert.DoesNotContain("auto", image, StringComparison.Ordinal);
    }

    // Blazor writes --blazor-load-percentage-text already quoted ("45%"), so the fallback is the
    // CSS string "…" itself, not a string that holds quote marks.
    [Fact]
    public void BeforeTheFirstSampleThePercentReadsABareEllipsis()
    {
        var css = HouseStylesheet.Read();

        Assert.Matches(
            @"\.ns-splash-percent::after\s*\{\s*content:\s*var\(--blazor-load-percentage-text,\s*""…""\);",
            css);
    }

    // The script fetches only from #ns-splash-logo's data attributes, so no host means no request.
    [Fact]
    public void WithTheDefaultHouseMarkNoMarkIsDrawnOrRequested()
    {
        Services.AddComponentServices();

        var cut = Render<NsSplash>();

        Assert.Empty(cut.FindAll("#ns-splash-logo"));
        Assert.Empty(cut.FindAll("picture, img"));
    }
}
