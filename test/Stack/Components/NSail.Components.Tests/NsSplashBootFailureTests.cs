// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>A boot that fails is answered on the splash from the Stack's own strings: the line and
/// a reload the person presses, drawn hidden and shown only by ns.js's boot-failure signal.</summary>
public sealed class NsSplashBootFailureTests : BunitContext
{
    IRenderedComponent<NsSplash> Rendered(string language)
    {
        Services.AddSingleton(new LanguageProvider { Current = language });
        Services.AddStringsFromAssembly(typeof(NsSplash).Assembly);

        return Render<NsSplash>();
    }

    [Theory]
    [InlineData("es", "No se pudo iniciar la aplicación en este navegador.", "Recargar")]
    [InlineData("en", "The app could not start in this browser.", "Reload")]
    public void TheFailureLineAndItsReloadSpeakTheSessionsLanguage(string language, string line, string reload)
    {
        var cut = Rendered(language);
        var failed = cut.Find("#ns-splash-failed");

        Assert.Equal(line, failed.QuerySelector("div")!.TextContent.Trim());
        Assert.Equal(reload, failed.QuerySelector("button")!.TextContent.Trim());
    }

    [Fact]
    public void TheFailureIsHiddenWhileTheBootIsInFlight()
    {
        var cut = Rendered("es");
        var failed = cut.Find("#ns-splash-failed");

        Assert.True(failed.HasAttribute("hidden"));
        Assert.Equal("alert", failed.GetAttribute("role"));
        Assert.DoesNotContain("display", failed.GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void ReloadLoadsTheDocumentAgainOnlyWhenPressed()
    {
        var cut = Rendered("es");
        var reload = cut.Find("#ns-splash-failed button");
        var script = cut.Find("script:last-of-type").TextContent;

        Assert.Equal("button", reload.GetAttribute("type"));
        Assert.Equal("location.reload()", reload.GetAttribute("onclick"));
        Assert.Equal(1, CountOf(cut.Markup, "location.reload("));
        Assert.DoesNotContain("location.reload", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBootFailureSignalSwapsTheBarAndThePercentageForTheFailure()
    {
        var cut = Rendered("es");
        var script = cut.Find("script:last-of-type").TextContent;
        var handler = script[script.IndexOf("window.nsapp.onBootFailed(", StringComparison.Ordinal)..];

        Assert.Contains("#ns-splash .ns-splash-track, #ns-splash-loading", handler, StringComparison.Ordinal);
        Assert.Contains("failed.hidden = false;", handler, StringComparison.Ordinal);
    }

    static int CountOf(string text, string value)
    {
        var count = 0;

        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
