// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>The flat rung's word-and-icon face: an Icon handed to an Inline link alongside a
/// Label draws both, the glyph beside the word. This is the face itself, not the icon-only or
/// word-only ones NsLinkDomProbeTests already covers. It is a primitive's contract and no
/// screen owes it a caller, so the Stack is where it is proven.</summary>
public sealed class NsLinkIconedAnchorTests : BunitContext
{
    public NsLinkIconedAnchorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();

        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>()).NavigateTo("/probe");
    }

    [Fact]
    public void AnIconedInlineLinkKeepsBothTheGlyphAndTheWord()
    {
        // Breakpoint=Always is not a claim that this face reads it: it never does (actions.md,
        // "the one exception"). It stands for the only way a caller reaches the face at all —
        // anything but Never, with a Label — so the test asks for it the way a screen would.
        var anchor = Render<NsLink>(p => p
            .Add(x => x.Href, "directory/parties/1")
            .Add(x => x.Icon, NsIcons.Badge)
            .Add(x => x.Breakpoint, NsBreakpoint.Always)
            .Add(x => x.Label, "Perfil")).Find("a");

        Assert.NotEmpty(anchor.QuerySelectorAll(".mud-icon-root"));
        Assert.Contains("Perfil", anchor.TextContent);
    }

    // Guards the word-only neighbor face, not the fix above — it holds unchanged on main too.
    // The two faces share one branch in NsLink.razor, and a change that iconed this one by
    // accident would pass the fact above without this one catching it.
    [Fact]
    public void AWordOnlyInlineLinkCarriesNoIcon()
    {
        var anchor = Render<NsLink>(p => p
            .Add(x => x.Href, "directory/parties/1")
            .Add(x => x.Label, "Perfil")).Find("a");

        Assert.Empty(anchor.QuerySelectorAll(".mud-icon-root"));
    }

    // nsail#2696 — a bare anchor has no box a touch-target floor could grow, which is what left
    // it out of the 44px rule actions.md otherwise states for every worded act. ns-link is the
    // box (ns-mud.css); every worded Inline face wears it whether or not it also carries an
    // Icon, which is what keeps the two faces answering the same question.
    [Fact]
    public void TheWordOnlyAnchorCarriesTheTouchTargetClass()
    {
        var anchor = Render<NsLink>(p => p
            .Add(x => x.Href, "directory/parties/1")
            .Add(x => x.Label, "Perfil")).Find("a");

        Assert.Contains("ns-link", anchor.ClassList);
    }

    // A link inside running text must be told from it by more than hue; bUnit computes no style,
    // so the rule is read off the stylesheet.
    [Fact]
    public void TheStylesheetInksAndUnderlinesTheAnchor()
    {
        var css = HouseStylesheet.Read();
        var start = css.IndexOf("\n.ns-link {", StringComparison.Ordinal);
        Assert.True(start >= 0, "the .ns-link rule was not found in the stylesheet.");

        var rule = css[start..css.IndexOf('}', start)];

        Assert.Contains("text-decoration: underline", rule);

        var region = css.IndexOf(") .ns-link {", StringComparison.Ordinal);
        Assert.StartsWith(":where(", css[css.LastIndexOf('\n', region)..].TrimStart());
        Assert.True(region >= 0, "the content-region .ns-link ink rule was not found.");
        Assert.Contains("color: var(--ns-accent-ink", css[region..css.IndexOf('}', region)]);
        Assert.Contains(".ns-bare-frame", css[css.LastIndexOf('\n', region)..region]);

        var inherit = css.IndexOf(".mud-alert, .mud-table", StringComparison.Ordinal);
        Assert.True(inherit >= 0, "the inheriting-ground .ns-link rule was not found.");
        Assert.Contains("color: inherit", css[inherit..css.IndexOf('}', inherit)]);
        Assert.True(inherit > region, "the inheriting rule must follow the inking one: they tie.");

        Assert.Contains(".ns-markdown a,\n.ns-contract-text a {", css);
    }

    // NsFullLayout with no Menu draws no .mud-main-content, so its frame names itself as the
    // region the stylesheet inks the anchor in.
    [Fact]
    public void TheBareFrameHoldsTheAnchorInAnInkingRegion()
    {
        var layout = Render<NsFullLayout>(p => p
            .AddChildContent<NsLink>(link => link
                .Add(x => x.Href, "/forgot")
                .Add(x => x.Label, "Olvidé mi contraseña")));

        Assert.NotNull(layout.Find(".ns-bare-frame .ns-link"));
    }

    // bUnit renders no media query, so the floor the class earns is read off the stylesheet
    // itself (HouseStylesheet) rather than measured.
    [Fact]
    public void TheStylesheetFloorsTheClassUnderACoarsePointer()
    {
        var css = HouseStylesheet.Read();

        // The file carries a second @media (pointer: coarse) block above this one, so the search
        // is keyed off the full compound selector, not the media query.
        var start = css.IndexOf(".mud-button, .ns-link, .ns-segment, .ns-whisper-tap a {", StringComparison.Ordinal);
        Assert.True(start >= 0, "the .ns-link touch-target floor was not found in the stylesheet.");

        var end = css.IndexOf('}', start);

        Assert.Contains("min-height: 44px;", css[start..end], StringComparison.Ordinal);
    }
}
