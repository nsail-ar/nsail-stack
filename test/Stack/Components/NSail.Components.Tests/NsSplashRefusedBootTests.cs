// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>The notice a browser that cannot run the runtime reads on the splash: rendered in the
/// document's language from the component strings, hidden until nsapp.refuseBoot shows it in
/// place of the bar and «Cargando».</summary>
public sealed class NsSplashRefusedBootTests : BunitContext
{
    [Theory]
    [InlineData("es", "Este navegador no puede abrir la aplicación. Actualizalo o abrila en otro navegador más nuevo.")]
    [InlineData("en", "This browser can't open the app. Update it or open it in a newer browser.")]
    public void TheNoticeIsRenderedHiddenInTheDocumentsLanguage(string language, string notice)
    {
        Services.AddSingleton(new LanguageProvider { Current = language });
        Services.AddStringsFromAssembly(typeof(NsSplash).Assembly);

        var cut = Render<NsSplash>();
        var refused = cut.Find("#ns-splash-refused");

        Assert.Equal(notice, refused.TextContent.Trim());
        Assert.Contains("display:none", refused.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal("alert", refused.GetAttribute("role"));
    }

    [Fact]
    public void ARefusedBootHidesTheBarAndTheLoadingRowAndShowsTheNotice()
    {
        Services.AddStringsFromAssembly(typeof(NsSplash).Assembly);

        var script = Render<NsSplash>().Find("script").TextContent;
        var start = script.IndexOf("window.nsapp.onBootRefused(", StringComparison.Ordinal);

        Assert.True(start >= 0, "the splash must answer nsapp.refuseBoot");

        var handler = script[start..script.IndexOf("window.nsapp.onAppReady(", start, StringComparison.Ordinal)];

        Assert.Contains("querySelector(\".ns-splash-track\").style.display = \"none\"", handler, StringComparison.Ordinal);
        Assert.Contains("getElementById(\"ns-splash-loading\").style.display = \"none\"", handler, StringComparison.Ordinal);
        Assert.Contains("getElementById(\"ns-splash-refused\").style.display = \"\"", handler, StringComparison.Ordinal);
    }
}
