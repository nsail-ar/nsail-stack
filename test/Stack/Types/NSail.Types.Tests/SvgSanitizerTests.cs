// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Icons;

namespace NSail.Types.Tests;

public class SvgSanitizerTests
{
    [Fact]
    public void OnloadHandler_IsDropped()
    {
        var clean = SvgSanitizer.Sanitize("<svg onload=\"x()\"><path d=\"M0 0\"/></svg>");

        Assert.DoesNotContain("onload", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<path", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void UnquotedHandler_IsRefusedAsMalformed()
    {
        Assert.Equal(string.Empty, SvgSanitizer.Sanitize("<svg onload=x>"));
        Assert.False(SvgSanitizer.IsClean("<svg onload=x>"));
    }

    [Fact]
    public void ImageWithErrorHandler_IsDropped()
    {
        var markup = "<image href=\"x\" onerror=\"y\"/>";

        Assert.DoesNotContain("image", SvgSanitizer.Sanitize(markup), StringComparison.OrdinalIgnoreCase);
        Assert.False(SvgSanitizer.IsClean(markup));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<foreignObject><div/></foreignObject>")]
    [InlineData("<a href=\"javascript:alert(1)\"><path d=\"M0 0\"/></a>")]
    [InlineData("<use href=\"javascript:alert(1)\"/>")]
    [InlineData("<use href=\"https://evil/x.svg#a\"/>")]
    [InlineData("<path d=\"M0 0\" style=\"fill:url(https://evil)\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"url(https://evil/x)\"/>")]
    [InlineData("<style>*{background:url(x)}</style>")]
    [InlineData("<animate attributeName=\"href\" to=\"javascript:alert(1)\"/>")]
    public void Hostile_LeavesNothingExecutable(string markup)
    {
        var clean = SvgSanitizer.Sanitize(markup);

        Assert.False(SvgSanitizer.IsClean(markup));
        Assert.DoesNotContain("javascript", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("script", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<style", clean, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("<path d=\"M0 0\" fill=\"url(#a), url(https://x.test/p)\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"url( '#a'), url( 'https://x.test/p')\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"image-set('https://x.test/p' 1x)\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"-webkit-image-set(url(#a) 1x, 'https://x.test/p' 2x)\"/>")]
    [InlineData("<path d=\"M0 0\" mask=\"image('https://x.test/p')\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"u\\72l(https://x.test/p)\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"\\75 rl(https://x.test/p)\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"url(#a) \\68ttps://x.test/p\"/>")]
    [InlineData("<path d=\"M0 0\" fill=\"u&#x72;l(https://x.test/p)\"/>")]
    public void AnOutsideReferenceSurvivesInNoForm(string markup)
    {
        var clean = SvgSanitizer.Sanitize(markup);

        Assert.False(SvgSanitizer.IsClean(markup));
        Assert.DoesNotContain("x.test", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<path", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalPaintsAndColorFunctions_AreKept()
    {
        var markup = "<g><path d=\"M0 0\" fill=\"url(#a)\" stroke=\"url( '#b' )\" clip-path=\"url(#c)\" mask=\"url(#d)\"/><path d=\"M0 0\" fill=\"rgb(1 2 3)\" stroke=\"var(--ns-ink)\" aria-label=\"Total(ARS) \\ x\"/></g>";

        Assert.True(SvgSanitizer.IsClean(markup));
        Assert.Equal(markup.Replace("/>", "></path>", StringComparison.Ordinal), SvgSanitizer.Sanitize(markup));
    }

    [Theory]
    [InlineData("calc(var(--x))")]
    [InlineData("translate(calc(50% - 10px))")]
    [InlineData("rgb(calc(255*0.5) 0 0)")]
    [InlineData("min(calc(1px), 2px)")]
    [InlineData("calc(url(#a))")]
    public void ACallNestedFirstIsKept(string value)
    {
        var markup = $"<path d=\"M0 0\" fill=\"{value}\"></path>";

        Assert.True(SvgSanitizer.IsClean(markup));
        Assert.Equal(markup, SvgSanitizer.Sanitize(markup));
    }

    [Fact]
    public void PlainPaths_AreKept()
    {
        var markup = "<g transform=\"translate(0,24) scale(0.025)\"><path d=\"M444-444H240\"/></g>";

        Assert.True(SvgSanitizer.IsClean(markup));
        Assert.Contains("transform=\"translate(0,24) scale(0.025)\"", SvgSanitizer.Sanitize(markup), StringComparison.Ordinal);
        Assert.Contains("d=\"M444-444H240\"", SvgSanitizer.Sanitize(markup), StringComparison.Ordinal);
    }

    [Fact]
    public void LogoDocument_KeepsLocalGradientReferences()
    {
        var markup = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><defs><linearGradient id=\"g\"><stop offset=\"0\" stop-color=\"red\"/></linearGradient></defs><rect width=\"10\" height=\"10\" fill=\"url(#g)\"/></svg>";

        Assert.True(SvgSanitizer.IsClean(markup));
        Assert.Contains("fill=\"url(#g)\"", SvgSanitizer.Sanitize(markup), StringComparison.Ordinal);
    }

    [Fact]
    public void Glyph_IsSanitizedWhenBuiltAndWhenRead()
    {
        var built = new Glyph("<path d=\"M0 0\" onclick=\"x()\"/>");
        var read = JsonSerializer.Deserialize<Glyph>("\"<image href=\\\"x\\\" onerror=\\\"y\\\"/>\"");

        Assert.DoesNotContain("onclick", built.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("image", read.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeepsADocumentWithADoctype()
    {
        var svg = "<?xml version=\"1.0\"?><!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 9 9\"><path d=\"M0 0\"/></svg>";

        Assert.True(SvgSanitizer.HasDrawing(SvgSanitizer.Sanitize(svg)));
    }

    [Fact]
    public void AnEmbeddedRasterLeavesNothingDrawable()
    {
        var clean = SvgSanitizer.Sanitize("<svg viewBox=\"0 0 9 9\"><image href=\"data:image/png;base64,AA\"/></svg>");

        Assert.False(SvgSanitizer.HasDrawing(clean));
    }

    [Fact]
    public void ALabelMentioningDataStays()
    {
        Assert.True(SvgSanitizer.IsClean("<path d=\"M0 0\" aria-label=\"ver data: x\"/>"));
    }

    [Fact]
    public void ACutOutShapeInDefsDrawsNothing()
    {
        var clean = SvgSanitizer.Sanitize("<svg viewBox=\"0 0 240 60\"><defs><clipPath id=\"c\"><path d=\"M0 0h240v60H0z\"/></clipPath></defs><image clip-path=\"url(#c)\" href=\"data:image/png;base64,AA\"/></svg>");

        Assert.False(SvgSanitizer.HasDrawing(clean));
        Assert.True(SvgSanitizer.HasDrawing("<svg><g><path d=\"M0 0\"/></g></svg>"));
    }

    [Fact]
    public void AGlyphReportsWhatItDropped()
    {
        Assert.True(new Glyph("<svg onload=\"x()\"><path d=\"M0 0\"/></svg>").Altered);
        Assert.True(new Glyph("<svg onload=x>").Altered);
        Assert.False(new Glyph("<path d=\"M0 0\"/>").Altered);
    }

    [Fact]
    public void AGlyphPastTheBoundIsRefusedBeforeAnyParsing()
    {
        var markup = "<path d=\"" + new string('M', Glyph.MaxLength) + "\"/>";
        var glyph = new Glyph(markup);

        Assert.True(glyph.Altered);
        Assert.Equal(string.Empty, glyph.Markup);
    }

    [Fact]
    public void AGlyphAtTheBoundIsStillRead()
    {
        var fill = new string('M', Glyph.MaxLength - "<path d=\"\"/>".Length);
        var glyph = new Glyph("<path d=\"" + fill + "\"/>");

        Assert.False(glyph.Altered);
        Assert.NotEqual(string.Empty, glyph.Markup);
    }

    [Fact]
    public void AnOversizedGlyphOnTheWireIsRefusedWithoutBeingParsed()
    {
        var json = JsonSerializer.Serialize("<path d=\"" + new string('M', Glyph.MaxLength * 100) + "\"/>");
        var glyph = JsonSerializer.Deserialize<Glyph>(json);

        Assert.True(glyph.Altered);
        Assert.Equal(string.Empty, glyph.Markup);
    }

    [Fact]
    public void NamesOnlyTheRootSvgAndKeepsAFragmentAsItIs()
    {
        var clean = SvgSanitizer.Sanitize("<svg viewBox=\"0 0 1 1\" aria-hidden=\"true\"><g role=\"x\"><path d=\"M0 0\"/></g></svg>");
        var named = SvgSanitizer.Name(clean, "A & \"B\"");

        Assert.StartsWith("<svg viewBox=\"0 0 1 1\" role=\"img\" aria-label=\"A &amp; &quot;B&quot;\">", named);
        Assert.Contains("<g role=\"x\">", named);
        Assert.DoesNotContain("aria-hidden", named);
        Assert.True(SvgSanitizer.IsClean(named));
        Assert.Equal(clean, SvgSanitizer.Name(clean, null));
        Assert.Equal("<path d=\"M0 0\"></path><path d=\"M1 1\"></path>", SvgSanitizer.Name("<path d=\"M0 0\"></path><path d=\"M1 1\"></path>", "A"));
    }
}
