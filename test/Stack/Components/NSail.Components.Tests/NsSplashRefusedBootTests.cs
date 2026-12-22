// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>The notice a browser that cannot run the runtime reads on the splash: carried in the
/// document's language from the component strings, hidden and empty until nsapp.refuseBoot writes
/// it in place of the bar and «Cargando» (proven by running it, in NSail.React.Ui's
/// ns-boot.test.ts).</summary>
public sealed class NsSplashRefusedBootTests : BunitContext
{
    [Theory]
    [InlineData("es", "Este navegador no puede abrir la aplicación. Actualizalo o abrila en otro navegador más nuevo.")]
    [InlineData("en", "This browser can't open the app. Update it or open it in a newer browser.")]
    public void TheNoticeIsCarriedHiddenInTheDocumentsLanguage(string language, string notice)
    {
        Services.AddSingleton(new LanguageProvider { Current = language });
        Services.AddStringsFromAssembly(typeof(NsSplash).Assembly);

        var cut = Render<NsSplash>();
        var refused = cut.Find("#ns-splash-refused");

        Assert.Equal(notice, refused.GetAttribute("data-notice"));
        Assert.Equal("", refused.TextContent.Trim());
        Assert.True(refused.HasAttribute("hidden"));
        Assert.DoesNotContain("display", refused.GetAttribute("style"), StringComparison.Ordinal);
        Assert.Equal("alert", refused.GetAttribute("role"));
    }
}
