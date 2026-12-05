// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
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
    public void TheFourRowsStackInOrderAndTheBarAndTextTakeTheBlocksWidth()
    {
        var cut = Render<NsSplash>(p => p.Add(c => c.LogoUrl, "api/branding/logo"));
        var rows = cut.Find("#ns-splash-block").Children;

        Assert.Equal(["ns-splash-logo", "ns-splash-name", "", "ns-splash-loading"], rows.Select(r => r.Id ?? "").ToArray());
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
}
