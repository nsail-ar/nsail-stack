// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#2207: the system is drivable from the keyboard, and the whole of how a chord
/// finds the act it runs is the CLAIM a control publishes on itself — data-ns-keys, which the
/// layer in ns.js dispatches on, and aria-keyshortcuts, which is the same claim where it is
/// read rather than seen.
///
/// <para>So this suite is that claim's other half, pinned the way NsComboboxExpandedMarkTests
/// pins the mark its own guard keys on: the dispatch itself cannot be proved at this layer —
/// bUnit renders through AngleSharp, which runs no script and performs no implicit form
/// submission — and is held by the browser suites. What is held here is that the controls go on
/// publishing what the layer looks for, so the day one stops the failure has a name instead of
/// a keyboard that quietly does nothing.</para></summary>
public sealed class KeyChordClaimTests : BunitContext, IAsyncLifetime
{
    public KeyChordClaimTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    IRenderedComponent<ChordHost> Mount(bool untracked = false)
    {
        return Render<ChordHost>(p => p
            .Add(x => x.RouteTable, new RouteTable(typeof(KeyChordClaimTests).Assembly, []))
            .Add(x => x.Model, new SubmitTrackingModel())
            .Add(x => x.Untracked, untracked));
    }

    static string? Claim(IRenderedComponent<IComponent> host, string css)
    {
        return host.Find(css).GetAttribute(NsKeys.Attribute);
    }

    static string? Announced(IRenderedComponent<IComponent> host, string css)
    {
        return host.Find(css).GetAttribute("aria-keyshortcuts");
    }

    static string? AriaLabel(IRenderedComponent<IComponent> host, string css)
    {
        return host.Find(css).GetAttribute("aria-label");
    }

    static string? Whispered(IRenderedComponent<IComponent> host, string css)
    {
        return host.Find(css).GetAttribute("data-ns-whisper");
    }

    [Fact]
    public void AFormHoldingADocument_ClaimsBothChordsOnItsHero()
    {
        var host = Mount();

        Assert.Equal("Ctrl+Enter Ctrl+S", Claim(host, "button.hero"));
    }

    // The desktop habit means "save this document", so a form that holds none does not take the
    // chord away from the browser it belongs to.
    [Fact]
    public void AFormHoldingNoDocument_ClaimsOnlyCtrlEnter()
    {
        var host = Mount(untracked: true);

        Assert.Equal("Ctrl+Enter", Claim(host, "button.hero"));
    }

    // A filter's submit is a control over what a list shows, not the act of the form the cursor
    // is in: a screen holding both would offer Ctrl+Enter twice.
    [Fact]
    public void AFiltersSubmit_ClaimsNothing()
    {
        var host = Mount();

        Assert.Null(Claim(host, "button.filter"));
        Assert.Null(Announced(host, "button.filter"));
    }

    // Spelled in the grammar aria-keyshortcuts is read with, derived from the same string the
    // badge draws — so the key announced, the key drawn and the key dispatched cannot drift
    // into being three different keys.
    [Fact]
    public void EveryClaim_IsAnnouncedInThePlatformsOwnSpelling()
    {
        var host = Mount();

        Assert.Equal("Control+Enter Control+S", Announced(host, "button.hero"));
        Assert.Equal("Escape", Announced(host, "button.cancel"));
        Assert.Equal("F3 Slash", Announced(host, PageBox));
        Assert.Equal("Control+K", Announced(host, MapBox));
    }

    [Fact]
    public void BothFacesOfAClose_ClaimEscape()
    {
        var host = Mount();

        Assert.Equal(NsKeys.Close, Claim(host, "button.exit"));
        Assert.Equal(NsKeys.Close, Claim(host, "button.cancel"));
    }

    // The page's box and the app MAP's box are two different boxes answering two different
    // intentions — find something on this screen, go anywhere — so neither can be reached by
    // the other's key. F3 stands first because it is the key the box draws: "/" answers only
    // while nobody is typing, so it is no reminder to somebody who already is.
    [Fact]
    public void ThePagesSearchBox_ClaimsTheFindKeyAndTheSlash()
    {
        var host = Mount();

        Assert.Equal($"{NsKeys.Find} {NsKeys.Search}", Claim(host, PageBox));
    }

    [Fact]
    public void TheAppMapsBox_ClaimsTheGoAnywhereChordAlone()
    {
        var host = Mount();

        Assert.Equal(NsKeys.Palette, Claim(host, MapBox));
    }

    // The key is DRAWN inside a search box, at its trailing edge: it has no word to hover and
    // therefore no bubble to carry it. Not in the placeholder — a placeholder
    // is an input's name fallback, so a key written there would land in the accessible name
    // (nsail#2259's shape one layer up) — and not part of the input at all, which is what
    // aria-hidden says.
    [Theory]
    [InlineData(".ns-nav-drawer .ns-search-box", "Ctrl+K")]
    [InlineData(".ns-search-box", "F3")]
    public void ASearchBox_DrawsTheFirstKeyItClaimsBesideTheText(string box, string key)
    {
        var host = Mount();

        var mark = host.Find($"{box} .ns-search-key");

        Assert.Equal(key, mark.TextContent.Trim());
        Assert.Equal("true", mark.GetAttribute("aria-hidden"));
        Assert.DoesNotContain(key, host.Find($"{box} input").GetAttribute("placeholder") ?? string.Empty, StringComparison.Ordinal);
    }

    // The mark stands over the input's trailing edge, so the input gives up that room while the
    // mark is drawn — sized by the key's own length — and a placeholder in any language ends
    // before it rather than running under it.
    [Theory]
    [InlineData(".ns-nav-drawer .ns-search-box", "Ctrl+K")]
    [InlineData(".ns-search-box", "F3")]
    public void ASearchBox_ReservesTheRoomItsMarkTakes(string box, string key)
    {
        var host = Mount();

        var wrapper = host.Find(box);

        Assert.Contains("ns-search-keyed", wrapper.ClassList);
        Assert.Equal($"--ns-search-key-chars: {key.Length}", wrapper.GetAttribute("style"));
        Assert.Contains(".ns-search-keyed .mud-input-control input.mud-input-slot.mud-input-root {\n    padding-inline-end:",
            ReadStylesheet().Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // Typed text takes the box's full width up to the clear button: the mark goes, and the
    // reserve with it.
    [Fact]
    public async Task ASearchBox_GivesBackTheMarksRoomOnceSomethingIsTyped()
    {
        var host = Mount();

        await host.InvokeAsync(() => host.Find(PageBox).Input("lentes"));

        // The value settles after the field's debounce.
        host.WaitForAssertion(() =>
        {
            var wrapper = host.Find("form .ns-search-box");

            Assert.Empty(host.FindAll("form .ns-search-box .ns-search-key"));
            Assert.DoesNotContain("ns-search-keyed", wrapper.ClassList);
            Assert.Null(wrapper.GetAttribute("style"));
        });
    }

    // The door a screen offers onto a record takes the edit key the desktop spends on it, on
    // both faces a link has — and the bubble says the word and the key, exactly as a button's
    // does. The worded anchor carries NO aria-label: its word is its whole accessible name, and
    // the bubble naming the key is drawn nowhere near it (nsail#2540) — there is nothing on this
    // element for a name computation to fold in, which is what nsail#2272 had to outrank.
    [Fact]
    public void AScreensEditDoor_ClaimsTheEditKeyAndWhispersItWithoutJoiningItsName()
    {
        var host = Mount();

        Assert.Equal(NsKeys.Edit, Claim(host, "a.door"));
        Assert.Equal("Editar (F2)", Whispered(host, "a.door"));
        Assert.Null(AriaLabel(host, "a.door"));
        Assert.Equal("Editar", host.Find("a.door").TextContent.Trim());

        // The glyph-only face claims the same key and says its word in the same bubble, which
        // is one element in the top layer and no part of any name.
        Assert.Equal(NsKeys.Edit, Claim(host, ".glyphdoor"));
        Assert.Equal("Editar (F2)", Whispered(host, ".glyphdoor"));
    }

    // A link with no chord publishes nothing and says nothing about one — there is no second
    // place deciding whether to paint a bubble, here either.
    [Fact]
    public void ALinkWithNoChord_ClaimsNothingAndCarriesNoName()
    {
        var host = Mount();

        Assert.Null(Claim(host, "a.plain"));
        Assert.Null(Announced(host, "a.plain"));
        Assert.Null(AriaLabel(host, "a.plain"));

        // The bubble's text is the plain word, and a word already on screen is a bubble that
        // never opens: whether it does is one question about the rendered control, asked where
        // the control is rendered (ns.js, whisperAdds) and nowhere here.
        Assert.Equal("Ir", Whispered(host, "a.plain"));
    }

    // The page's box and the map's, told apart by where they stand: the map's is the one inside
    // the drawer, which is also how the keyboard layer tells them apart (ns.js, chordTarget).
    const string MapBox = ".ns-nav-drawer input[data-ns-keys]";
    const string PageBox = "form input[data-ns-keys]";

    // The tooltip's text rides data-ns-whisper, built from the word and the claim's FIRST chord —
    // a reminder on the way past is one key. Every worded face wears one: the hero, the footer's
    // Cancelar and a chromed button claiming a chord of its own.
    [Fact]
    public void EveryWordedFace_WhispersItsWordAndTheFirstChordItClaims()
    {
        var host = Mount();

        Assert.Equal("Common.Submit (Ctrl+Enter)", Whispered(host, "button.hero"));
        Assert.Equal("Common.Close (Esc)", Whispered(host, "button.cancel"));
        Assert.Equal("Shortcuts (?)", Whispered(host, "button.sheet"));
    }

    // THE REGRESSION A BADGE CAUSED (nsail#2259): a decoration drawn ON the control joins its
    // ACCESSIBLE NAME, which folds in generated content, UNLESS aria-label is there to outrank it
    // — so a hero worded "Guardar" answered to "Guardar Ctrl+Enter" once. The whisper's text rides
    // a SEPARATE attribute (data-ns-whisper above) that no name computation reads, and the key cap
    // a worded face draws is aria-hidden and holds no text: the name and the words stay the word.
    [Fact]
    public void TheWhisperedChord_NeverJoinsTheButtonsNameOrItsWords()
    {
        var host = Mount();

        // The word alone, on both the button that carries a Label and the one whose word is
        // Strings' own fallback (this harness composing no catalog for either to resolve
        // through) — nothing appended by the whisper that named the same two strings above.
        Assert.Equal("Shortcuts", host.Find("button.sheet").TextContent.Trim());
        Assert.Equal("Common.Submit", host.Find("button.hero").TextContent.Trim());

        // The accessible name — aria-label, which these faces carry because a container rule
        // may take the visible word away — is the bare word on every one of them, never the
        // chord.
        Assert.Equal("Shortcuts", AriaLabel(host, "button.sheet"));
        Assert.Equal("Common.Submit", AriaLabel(host, "button.hero"));
        Assert.Equal("Common.Close", AriaLabel(host, "button.cancel"));

        Assert.Equal("Ctrl+Enter Ctrl+S", host.Find("button.hero").GetAttribute(NsKeys.Attribute));
    }

    // nsail#5473: a key a person has to hover for is a key they do not remember, so every worded
    // face draws the first chord it claims after its word — inside the label's span, which is
    // what takes the key away with the word wherever a collapse does. The key is attributes the
    // stylesheet paints, never text, and a Ctrl chord carries the ⌘ a Mac presses it with.
    [Theory]
    [InlineData("button.hero", "Ctrl+Enter", "⌘Enter")]
    [InlineData("button.cancel", "Esc", null)]
    [InlineData("button.sheet", "?", null)]
    [InlineData(".boxdoor", "F2", null)]
    public void EveryWordedFace_DrawsTheFirstChordItClaimsAfterItsWord(string css, string key, string? mac)
    {
        var host = Mount();

        var cap = host.Find($"{css} .ns-button-label > kbd.ns-chord");

        Assert.Equal(key, cap.GetAttribute("data-key"));
        Assert.Equal(mac, cap.GetAttribute("data-key-mac"));
        Assert.Equal("true", cap.GetAttribute("aria-hidden"));
        Assert.Empty(cap.TextContent);
    }

    // The cap is chosen per control: a button answers its chord and whispers it, and draws the
    // cap only where the page asks (KeyCap).
    [Fact]
    public void AChordedButtonNotAskingForTheCap_AnswersAndWhispersButDrawsNone()
    {
        var host = Mount();

        Assert.Equal("F3", Claim(host, "button.quiet"));
        Assert.Equal("Quiet (F3)", Whispered(host, "button.quiet"));
        Assert.Equal("Quiet", AriaLabel(host, "button.quiet"));
        Assert.Empty(host.FindAll("button.quiet kbd"));
    }

    [Fact]
    public void AControlClaimingNothing_DrawsNoKeyCap()
    {
        var host = Mount();

        Assert.Empty(host.FindAll("button.filter kbd"));
        Assert.Empty(host.FindAll(".boxplain kbd"));
    }

    // A worded anchor is a link in a sentence's ink, not a button's face: its chord stays in its
    // whisper, as a glyph's does.
    [Fact]
    public void AWordedAnchor_KeepsItsChordInTheWhisper()
    {
        var host = Mount();

        Assert.Empty(host.FindAll("a.door kbd"));
    }

    // Both shapes with no word claim the chord like any other control — the layer and a screen
    // reader read that — and their whisper is the one bubble in the top layer (THE WHISPER),
    // never a node of their own.
    [Theory]
    [InlineData("button.exit", "Common.Close (Esc)")]
    [InlineData("button.square", "Dismiss (Esc)")]
    public void AGlyphOnlyControl_ClaimsTheChordAndWhispersItsWordAlone(string css, string whisper)
    {
        var host = Mount();

        var glyph = host.Find(css);

        Assert.Equal(NsKeys.Close, glyph.GetAttribute(NsKeys.Attribute));
        Assert.Equal(whisper, Whispered(host, css));
        Assert.Empty(glyph.QuerySelectorAll("kbd"));
    }

    // A filter's submit claims nothing, so it declares no whisper of its own: there is no second
    // place that decides whether to paint a bubble. A cut word is read off its label span (ns.js).
    [Fact]
    public void AFiltersSubmit_WhispersNothing()
    {
        var host = Mount();

        Assert.Null(AriaLabel(host, "button.filter"));
        Assert.Null(Whispered(host, "button.filter"));
    }

    // The cap is drawn where there is a keyboard to press it with — from the phone line up, never
    // for a finger — and its key is painted from the attribute, in the Mac's spelling where ns.js marks
    // one. Where it is painted is a browser's question; that the rule says so is this one's.
    [Fact]
    public void TheKeyCap_IsPaintedFromThePhoneLineUpAndNeverForAFinger()
    {
        var css = ReadStylesheet().Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains(".ns-chord {\n    display: inline-block;", css, StringComparison.Ordinal);
        Assert.Contains("@media (max-width: 599.98px), (pointer: coarse) {\n    .ns-chord {\n        display: none;", css, StringComparison.Ordinal);
        Assert.Contains(".ns-chord::after {\n    content: attr(data-key);", css, StringComparison.Ordinal);
        Assert.Contains(".ns-mac .ns-chord[data-key-mac]::after {\n    content: attr(data-key-mac);", css, StringComparison.Ordinal);
        Assert.Contains("classList.toggle(\"ns-mac\", mac)", ReadKeyboardLayer(), StringComparison.Ordinal);
    }

    // nsail#5488: a row's act (.ns-row-submit) spends a cell sized to its word alone, which the
    // column reserved under the row spends again (AddRowFloorTests), so its cap is never painted.
    // The chord stays in the claim, in aria-keyshortcuts and in the whisper, as a glyph's does.
    [Fact]
    public void ARowsAct_PaintsNoKeyCapAndKeepsItsChordInTheWhisper()
    {
        var host = Mount();

        Assert.Equal("Ctrl+Enter Ctrl+S", Claim(host, "button.rowact"));
        Assert.Equal("Control+Enter Control+S", Announced(host, "button.rowact"));
        Assert.Equal("Agregar (Ctrl+Enter)", Whispered(host, "button.rowact"));
        Assert.Equal("Agregar", AriaLabel(host, "button.rowact"));
        Assert.Empty(host.FindAll("button.rowact kbd"));

        var css = ReadStylesheet().Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("\n.ns-row-submit .ns-chord {\n    display: none;\n}", css, StringComparison.Ordinal);
    }

    // A cap the label's ellipsis took is a key the face no longer shows, but the word in front of
    // it still reads whole: the bubble would repeat it. So an overflowing span opens the bubble
    // only where the cut reached the word -- its end plus the "…" past the span's content box.
    // Where the browser lays that out is its question; that the gate asks it is this one's.
    [Fact]
    public void AKeyCapTheEllipsisTook_OpensNoBubbleOverAWholeWord()
    {
        var layer = ReadKeyboardLayer().Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("label.scrollWidth > label.clientWidth && wordCut(label, cap)", layer, StringComparison.Ordinal);
        Assert.Contains("word.setEndBefore(cap);", layer, StringComparison.Ordinal);
        Assert.Contains("return spoken.right + dots > box.right", layer, StringComparison.Ordinal);
        Assert.Contains("measureText(\"…\")", layer, StringComparison.Ordinal);
    }

    // THE FAILURE THIS SUITE WAS MISSING: a chord can be declared as a constant, published by a
    // control and announced to a screen reader while NOTHING dispatches it — which is what
    // Palette and Help were for two releases, a key the house promised and the keyboard did not
    // answer. The claim's other half is the layer's own table, so it is read here rather than
    // left to a browser suite nobody runs on a constant's rename.
    [Fact]
    public void TheKeyboardLayer_DispatchesEveryChordTheHouseDeclares()
    {
        var layer = ReadKeyboardLayer();

        foreach (var chord in new[] { NsKeys.Submit, NsKeys.Save, NsKeys.Palette, NsKeys.Search, NsKeys.Help, NsKeys.Find, NsKeys.Edit, NsKeys.Close })
        {
            Assert.Contains($"chord: \"{chord}\"", layer, StringComparison.Ordinal);
        }
    }

    // Escape is dispatched for a page alone: a surface answers it itself, through the guard the X
    // goes through, so the layer holds the key for whatever answers it first and never presses a
    // close standing in one -- that would close the surface twice (nsail#4601).
    [Fact]
    public void TheKeyboardLayer_LeavesEscapeToWhateverAnswersItFirst()
    {
        var layer = ReadKeyboardLayer();

        Assert.Contains("chord === \"Esc\" && escaped(e)", layer, StringComparison.Ordinal);
        Assert.Contains("chord !== \"Esc\" || el.closest(ESCAPE_AROUND) === null", layer, StringComparison.Ordinal);

        Assert.Contains("querySelectorAll(ESCAPE_COVER)).some(el => el.getClientRects().length > 0)", layer, StringComparison.Ordinal);

        Assert.Contains("querySelectorAll(ESCAPE_FIXED)).some(el => getComputedStyle(el).position === \"fixed\")", layer, StringComparison.Ordinal);

        foreach (var mark in new[] { "[data-ns-escape]", ".mud-popover-open", ".mud-popover", ".mud-dialog", ".ns-dialog", ".ns-camera", ".ns-expander-open", ".ns-nav-drawer", ".mud-drawer-overlay--open", ".ns-companion" })
        {
            Assert.Contains(mark, layer, StringComparison.Ordinal);
        }
    }

    // The layer reads the companion as covering the page by its computed position, so the one
    // rules that fix it over the frame are the fact the read stands on: below the breakpoint, and
    // from it up only while it fills the screen.
    [Fact]
    public void TheCompanion_IsFixedOverTheFrame_BelowItsBreakpointOrFillingTheScreen()
    {
        var css = Regex.Replace(ReadSource("src/Stack/Components/NSail.Components.Mud/wwwroot/ns-mud.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);

        var fixedRule = Regex.Match(css, @"@media \(max-width: 959\.98px\)\s*\{\s*\.ns-companion\s*\{[^}]*position:\s*fixed;[^}]*inset:\s*0;");
        Assert.True(fixedRule.Success, "ns-mud.css no longer fixes .ns-companion over the frame below md");

        var filledRule = Regex.Match(css, @"@media \(min-width: 960px\)\s*\{\s*\.ns-companion\.ns-companion-filled\s*\{[^}]*position:\s*fixed;[^}]*inset:\s*0;");
        Assert.True(filledRule.Success, "ns-mud.css no longer fixes a filling .ns-companion over the frame from md up");

        Assert.Equal(2, Regex.Matches(css, @"\.ns-companion[\w.-]*\s*\{[^}]*position:\s*fixed").Count);
    }

    // A control on a page declaring Esc publishes it like every other claim: the layer presses it
    // when nothing on screen answers the key first.
    [Fact]
    public void AControlDeclaringClose_PublishesIt()
    {
        var host = Render<PageCancelHost>();

        Assert.Equal(NsKeys.Close, Claim(host, "button.discard"));
        Assert.Equal("Escape", Announced(host, "button.discard"));
    }

    // Enter in the map's box presses the first entry shown, and a command entry's control is a
    // button rather than a link: the policy has to name both shapes or Enter skips the entry.
    [Fact]
    public void TheEnterPolicy_PressesACommandEntryAsItPressesALink()
    {
        Assert.Contains(".ns-nav-command button", ReadKeyboardLayer(), StringComparison.Ordinal);
    }

    // WCAG 2.1.4 is about a chord somebody could be in the middle of TYPING, which is the two
    // written as characters and nothing else: a function key writes none, so holding F3 back
    // while the cursor is in a box would cost it the half of its job the desktop spends it on.
    [Fact]
    public void OnlyTheChordsThatAreCharacters_AreHeldBackWhileSomebodyIsTyping()
    {
        var layer = ReadKeyboardLayer();

        foreach (var chord in new[] { NsKeys.Search, NsKeys.Help })
        {
            Assert.Contains($"chord: \"{chord}\", key: \"{chord}\", modified: false, character: true", layer, StringComparison.Ordinal);
        }

        foreach (var chord in new[] { NsKeys.Find, NsKeys.Edit })
        {
            Assert.Contains($"chord: \"{chord}\", key: \"{chord.ToLowerInvariant()}\", modified: false, character: false", layer, StringComparison.Ordinal);
        }

        // Esc writes no character either, so it answers from a scan box or a search field.
        Assert.Contains($"chord: \"{NsKeys.Close}\", key: \"escape\", modified: false, character: false", layer, StringComparison.Ordinal);
    }

    static string ReadStylesheet()
    {
        return ReadSource("src/Stack/Components/NSail.Components.Mud/wwwroot/ns-mud.css");
    }

    static string ReadKeyboardLayer()
    {
        return ReadSource("src/Stack/BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js");
    }

    static string ReadSource(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
            {
                return File.ReadAllText(Path.Combine(directory.FullName, path));
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"{path} not found above the test assembly.");
    }
}
